using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BusLens.Tests.Bus;

/// <summary>
/// The emulator throttles the whole namespace (error 50002, ~10 s stalls for everyone) once anything peeks more than
/// ~100 messages a second. The explorer must never be the reason the app under test stalls.
/// Runs alone: other tests' traffic would blur the timings.
/// </summary>
[Collection("TimingTests")]
public sealed class LoadTests(ExplorerAppFixture app, BusLens.Tests.Ui.PlaywrightFixture _browser) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private readonly List<Func<Task>> _cleanup = [];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _cleanup) await c();
        await _entities.DisposeAsync();
    }

    [Fact]
    public async Task LiveExplorer_DoesNotThrottleTheApp_WithHundredsOfMessagesOnTheBus()
    {
        var big = await _entities.CreateQueueAsync();
        await _entities.SendManyAsync(big, 400);
        var appQueue = await _entities.CreateQueueAsync();
        await Task.Delay(TimeSpan.FromSeconds(12), Ct); // the running explorer (Live) notices the queue and counts it; any throttle from filling it passes

        await using var sender = app.Client.CreateSender(appQueue);
        await using var receiver = app.Client.CreateReceiver(appQueue, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete });
        var slowest = TimeSpan.Zero;
        var end = DateTime.UtcNow.AddSeconds(15);
        var trips = 0;
        while (DateTime.UtcNow < end)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await sender.SendMessageAsync(new ServiceBusMessage("ping"), Ct);
            Assert.NotNull(await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(30), Ct));
            if (timer.Elapsed > slowest) slowest = timer.Elapsed;
            trips++;
            await Task.Delay(100, Ct);
        }

        Assert.True(slowest < TimeSpan.FromSeconds(2), $"an app round trip took {slowest.TotalMilliseconds:N0} ms ({trips} trips in 15 s)");
    }

    [Fact]
    public async Task OpeningABigQueue_WhileItsCountIsStillSettling_ShowsRowsQuickly()
    {
        var big = await _entities.CreateQueueAsync();
        await _entities.SendManyAsync(big, 400); // the explorer counts this at its background pace: "75+", "100+", …

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var page = await _browser.NewPageAsync(new Uri(app.ExplorerUrl!, $"/?entity={big}"));
        _cleanup.Add(() => page.Context.CloseAsync());
        await page.Locator("[data-message-id]").First.WaitForAsync(new() { Timeout = 30_000 });

        // Every count change used to start another full page read and throw the unfinished one away.
        Assert.True(timer.ElapsedMilliseconds < 3000, $"opening the queue took {timer.ElapsedMilliseconds} ms while its count settled");
    }

    [Fact]
    public async Task OpeningAQueue_StaysInstant_WhileABigSearchRuns()
    {
        var big = await _entities.CreateQueueAsync();
        await _entities.SendManyAsync(big, 400);
        await Task.Delay(TimeSpan.FromSeconds(25), Ct); // the explorer finishes counting at its background pace

        var page = await _browser.NewPageAsync(app.ExplorerUrl!);
        _cleanup.Add(() => page.Context.CloseAsync());
        await page.GetByTestId("search-box").FillAsync("no-such-needle-" + Guid.NewGuid().ToString("N")[..6]);
        await page.GetByTestId("search-box").PressAsync("Enter"); // reads every message, paced
        await page.WaitForTimeoutAsync(1500);

        var timer = System.Diagnostics.Stopwatch.StartNew(); // page load included, as a person sees it
        var page2 = await _browser.NewPageAsync(new Uri(app.ExplorerUrl!, $"/?entity={big}"));
        _cleanup.Add(() => page2.Context.CloseAsync());
        await page2.Locator("[data-message-id]").First.WaitForAsync(new() { Timeout = 30_000 });

        Assert.True(timer.ElapsedMilliseconds < 2000, $"opening the queue took {timer.ElapsedMilliseconds} ms while a search ran");
    }

    [Fact]
    public async Task Monitor_ReadsFewMessages_WhenNothingChanges()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendManyAsync(q, 300);
        var budget = PeekBudget.Unlimited();
        var options = Options.Create(new ExplorerOptions { RefreshInterval = TimeSpan.FromMilliseconds(500), CatalogInterval = TimeSpan.FromSeconds(1) });
        var monitor = new BusMonitor(app.Bus, new EntityCatalog(app.Bus), new MessagePeeker(app.Bus, budget), options, NullLogger<BusMonitor>.Instance);
        await monitor.StartAsync(Ct);
        _cleanup.Add(async () => { await monitor.StopAsync(CancellationToken.None); monitor.Dispose(); });

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (monitor.Current.Counts.GetValueOrDefault(q)?.Active != new MessageCount(300, false))
        {
            Assert.True(DateTime.UtcNow < deadline, "the monitor never counted 300");
            await Task.Delay(100, Ct);
        }

        // The monitor counts every entity on the shared emulator, and other tests leave messages in the shared ones.
        // Each of those sub-queues may be re-checked once in the window (RescanInterval is 5 s) and probed once per
        // tick, so they get an allowance; the old behaviour re-read everything on every tick (~6x all messages).
        var others = monitor.Current.Counts.Where(kv => kv.Key != q).Select(kv => kv.Value).ToList();
        var othersAllowance = others.Sum(c => c.Active.Value + c.DeadLetter.Value) + 2 * 6 * others.Count;

        var before = budget.Spent;
        await Task.Delay(TimeSpan.FromSeconds(3), Ct); // ~6 ticks
        var read = budget.Spent - before;

        Assert.Equal(new MessageCount(300, false), monitor.Current.Counts[q].Active);
        Assert.True(read < 100 + othersAllowance,
            $"the monitor read {read} messages in 3 s while nothing changed (allowed {100 + othersAllowance}: 100 for the " +
            $"300-message queue, {othersAllowance} for {others.Count} other entities; it used to be ~1,800)");
    }

    [Fact]
    public async Task Peek_NewestPage_ReadsAboutAPage_NotTheWholeQueue()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendManyAsync(q, 400);
        var budget = PeekBudget.Unlimited();
        var peeker = new MessagePeeker(app.Bus, budget);

        var page = await peeker.PeekPageAsync(new EntityRef(EntityKind.Queue, q, null), SubQueueKind.Active, null, 10, Ct);
        var firstCost = budget.Spent;
        var next = await peeker.PeekPageAsync(new EntityRef(EntityKind.Queue, q, null), SubQueueKind.Active, page[^1].SequenceNumber, 10, Ct);

        Assert.Equal(Enumerable.Range(390, 10).Reverse().Select(i => $"bulk-{i}"), page.Select(m => m.MessageId));
        Assert.Equal(Enumerable.Range(380, 10).Reverse().Select(i => $"bulk-{i}"), next.Select(m => m.MessageId));
        Assert.True(firstCost < 50, $"the newest page read {firstCost} messages");
        Assert.True(budget.Spent - firstCost <= 20, $"the next page read {budget.Spent - firstCost} messages");
    }

    [Fact]
    public async Task PeekAll_StaysWithinTheBudget()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendManyAsync(q, 300);
        var peeker = new MessagePeeker(app.Bus, new PeekBudget(perSecond: 400, burst: 100));

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var n = 0;
        await foreach (var _ in peeker.PeekAllAsync(new EntityRef(EntityKind.Queue, q, null), SubQueueKind.Active, 5000, Ct)) n++;

        Assert.Equal(300, n);
        Assert.True(timer.ElapsedMilliseconds >= 400, $"300 messages at 400/s after a burst of 100 took only {timer.ElapsedMilliseconds} ms");
    }
}
