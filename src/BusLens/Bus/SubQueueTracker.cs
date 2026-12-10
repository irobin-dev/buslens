namespace BusLens.Bus;

/// <summary>Peeks up to <paramref name="max"/> sequence numbers from <paramref name="from"/> on, oldest first; an empty list means
/// there are none. Returns null when the <see cref="PeekBudget"/> has nothing left for now.</summary>
public delegate Task<IReadOnlyList<long>?> SequencePeek(long from, int max, CancellationToken ct);

/// <summary>
/// Counts one sub-queue without re-reading all of it every tick. The emulator can't count for us (its runtime counts are
/// always 0) and re-peeking everything each second trips its namespace-wide throttling, so this keeps the sequence numbers
/// it has seen and per tick reads only what can have changed:
/// <list type="number">
/// <item>the first message: anything older than it was received or moved (consumers take from the front);</item>
/// <item>everything after the newest known message: arrivals;</item>
/// <item>a slow re-check of the whole range, resumable across ticks, for removals from the middle.</item>
/// </list>
/// An unchanged sub-queue costs at most one message per tick. One tick at a time per tracker (not thread-safe).
/// </summary>
public sealed class SubQueueTracker(int cap, TimeSpan rescanEvery, double rescanPerSecond = 10)
{
    private const int Batch = 250;
    private readonly List<long> _known = []; // ascending
    private bool _tailDone;
    private bool _scanning;
    private bool _rescanRequested;
    private long _cursor;
    private DateTimeOffset _lastPass = DateTimeOffset.MinValue;

    /// <summary>Capped while the count is a lower bound: over the cap, or not finished reading yet.</summary>
    public MessageCount Count => _known.Count > cap
        ? new MessageCount(cap, true)
        : new MessageCount(_known.Count, !_tailDone);

    /// <summary>Highest sequence number seen, if any.</summary>
    public long? Newest => _known.Count == 0 ? null : _known[^1];

    /// <summary>Re-check everything on the next tick, e.g. after the explorer itself removed messages.</summary>
    public void RescanNow() => _rescanRequested = true;

    /// <summary>Reads the first message. False when the sub-queue is empty or there was no budget: nothing more to do this tick.</summary>
    public async Task<bool> ProbeHeadAsync(SequencePeek peek, CancellationToken ct)
    {
        var head = await peek(0, 1, ct);
        if (head is null) return false;

        // Under load the emulator can answer a peek with nothing although messages exist. Forgetting a counted queue
        // costs a full re-read, so an empty answer for a non-empty queue is confirmed once (a single message, always cheap).
        if (head.Count == 0 && _known.Count > 0)
        {
            head = await peek(0, 1, ct);
            if (head is null) return false;
        }

        if (head.Count == 0)
        {
            _known.Clear();
            _tailDone = true;
            _scanning = false;
            _rescanRequested = false;
            _cursor = 0;
            return false;
        }

        var first = head[0];
        var below = LowerBound(first);
        _known.RemoveRange(0, below);
        if (_known.Count == 0 || _known[0] != first) _known.Insert(0, first);
        return true;
    }

    /// <summary>Reads arrivals: everything after the newest known message, as far as the budget allows.</summary>
    public async Task ReadTailAsync(SequencePeek peek, CancellationToken ct)
    {
        while (_known.Count <= cap)
        {
            var from = _known.Count == 0 ? 0 : _known[^1] + 1;
            var want = Math.Min(Batch, cap + 1 - _known.Count);
            var batch = await peek(from, want, ct);
            if (batch is null)
            {
                // Out of budget. One single-message probe (always allowed) still tells "nothing new" from "more to read";
                // only one, or a big queue would be read a message at a time on credit.
                var probe = want > 1 ? await peek(from, 1, ct) : null;
                if (probe is null) return;
                if (probe.Count == 0) _tailDone = true;
                else { _known.AddRange(probe); _tailDone = false; }
                return;
            }
            if (batch.Count == 0) { _tailDone = true; return; }
            _known.AddRange(batch);
            _tailDone = false;
        }
        _tailDone = true; // over the cap: Count says so
    }

    /// <summary>Continues (or starts, when due) a re-check of everything known, batch by batch.</summary>
    public async Task RescanAsync(SequencePeek peek, DateTimeOffset now, CancellationToken ct)
    {
        if (_known.Count > cap) return; // shown as "cap+": exactness below the cap is all that matters
        if (_lastPass == DateTimeOffset.MinValue && !_rescanRequested)
        {
            _lastPass = now; // the first count read everything: the re-check clock starts now
            return;
        }
        if (!_scanning)
        {
            var every = TimeSpan.FromSeconds(Math.Max(rescanEvery.TotalSeconds, _known.Count / rescanPerSecond));
            if (!_rescanRequested && now - _lastPass < every) return;
            _scanning = true;
            _rescanRequested = false;
            _cursor = 0;
        }

        while (true)
        {
            var batch = await peek(_cursor, Batch, ct);
            if (batch is null) return; // resume here next tick

            // The batch is exactly what exists in [_cursor, hi]: replace what we knew there.
            var hi = batch.Count == 0 ? long.MaxValue : batch[^1];
            var start = LowerBound(_cursor);
            var end = hi == long.MaxValue ? _known.Count : LowerBound(hi + 1);
            _known.RemoveRange(start, end - start);
            _known.InsertRange(start, batch);

            if (batch.Count == 0)
            {
                _scanning = false;
                _tailDone = true;
                _lastPass = now;
                return;
            }
            _cursor = hi + 1;
        }
    }

    private int LowerBound(long seq)
    {
        var i = _known.BinarySearch(seq);
        return i >= 0 ? i : ~i;
    }
}
