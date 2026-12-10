using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BusLens.Tests.Ui;

public sealed class SearchUiTests(ExplorerAppFixture app, PlaywrightFixture browser) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private IPage? _page;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_page is not null) await _page.Context.CloseAsync();
        await _entities.DisposeAsync();
    }

    private async Task<(string Queue, string Token)> SeedMassTransitErrorAsync()
    {
        var q = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q") + "_error");
        var token = "needle" + Guid.NewGuid().ToString("N")[..8];
        var envelope = $$"""
            { "messageId": "mt-1", "messageType": [ "urn:message:Acme.Orders:SubmitOrder" ],
              "message": { "note": "{{token}}" }, "headers": {} }
            """;
        await using var sender = app.Client.CreateSender(q);
        await sender.SendMessageAsync(new ServiceBusMessage(envelope) { MessageId = "mt-1", ContentType = "application/vnd.masstransit+json" },
            TestContext.Current.CancellationToken);
        await sender.SendMessageAsync(new ServiceBusMessage("{}") { MessageId = "other", Subject = "Other" }, TestContext.Current.CancellationToken);
        return (q, token);
    }

    [Fact]
    public async Task Search_ShowsMassTransitTypeAndInnerPreview_AndClearsTheOpenMessage()
    {
        var (q, token) = await SeedMassTransitErrorAsync();
        _page = await browser.NewPageAsync(new Uri(app.ExplorerUrl!, $"/?entity={q}&msg=other"));
        await Expect(_page.GetByTestId("detail-title")).ToBeVisibleAsync();

        await _page.GetByTestId("search-box").FillAsync(token);
        await _page.GetByTestId("search-box").PressAsync("Enter");

        var hit = _page.GetByTestId("search-hit");
        await Expect(hit).ToHaveCountAsync(1, new() { Timeout = 15_000 });
        await Expect(hit.Locator(".c-type")).ToHaveTextAsync("SubmitOrder");
        await Expect(hit.Locator(".c-preview")).ToContainTextAsync(token);
        await Expect(_page.GetByTestId("detail-title")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Search_ShowsHitInErrorQueue_AndOpensIt()
    {
        var q = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q") + "_error");
        var token = "needle" + Guid.NewGuid().ToString("N")[..8];
        await using (var sender = app.Client.CreateSender(q))
            await sender.SendMessageAsync(new ServiceBusMessage($$"""{"note":"{{token}}"}""") { MessageId = "found-me", Subject = "Haystack" },
                TestContext.Current.CancellationToken);
        _page = await browser.NewPageAsync(app.ExplorerUrl!);

        await _page.GetByTestId("search-box").FillAsync(token);
        await _page.GetByTestId("search-box").PressAsync("Enter");

        var hit = _page.GetByTestId("search-hit");
        await Expect(hit).ToHaveCountAsync(1, new() { Timeout = 15_000 });
        await Expect(hit).ToContainTextAsync(q);
        await Expect(hit).ToContainTextAsync("Body");
        await Expect(_page.GetByTestId("search-results")).ToContainTextAsync("1 match");
        Assert.Contains($"q={token}", _page.Url);

        await hit.ClickAsync();

        await Expect(_page.GetByTestId("detail-title")).ToContainTextAsync("found-me");
        await Expect(_page.GetByTestId($"entity-{q}")).ToHaveAttributeAsync("aria-selected", "true");
    }

    [Fact]
    public async Task Search_FromUrl_RunsOnLoad()
    {
        var q = await _entities.CreateQueueAsync();
        var token = "urlneedle" + Guid.NewGuid().ToString("N")[..8];
        await _entities.SendAsync(q, token);

        _page = await browser.NewPageAsync(new Uri(app.ExplorerUrl!, $"/?q={token}"));

        await Expect(_page.GetByTestId("search-hit")).ToHaveCountAsync(1, new() { Timeout = 15_000 });
        await Expect(_page.GetByTestId("search-box")).ToHaveValueAsync(token);
    }
}

/// <summary>Timing checks run alone: a suite of parallel tests churning the same emulator says nothing about search speed.</summary>
[CollectionDefinition(nameof(TimingTests), DisableParallelization = true)]
public sealed class TimingTests;

[Collection(nameof(TimingTests))]
public sealed class SearchTimingTests(ExplorerAppFixture app, PlaywrightFixture browser) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private IPage? _page;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_page is not null) await _page.Context.CloseAsync();
        await _entities.DisposeAsync();
    }

    [Fact]
    public async Task Search_FirstHit_ShowsQuickly()
    {
        var q = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q") + "_error");
        var token = "needle" + Guid.NewGuid().ToString("N")[..8];
        await _entities.SendAsync(q, token);
        _page = await browser.NewPageAsync(app.ExplorerUrl!);
        await _page.GetByTestId("search-box").FillAsync(token);
        await _page.WaitForTimeoutAsync(1500); // let the live view settle, as a person would

        var timer = System.Diagnostics.Stopwatch.StartNew();
        await _page.GetByTestId("search-box").PressAsync("Enter");
        await _page.GetByTestId("search-hit").First.WaitForAsync(new() { Timeout = 15_000 });
        timer.Stop();

        // 600 ms on a developer machine; shared CI runners are several times slower and noisier.
        var budget = Environment.GetEnvironmentVariable("CI") == "true" ? 2000 : 600;
        Assert.True(timer.ElapsedMilliseconds < budget, $"first hit took {timer.ElapsedMilliseconds} ms (budget {budget} ms)");
    }
}
