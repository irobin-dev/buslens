namespace BusLens.Tests.Unit;

/// <summary>
/// The tracker counts a sub-queue without re-reading every message each tick. These tests run it against an
/// in-memory queue and count how many messages each tick actually reads.
/// </summary>
public sealed class SubQueueTrackerTests
{
    private static readonly TimeSpan RescanEvery = TimeSpan.FromSeconds(5);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A queue of sequence numbers, peeked like the real thing, with a per-tick message allowance.</summary>
    private sealed class FakeQueue
    {
        public SortedSet<long> Seqs { get; } = [];
        private long _next = 1;
        public int Allowance { get; set; } = int.MaxValue;
        public int Read { get; private set; }

        /// <summary>The next N peeks come back empty although messages exist, as the emulator does under load.</summary>
        public int SpuriousEmpty { get; set; }

        public void Add(int n) { for (var i = 0; i < n; i++) Seqs.Add(_next++); }

        public Task<IReadOnlyList<long>?> Peek(long from, int max, CancellationToken _)
        {
            // Like PeekBudget: single-message probes always run (into debt); bigger reads need allowance.
            if (Allowance <= 0 && max > 1) return Task.FromResult<IReadOnlyList<long>?>(null);
            if (SpuriousEmpty > 0) { SpuriousEmpty--; return Task.FromResult<IReadOnlyList<long>?>(Array.Empty<long>()); }
            var take = max == 1 ? 1 : Math.Min(max, Allowance);
            var batch = Seqs.Where(s => s >= from).Take(take).ToList();
            Allowance -= batch.Count;
            Read += batch.Count;
            return Task.FromResult<IReadOnlyList<long>?>(batch);
        }

        public void ResetMeter(int allowance = int.MaxValue) { Read = 0; Allowance = allowance; }
    }

    private static async Task Tick(SubQueueTracker t, FakeQueue q, DateTimeOffset now)
    {
        if (await t.ProbeHeadAsync(q.Peek, Ct))
        {
            await t.ReadTailAsync(q.Peek, Ct);
            await t.RescanAsync(q.Peek, now, Ct);
        }
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OneSpuriousEmptyPeek_DoesNotForgetTheQueue()
    {
        var q = new FakeQueue();
        q.Add(300);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);
        q.ResetMeter();

        q.SpuriousEmpty = 1;
        await Tick(t, q, T0.AddSeconds(1));
        await Tick(t, q, T0.AddSeconds(2));

        Assert.Equal(new MessageCount(300, false), t.Count);
        Assert.True(q.Read <= 10, $"read {q.Read} messages after one empty peek: it forgot the queue and re-read it");
    }

    [Fact]
    public async Task FirstTick_CountsExactly()
    {
        var q = new FakeQueue();
        q.Add(300);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);

        await Tick(t, q, T0);

        Assert.Equal(new MessageCount(300, false), t.Count);
    }

    [Fact]
    public async Task FirstCount_ReadsEachMessageOnce()
    {
        var q = new FakeQueue();
        q.Add(300);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);

        await Tick(t, q, T0);
        await Tick(t, q, T0.AddSeconds(1));

        Assert.Equal(new MessageCount(300, false), t.Count);
        Assert.True(q.Read <= 302, $"read {q.Read} messages to count 300: the first count is already a full scan");
    }

    [Fact]
    public async Task EmptyQueue_CountsZero_AndReadsNothing()
    {
        var q = new FakeQueue();
        var t = new SubQueueTracker(cap: 5000, RescanEvery);

        await Tick(t, q, T0);

        Assert.Equal(new MessageCount(0, false), t.Count);
        Assert.Equal(0, q.Read);
    }

    [Fact]
    public async Task UnchangedQueue_ReadsAtMostOneMessagePerTick()
    {
        var q = new FakeQueue();
        q.Add(2000);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        q.ResetMeter();
        await Tick(t, q, T0.AddSeconds(1));

        Assert.Equal(new MessageCount(2000, false), t.Count);
        Assert.True(q.Read <= 1, $"read {q.Read} messages for an unchanged queue");
    }

    [Fact]
    public async Task NewMessages_AreCounted_ReadingOnlyTheNewOnes()
    {
        var q = new FakeQueue();
        q.Add(1000);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        q.Add(7);
        q.ResetMeter();
        await Tick(t, q, T0.AddSeconds(1));

        Assert.Equal(new MessageCount(1007, false), t.Count);
        Assert.True(q.Read <= 8, $"read {q.Read} messages to find 7 new ones");
    }

    [Fact]
    public async Task MessagesTakenFromTheFront_AreCounted_WithoutARescan()
    {
        var q = new FakeQueue();
        q.Add(1000);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        foreach (var s in q.Seqs.Take(40).ToList()) q.Seqs.Remove(s); // a consumer completed the oldest 40
        q.ResetMeter();
        await Tick(t, q, T0.AddSeconds(1));

        Assert.Equal(new MessageCount(960, false), t.Count);
        Assert.True(q.Read <= 1);
    }

    [Fact]
    public async Task MessagesRemovedFromTheMiddle_AreCaughtByTheRescan()
    {
        var q = new FakeQueue();
        q.Add(100);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        q.Seqs.Remove(50);
        q.Seqs.Remove(51);
        await Tick(t, q, T0.AddSeconds(1));
        Assert.Equal(100, t.Count.Value); // not due yet: stale is allowed briefly

        await Tick(t, q, T0.AddSeconds(11)); // due after max(5 s, 100 messages at 10/s)
        Assert.Equal(new MessageCount(98, false), t.Count);
    }

    [Fact]
    public async Task RescanNow_CatchesMiddleRemovals_OnTheNextTick()
    {
        var q = new FakeQueue();
        q.Add(100);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        q.Seqs.Remove(50);
        t.RescanNow(); // e.g. after the explorer deleted a message
        await Tick(t, q, T0.AddMilliseconds(10));

        Assert.Equal(new MessageCount(99, false), t.Count);
    }

    [Fact]
    public async Task LowAllowance_ShowsALowerBound_ThenConverges()
    {
        var q = new FakeQueue();
        q.Add(1000);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);

        q.ResetMeter(allowance: 300);
        await Tick(t, q, T0);
        Assert.True(t.Count.Capped, "an unfinished count must show as 'N+'");
        Assert.InRange(t.Count.Value, 1, 302); // the allowance plus the always-allowed single-message probes

        for (var i = 1; i <= 5; i++)
        {
            q.ResetMeter(allowance: 300);
            await Tick(t, q, T0.AddSeconds(i));
        }
        Assert.Equal(new MessageCount(1000, false), t.Count);
    }

    [Fact]
    public async Task NoAllowance_StillShowsThatMoreArrived()
    {
        var q = new FakeQueue();
        q.Add(10);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        q.Add(5);
        q.ResetMeter(allowance: 0);
        await Tick(t, q, T0.AddSeconds(1));

        Assert.True(t.Count.Capped, "more arrived but couldn't be read yet: must show as 'N+'");
        Assert.InRange(t.Count.Value, 11, 15);
    }

    [Fact]
    public async Task NoAllowance_StillConfirmsASmallQueue()
    {
        var q = new FakeQueue();
        q.Add(1);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);

        q.ResetMeter(allowance: 0); // interactive work used the whole budget
        await Tick(t, q, T0);

        Assert.Equal(new MessageCount(1, false), t.Count); // not stuck at "1+"
    }

    [Fact]
    public async Task BigQueue_StopsAtTheCap()
    {
        var q = new FakeQueue();
        q.Add(60);
        var t = new SubQueueTracker(cap: 50, RescanEvery);

        await Tick(t, q, T0);
        q.ResetMeter();
        await Tick(t, q, T0.AddSeconds(1));

        Assert.Equal(new MessageCount(50, true), t.Count);
        Assert.True(q.Read <= 2, $"read {q.Read} messages on a capped queue");
    }

    [Fact]
    public async Task QueueEmptied_CountsZero()
    {
        var q = new FakeQueue();
        q.Add(500);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);

        q.Seqs.Clear();
        await Tick(t, q, T0.AddSeconds(1));

        Assert.Equal(new MessageCount(0, false), t.Count);
    }

    [Fact]
    public async Task RescanOfABigQueue_IsSpreadOverTicks_AndStaysWithinTheAllowance()
    {
        var q = new FakeQueue();
        q.Add(2000);
        var t = new SubQueueTracker(cap: 5000, RescanEvery);
        await Tick(t, q, T0);
        q.Seqs.Remove(1500);

        // A big queue is re-checked less often: about 10 messages a second, so 2,000 messages every ~200 s.
        q.ResetMeter();
        await Tick(t, q, T0.AddSeconds(30));
        Assert.True(q.Read <= 1, $"re-checked a 2,000-message queue after 30 s (read {q.Read})");

        var now = T0.AddSeconds(200);
        for (var i = 0; i < 12 && t.Count.Value != 1999; i++)
        {
            q.ResetMeter(allowance: 250);
            await Tick(t, q, now = now.AddSeconds(1));
            Assert.True(q.Read <= 250);
        }

        Assert.Equal(new MessageCount(1999, false), t.Count);
    }
}
