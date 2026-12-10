using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BusLens.Tests.Bus;

public sealed class MonitorTests(ExplorerAppFixture app) : IAsyncLifetime
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    private readonly TestEntities _entities = new(app);
    private readonly List<IAsyncDisposable> _cleanup = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var d in _cleanup) await d.DisposeAsync();
        await _entities.DisposeAsync();
    }

    private async Task<BusMonitor> StartMonitor(string messaging, string management)
    {
        var shared = messaging == app.MessagingConnectionString;
        var bus = shared ? app.Bus : new BusConnection(messaging, management);
        var options = Options.Create(new ExplorerOptions { RefreshInterval = Interval, CatalogInterval = Interval * 2, CountCap = 5000 });
        var monitor = new BusMonitor(bus, new EntityCatalog(bus), new MessagePeeker(bus), options, NullLogger<BusMonitor>.Instance);
        await monitor.StartAsync(Ct);
        if (!shared) _cleanup.Add(bus);
        _cleanup.Add(new AsyncDisposer(async () => { await monitor.StopAsync(CancellationToken.None); monitor.Dispose(); }));
        return monitor;
    }

    private static async Task<BusSnapshot> WaitFor(BusMonitor monitor, Func<BusSnapshot, bool> condition, TimeSpan within)
    {
        var deadline = DateTime.UtcNow + within;
        while (!condition(monitor.Current))
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Snapshot condition not met within {within}. State={monitor.Current.State} Error={monitor.Current.Error}");
            await Task.Delay(100, Ct);
        }
        return monitor.Current;
    }

    [Fact]
    public async Task Monitor_ReportsCounts_AndUpdatesWithinInterval()
    {
        var q = await _entities.CreateQueueAsync();
        var monitor = await StartMonitor(app.MessagingConnectionString, app.ManagementConnectionString);
        await WaitFor(monitor, s => s.State == BusState.Connected && s.Counts.ContainsKey(q), TimeSpan.FromSeconds(10));
        var changes = 0;
        monitor.Changed += _ => Interlocked.Increment(ref changes);

        await _entities.SendAsync(q, "1", "2");
        var sent = DateTime.UtcNow;

        var snap = await WaitFor(monitor, s => s.Counts[q].Active.Value == 2, TimeSpan.FromSeconds(10));
        Assert.True(DateTime.UtcNow - sent < Interval * 2 + TimeSpan.FromSeconds(1.5), "counts should update within ~2 intervals");
        Assert.Equal(new MessageCount(0, false), snap.Counts[q].DeadLetter);
        Assert.Contains(snap.Entities, e => e.Ref.Name == q);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task Monitor_KeepsRefreshing_WhenASubscriberThrows()
    {
        var monitor = await StartMonitor(app.MessagingConnectionString, app.ManagementConnectionString);
        await WaitFor(monitor, s => s.State == BusState.Connected, TimeSpan.FromSeconds(10));
        var healthyCalls = 0;
        monitor.Changed += _ => throw new ObjectDisposedException("closed browser tab");
        monitor.Changed += _ => Interlocked.Increment(ref healthyCalls);

        var q = await _entities.CreateQueueAsync();
        await WaitFor(monitor, s => s.Counts.ContainsKey(q), TimeSpan.FromSeconds(10));
        await _entities.SendAsync(q, "1");

        await WaitFor(monitor, s => s.State == BusState.Connected && s.Counts[q].Active.Value == 1, TimeSpan.FromSeconds(10));
        Assert.True(healthyCalls > 0, "other subscribers must still be notified");
    }

    [Fact]
    public async Task Monitor_ReportsDisconnected_WhenAdminUnreachable()
    {
        const string Nowhere = "Endpoint=sb://localhost:1;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";
        var monitor = await StartMonitor(Nowhere, Nowhere);

        var snap = await WaitFor(monitor, s => s.State == BusState.Disconnected, TimeSpan.FromSeconds(5));

        Assert.False(string.IsNullOrWhiteSpace(snap.Error));
        Assert.Contains("localhost:1", snap.Error);
        Assert.Contains("Is it running?", snap.Error);
    }

    [Fact]
    public async Task Monitor_Paused_DoesNotRefresh()
    {
        var q = await _entities.CreateQueueAsync();
        var monitor = await StartMonitor(app.MessagingConnectionString, app.ManagementConnectionString);
        await WaitFor(monitor, s => s.State == BusState.Connected && s.Counts.ContainsKey(q), TimeSpan.FromSeconds(10));

        monitor.Paused = true;
        // Pausing doesn't abort a refresh already running, and on a slow machine one can take seconds.
        // Wait until the snapshot has stopped changing before checking that nothing else refreshes.
        var at = monitor.Current.At;
        for (var quiet = TimeSpan.Zero; quiet < Interval * 3;)
        {
            await Task.Delay(Interval, Ct);
            if (monitor.Current.At == at) quiet += Interval;
            else { at = monitor.Current.At; quiet = TimeSpan.Zero; }
        }
        await _entities.SendAsync(q, "1");
        await Task.Delay(Interval * 4, Ct);

        Assert.Equal(at, monitor.Current.At);
        Assert.Equal(0, monitor.Current.Counts[q].Active.Value);

        await monitor.RefreshNowAsync(); // a manual refresh still works while paused
        Assert.Equal(1, monitor.Current.Counts[q].Active.Value);
    }

    private sealed class AsyncDisposer(Func<Task> dispose) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await dispose();
    }
}
