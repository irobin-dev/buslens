using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;

namespace BusLens.Bus;

public enum BusState { Connecting, Connected, Disconnected }

/// <param name="Counts">Keyed by <see cref="EntityRef.Path"/>. Topics and session entities have no entry.</param>
public sealed record BusSnapshot(
    BusState State,
    string? Error,
    DateTimeOffset At,
    IReadOnlyList<EntityInfo> Entities,
    IReadOnlyDictionary<string, EntityCounts> Counts)
{
    public static readonly BusSnapshot Initial = new(BusState.Connecting, null, DateTimeOffset.MinValue, [], new Dictionary<string, EntityCounts>());

    /// <summary>Same state, entities and counts (the timestamp is ignored).</summary>
    public bool SameContentAs(BusSnapshot other) =>
        State == other.State &&
        Error == other.Error &&
        Entities.SequenceEqual(other.Entities) &&
        Counts.Count == other.Counts.Count &&
        Counts.All(kv => other.Counts.TryGetValue(kv.Key, out var c) && c == kv.Value);
}

/// <summary>
/// Keeps an up-to-date picture of the emulator: every <see cref="ExplorerOptions.RefreshInterval"/> it lists entities
/// and counts each queue and subscription by peeking — incrementally and within the shared <see cref="PeekBudget"/>, so
/// watching the bus never throttles the app under test. All UI circuits share this one snapshot.
/// </summary>
public sealed class BusMonitor(
    BusConnection bus,
    EntityCatalog catalog,
    MessagePeeker peeker,
    IOptions<ExplorerOptions> options,
    ILogger<BusMonitor> logger) : BackgroundService
{
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly ExplorerOptions _options = options.Value;
    private volatile BusSnapshot _current = BusSnapshot.Initial;

    public BusSnapshot Current => _current;

    /// <summary>Raised (on a background thread) only when entities, counts or connection state differ from the last snapshot.</summary>
    public event Action<BusSnapshot>? Changed;

    /// <summary>Pauses the automatic refresh. <see cref="RefreshNowAsync"/> still works.</summary>
    public bool Paused { get; set; }

    /// <summary>Re-reads all counts now and waits for it. <paramref name="includeEntities"/> also re-reads the entity list
    /// (slower: the emulator's admin API takes ~250 ms per call, more when busy) — only needed when entities may have changed.
    /// Counts are fully re-checked (an action may have removed messages from the middle of a queue).</summary>
    public Task RefreshNowAsync(bool includeEntities = true) => TickAsync(forceCatalog: includeEntities, forceCounts: true, CancellationToken.None);

    private volatile IReadOnlyList<EntityInfo>? _entities;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TimeSpan> _lastTimings = new();
    private DateTimeOffset _catalogAt;
    private Task _catalogTask = Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.RefreshInterval);
        do
        {
            if (Paused) continue;
            try
            {
                await TickAsync(forceCatalog: false, forceCounts: false, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Refresh tick failed; retrying on the next tick");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>
    /// Counts every tick. The entity list is read synchronously only when unknown (start-up, after a disconnect, or a
    /// manual refresh); otherwise it is re-read in the background so a slow admin call never delays the counts.
    /// </summary>
    private async Task TickAsync(bool forceCatalog, bool forceCounts, CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            BusSnapshot next;
            try
            {
                if (forceCatalog || _entities is null)
                {
                    _entities = await catalog.ListAsync(ct);
                    _catalogAt = DateTimeOffset.UtcNow;
                }
                else if (DateTimeOffset.UtcNow - _catalogAt >= _options.CatalogInterval && _catalogTask.IsCompleted)
                {
                    _catalogAt = DateTimeOffset.UtcNow;
                    _catalogTask = RefreshCatalogInBackgroundAsync(ct);
                }

                var entities = _entities;
                var counts = await CountAllAsync(entities, forceCounts, ct);
                next = new BusSnapshot(BusState.Connected, null, DateTimeOffset.UtcNow, _entities ?? entities, counts);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Refresh failed");
                _entities = null; // re-read the list as soon as the emulator is back
                next = _current with
                {
                    State = BusState.Disconnected,
                    Error = $"Can't reach the Service Bus emulator at {bus.ManagementEndpoint}. Is it running?",
                    At = DateTimeOffset.UtcNow,
                };
            }

            var previous = _current;
            _current = next;
            if (!next.SameContentAs(previous))
                Notify(next);
        }
        finally
        {
            _refreshLock.Release();
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (took > TimeSpan.FromSeconds(1))
                logger.LogInformation("Slow refresh: {Ms} ms for {Count} entities; slowest: {Slowest}", (int)took.TotalMilliseconds, _entities?.Count,
                    string.Join(", ", _lastTimings.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{kv.Key}={(int)kv.Value.TotalMilliseconds}ms")));
        }
    }

    /// <summary>Each subscriber (one per browser tab) is isolated: a tab that just closed must not stop the refresh loop.</summary>
    private void Notify(BusSnapshot snapshot)
    {
        if (Changed is not { } handlers) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<BusSnapshot>>())
        {
            try { handler(snapshot); }
            catch (Exception ex) { logger.LogDebug(ex, "A Changed subscriber failed"); }
        }
    }

    private async Task RefreshCatalogInBackgroundAsync(CancellationToken ct)
    {
        try
        {
            var list = await catalog.ListAsync(ct);
            if (_entities is { } current && !current.SequenceEqual(list))
            {
                _entities = list;
                // Show new/removed entities now instead of at the next tick.
                _ = Task.Run(() => TickAsync(forceCatalog: false, forceCounts: false, ct), CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Background entity list failed; retrying on the next pass");
        }
        catch (OperationCanceledException) { }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, SubQueueKind Sub), SubQueueTracker> _trackers = new();
    private int _rotation;

    /// <summary>
    /// Counts incrementally (see <see cref="SubQueueTracker"/>) within the shared <see cref="PeekBudget"/>, leaving
    /// <see cref="ExplorerOptions.BackgroundReserve"/> for searches and clicks.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, EntityCounts>> CountAllAsync(IReadOnlyList<EntityInfo> entities, bool force, CancellationToken ct)
    {
        var counted = entities.Where(e => e.Ref.Kind != EntityKind.Topic && !e.RequiresSession).ToList();
        var work = new List<(EntityInfo Info, SubQueueKind Sub, SubQueueTracker Tracker)>();
        var live = new HashSet<(string, SubQueueKind)>();
        foreach (var info in counted)
            foreach (var sub in info.ForwardTo is null ? [SubQueueKind.Active, SubQueueKind.DeadLetter] : new[] { SubQueueKind.DeadLetter })
            {
                // An auto-forwarder's active queue is always empty and can't be browsed: no need to ask.
                var key = (info.Ref.Path, sub);
                live.Add(key);
                var tracker = _trackers.GetOrAdd(key, _ => new SubQueueTracker(_options.CountCap, _options.RescanInterval));
                if (force) tracker.RescanNow();
                work.Add((info, sub, tracker));
            }
        foreach (var key in _trackers.Keys.Where(k => !live.Contains(k)).ToList()) _trackers.TryRemove(key, out _);
        foreach (var key in _lastTimings.Keys.Where(k => !live.Contains((k, SubQueueKind.Active)) && !live.Contains((k, SubQueueKind.DeadLetter))).ToList())
            _lastTimings.TryRemove(key, out _);

        if (work.Count > 0) // take turns being first, so a short budget isn't always spent on the same sub-queues
        {
            var shift = (int)((uint)Interlocked.Increment(ref _rotation) % (uint)work.Count);
            work = [.. work.Skip(shift), .. work.Take(shift)];
        }

        var keep = force ? 0 : _options.BackgroundReserve;
        var gone = new System.Collections.Concurrent.ConcurrentBag<EntityRef>();
        var now = DateTimeOffset.UtcNow;
        foreach (var k in _lastTimings.Keys) _lastTimings[k] = TimeSpan.Zero;

        // One pass per sub-queue: first message, then arrivals, then the re-check. A sub-queue that is slow to answer
        // (e.g. being deleted) costs the tick once. The rotation above shares a short budget fairly across ticks.
        await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (w, token) =>
            {
                if (gone.Contains(w.Info.Ref)) return;
                SequencePeek peek = (from, max, c) => peeker.TryPeekSequencesAsync(w.Info.Ref, w.Sub, from, max, keep, c);
                var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    if (await w.Tracker.ProbeHeadAsync(peek, token))
                    {
                        await w.Tracker.ReadTailAsync(peek, token);
                        await w.Tracker.RescanAsync(peek, now, token);
                    }
                }
                catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
                {
                    gone.Add(w.Info.Ref); // deleted since it was listed
                }
                finally
                {
                    var took = System.Diagnostics.Stopwatch.GetElapsedTime(t0);
                    _lastTimings.AddOrUpdate(w.Info.Ref.Path, took, (_, was) => was + took);
                }
            });

        if (!gone.IsEmpty && _entities is { } current)
        {
            var removed = gone.ToHashSet();
            _entities = current.Where(e => !removed.Contains(e.Ref)
                && !(e.Ref.Kind == EntityKind.Subscription && removed.Contains(new EntityRef(EntityKind.Topic, e.Ref.TopicName!, null)))).ToList();
        }

        var none = new MessageCount(0, false);
        var map = new Dictionary<string, EntityCounts>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in counted)
        {
            if (gone.Contains(info.Ref)) continue;
            var active = info.ForwardTo is null ? _trackers[(info.Ref.Path, SubQueueKind.Active)].Count : none;
            map[info.Ref.Path] = new EntityCounts(active, _trackers[(info.Ref.Path, SubQueueKind.DeadLetter)].Count);
        }
        return map;
    }

    public override void Dispose()
    {
        _refreshLock.Dispose();
        base.Dispose();
    }
}
