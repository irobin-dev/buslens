using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BusLens.Tests.Ui;

public sealed class BrowseTests(ExplorerAppFixture app, PlaywrightFixture browser) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private BusConnection _bus = null!;
    private MessagePeeker _peeker = null!;
    private readonly List<IPage> _pages = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _bus = app.Bus;
        _peeker = new MessagePeeker(_bus);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var p in _pages) await p.Context.CloseAsync();
        await _entities.DisposeAsync();
    }

    private async Task<IPage> Open(string query)
    {
        var page = await browser.NewPageAsync(new Uri(app.ExplorerUrl!, "/" + query));
        _pages.Add(page);
        return page;
    }

    private static string Q(string name) => Uri.EscapeDataString(name);

    [Fact]
    public async Task LoadMore_WhenEntityWasDeleted_ShowsFriendlyMessage_AndKeepsTheAppAlive()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, [.. Enumerable.Range(1, 101).Select(i => $"m{i}")]);
        var page = await Open($"?entity={Q(q)}");
        await Expect(page.GetByTestId("load-more")).ToBeVisibleAsync();

        await _entities.DeleteQueueAsync(q);
        await page.GetByTestId("load-more").ClickAsync();

        await Expect(page.GetByTestId("message-list")).ToContainTextAsync("doesn't exist (yet)");
        await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        await page.GetByTestId("theme").ClickAsync(); // the circuit still answers
        await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Keyboard_Enter_OnTreeRow_ThenOnMessageRow_OpensTheMessage()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "k1");
        var page = await Open("");

        await page.GetByTestId($"entity-{q}").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var row = page.GetByTestId("message-list").Locator("[data-message-id=k1]");
        await Expect(row).ToBeVisibleAsync();

        await row.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("TestMessage");
    }

    [Fact]
    public async Task Tree_ShowsFullNames_OfMassTransitStyleQueues()
    {
        var q = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q") + "_error"); // as long as a real MassTransit error queue name
        var page = await Open("");

        var name = page.GetByTestId($"entity-{q}").Locator(".name");
        await Expect(name).ToHaveTextAsync(q);
        Assert.True(await name.EvaluateAsync<bool>("e => e.scrollWidth <= e.clientWidth"), $"'{q}' is cut off in the tree");
    }

    [Fact]
    public async Task Select_Queue_ShowsMessagesNewestFirst()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "first", "second", "third");
        var page = await Open("");

        await page.GetByTestId($"entity-{q}").ClickAsync();

        var rows = page.GetByTestId("message-list").Locator("[data-message-id]");
        await Expect(rows).ToHaveCountAsync(3);
        Assert.Equal(["third", "second", "first"],
            await rows.EvaluateAllAsync<string[]>("rs => rs.map(r => r.dataset.messageId)"));
        await Expect(page.GetByTestId("tab-active")).ToContainTextAsync("3");
        Assert.Contains($"entity={Q(q)}", page.Url);
    }

    [Fact]
    public async Task Open_Message_ShowsFormattedJson_AndProperties()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "m1");
        var page = await Open($"?entity={Q(q)}");

        await page.GetByTestId("message-list").Locator("[data-message-id=m1]").ClickAsync();

        var json = page.GetByTestId("json-view");
        await Expect(json).ToContainTextAsync("\"note\": \"hello m1\"");
        await Expect(json.Locator(".json-property").First).ToBeVisibleAsync();
        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("TestMessage");
        await page.GetByTestId("tab-properties").ClickAsync();
        await Expect(page.GetByTestId("properties-view")).ToContainTextAsync("tenant-m1");
        await Expect(page.GetByTestId("properties-view")).ToContainTextAsync("application/json");
        Assert.Contains("msg=m1", page.Url);
    }

    [Fact]
    public async Task Open_MassTransitError_ShowsFaultPanelWithException()
    {
        var orderId = (await _entities.SendMassTransitFaultAsync()).OrderId.ToString();
        var error = new EntityRef(EntityKind.Queue, TestEntities.OrdersError, null);
        PeekedMessage? faulted = null;
        for (var i = 0; i < 60 && faulted is null; i++)
        {
            try
            {
                faulted = (await _peeker.PeekPageAsync(error, SubQueueKind.Active, null, 500, Ct))
                    .FirstOrDefault(m => m.Body.ToString().Contains(orderId));
            }
            catch (ServiceBusException) { }
            if (faulted is null) await Task.Delay(500, Ct);
        }
        Assert.NotNull(faulted);

        var page = await Open($"?entity={Q(TestEntities.OrdersError)}&msg={Q(faulted.MessageId)}");

        await Expect(page.GetByTestId("fault-panel")).ToContainTextAsync(TestEntities.FaultMessage);
        await Expect(page.GetByTestId("fault-panel")).ToContainTextAsync("InvalidOperationException");
        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("SubmitOrder");
        await Expect(page.GetByTestId("json-view")).ToContainTextAsync(orderId); // inner message, not the envelope
        await Expect(page.GetByTestId("tab-envelope")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task DeadLetterTab_ShowsReason()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "a", "b");
        await _entities.DeadLetterNextAsync(q, reason: "PoisonPill");
        var page = await Open($"?entity={Q(q)}&sub=dlq");

        await Expect(page.GetByTestId("tab-dlq")).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(page.GetByTestId("message-list")).ToContainTextAsync("PoisonPill");
        await page.GetByTestId("message-list").Locator("[data-message-id=a]").ClickAsync();
        await Expect(page.GetByTestId("fault-panel")).ToContainTextAsync("PoisonPill");
    }

    [Fact]
    public async Task EmptyStates_AreExplained()
    {
        var q = await _entities.CreateQueueAsync();
        var page = await Open($"?entity={Q(q)}");

        await Expect(page.GetByTestId("message-list")).ToContainTextAsync("Nothing waiting.");
        await page.GetByTestId("tab-dlq").ClickAsync();
        await Expect(page.GetByTestId("message-list")).ToContainTextAsync("No dead-lettered messages.");
    }

    [Fact]
    public async Task DeepLink_OpensMessageById()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "x1", "x2", "x3");

        var page = await Open($"?entity={Q(q)}&msg=x2");

        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("x2");
        await Expect(page.GetByTestId("json-view")).ToContainTextAsync("hello x2");

        var missing = await Open($"?entity={Q(q)}&msg=nope");
        await Expect(missing.GetByTestId("message-list")).ToContainTextAsync("Message nope isn't here (yet).");
    }

    [Fact]
    public async Task DeepLink_RoundTripsSlashedEntityName()
    {
        var (topic, subs) = await _entities.CreateTopicAsync(TestEntities.NewName("mx-t") + "/nested", 1);
        await _entities.SendAsync(topic, "s1");

        var page = await Open($"?entity={Q(topic)}");
        await Expect(page.GetByTestId($"entity-{topic}")).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(page.GetByTestId("message-list")).ToContainTextAsync("Topics hold no messages. Pick a subscription.");

        var sub = await Open($"?entity={Q(subs[0])}&topic={Q(topic)}");
        await Expect(sub.GetByTestId("message-list").Locator("[data-message-id=s1]")).ToBeVisibleAsync();
        Assert.Contains($"topic={Q(topic)}", sub.Url);
    }

    [Fact]
    public async Task Browsing_DoesNotChangeDeliveryCount()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "b1", "b2", "b3");
        var page = await Open($"?entity={Q(q)}");

        foreach (var id in new[] { "b1", "b2", "b3" })
        {
            await page.GetByTestId("message-list").Locator($"[data-message-id={id}]").ClickAsync();
            await Expect(page.GetByTestId("detail-title")).ToContainTextAsync(id);
        }

        var peeked = await _peeker.PeekPageAsync(new EntityRef(EntityKind.Queue, q, null), SubQueueKind.Active, null, 10, Ct);
        Assert.Equal(3, peeked.Count);
        Assert.All(peeked, m => Assert.Equal(0, m.DeliveryCount));
    }

    [Fact]
    public async Task List_RefreshesLive_WhenMessagesArrive()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "l1");
        var page = await Open($"?entity={Q(q)}");
        await Expect(page.GetByTestId("message-list").Locator("[data-message-id]")).ToHaveCountAsync(1);

        await _entities.SendAsync(q, "l2");

        await Expect(page.GetByTestId("message-list").Locator("[data-message-id]")).ToHaveCountAsync(2, new() { Timeout = 5_000 });
    }
}
