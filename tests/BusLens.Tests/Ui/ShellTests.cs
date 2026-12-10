using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BusLens.Tests.Ui;

public sealed class ShellTests(ExplorerAppFixture app, PlaywrightFixture browser) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private IPage _page = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _page = await browser.NewPageAsync(app.ExplorerUrl!);

    public async ValueTask DisposeAsync()
    {
        await _page.Context.CloseAsync();
        await _entities.DisposeAsync();
    }

    [Fact]
    public async Task Explorer_IsHealthy_InAppHost()
    {
        using var http = new HttpClient { BaseAddress = app.ExplorerUrl };
        var response = await http.GetAsync("/health", Ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Tree_ShowsQueuesTopicsAndSubscriptions()
    {
        var tree = _page.GetByTestId("entity-tree");
        await Expect(tree.GetByTestId("entity-orders")).ToBeVisibleAsync();
        await Expect(tree.GetByTestId("entity-orders_error")).ToBeVisibleAsync();
        await Expect(tree.GetByTestId("entity-order-accepted")).ToBeVisibleAsync();
        await Expect(tree.GetByTestId("entity-order-accepted/Subscriptions/notification-sub")).ToContainTextAsync("notification-sub");
        await Expect(tree.GetByTestId("entity-order-accepted/Subscriptions/audit-sub")).ToContainTextAsync("audit-sub");
    }

    [Fact]
    public async Task Tree_ShowsDeadLetterBadge()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1", "2");
        await _entities.DeadLetterNextAsync(q);

        await Expect(_page.GetByTestId($"dlq-{q}")).ToHaveTextAsync("1", new() { Timeout = 10_000 });
        await Expect(_page.GetByTestId($"active-{q}")).ToHaveTextAsync("1");
    }

    [Fact]
    public async Task Tree_MarksMassTransitErrorAndSessionQueues()
    {
        var error = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q") + "_error");
        var session = await _entities.CreateQueueAsync(requiresSession: true);

        try
        {
            var tag = _page.GetByTestId($"entity-{error}").Locator(".tag-error");
            await Expect(tag).ToHaveTextAsync("error", new() { Timeout = 10_000 });
            await Expect(tag).ToHaveAttributeAsync("title", new System.Text.RegularExpressions.Regex("MassTransit error queue"));
            await Expect(_page.GetByTestId($"entity-{session}")).ToContainTextAsync("sessions");
        }
        catch
        {
            var o = TestContext.Current.TestOutputHelper!;
            o.WriteLine($"DIAG error-ui visible: {await _page.Locator("#blazor-error-ui").IsVisibleAsync()}");
            if (browser.Consoles.TryGetValue(_page, out var lines)) foreach (var l in lines) o.WriteLine("DIAG " + l);
            throw;
        }
        await Expect(_page.GetByTestId($"entity-{session}")).ToHaveAttributeAsync("aria-disabled", "true");
    }

    [Fact]
    public async Task Header_ShowsEmulatorHost_AndLiveSwitch()
    {
        await Expect(_page.GetByTestId("emulator-host")).ToContainTextAsync("localhost");
        await Expect(_page.GetByTestId("live-switch")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task IdlePage_AnimatesOnlyCheapProperties()
    {
        await Expect(_page.GetByTestId("emulator-host")).ToContainTextAsync("localhost");

        // Endless animations of anything but transform/opacity make the browser redo styles and paint 60 times a second.
        var animated = await _page.EvaluateAsync<string[]>("""
            () => [...new Set(document.getAnimations()
                .flatMap(a => a.effect.getKeyframes())
                .flatMap(k => Object.keys(k))
                .filter(p => !['offset', 'computedOffset', 'easing', 'composite'].includes(p)))]
            """);

        Assert.All(animated, p => Assert.Contains(p, new[] { "transform", "opacity" }));
    }
}
