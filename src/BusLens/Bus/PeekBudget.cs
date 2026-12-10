namespace BusLens.Bus;

/// <summary>
/// How many messages the explorer may peek, shared by everything it does (counting, the message list, search).
/// The emulator throttles the whole namespace — the app under test included, with ~10 s stalls — once anything peeks
/// more than ~100 messages a second or ~1,000 in one burst (measured on servicebus-emulator 2.0.1). A token bucket keeps
/// the explorer well below that: a burst for snappy clicks, then a steady trickle.
/// </summary>
public sealed class PeekBudget
{
    private readonly double _perSecond;
    private readonly double _burst;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private double _level;
    private long _at;
    private long _spent;
    private TaskCompletionSource _returned = NewSignal();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PeekBudget(double perSecond, int burst, TimeProvider? time = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(burst);
        _perSecond = perSecond;
        _burst = burst;
        _time = time ?? TimeProvider.System;
        _level = burst;
        _at = _time.GetTimestamp();
    }

    /// <summary>Tokens only clicks may use: bulk reads (search) leave them, so opening a queue or paging is instant even
    /// while a big search runs. (The background count leaves a larger share; see <see cref="ExplorerOptions.BackgroundReserve"/>.)</summary>
    public int Reserve { get; init; }

    /// <summary>No limit; still meters <see cref="Spent"/>. For tests and tools.</summary>
    public static PeekBudget Unlimited() => new(double.PositiveInfinity, int.MaxValue);

    /// <summary>Messages peeked so far (taken minus returned).</summary>
    public long Spent => Interlocked.Read(ref _spent);

    /// <summary>
    /// Takes up to <paramref name="want"/> now without waiting; 0 if nothing is available. Background work passes
    /// <paramref name="keep"/> so it never uses the last tokens, which stay for what a person is waiting on.
    /// </summary>
    public int TryTake(int want, int keep = 0)
    {
        if (want <= 0) return 0;
        lock (_lock)
        {
            Refill();
            var granted = (int)Math.Min(want, Math.Floor(_level - keep));
            if (granted <= 0) return 0;
            if (!double.IsPositiveInfinity(_perSecond)) _level -= granted;
            Interlocked.Add(ref _spent, granted);
            return granted;
        }
    }

    /// <summary>
    /// One message, always granted, even into debt (repaid from the refill). Single-message probes ("is anything new?")
    /// are the floor that keeps counts truthful when interactive work has used the budget; they cost at most one message
    /// per non-empty sub-queue per tick.
    /// </summary>
    public int TakeProbe()
    {
        lock (_lock)
        {
            Refill();
            if (!double.IsPositiveInfinity(_perSecond)) _level -= 1;
            Interlocked.Increment(ref _spent);
            return 1;
        }
    }

    /// <summary>
    /// Waits until anything above <paramref name="keep"/> is available, then takes up to <paramref name="want"/>. Most reads
    /// find fewer messages than they ask for and <see cref="Return"/> the rest within milliseconds, which wakes waiters at once.
    /// </summary>
    public async ValueTask<int> TakeAsync(int want, CancellationToken ct, int keep = 0)
    {
        if (want <= 0) return 0;
        while (true)
        {
            TimeSpan wait;
            Task returned;
            lock (_lock)
            {
                var granted = TryTake(want, keep);
                if (granted > 0) return granted;
                wait = TimeSpan.FromSeconds((keep + 1 - _level) / _perSecond);
                returned = _returned.Task;
            }
            if (wait < TimeSpan.FromMilliseconds(5)) wait = TimeSpan.FromMilliseconds(5);
            await Task.WhenAny(returned, Task.Delay(wait, _time, ct));
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Gives back tokens a peek did not use (it found fewer messages than it asked for).</summary>
    public void Return(int unused)
    {
        if (unused <= 0) return;
        lock (_lock)
        {
            if (!double.IsPositiveInfinity(_perSecond)) _level = Math.Min(_burst, _level + unused);
            Interlocked.Add(ref _spent, -unused);
            _returned.TrySetResult();
            _returned = NewSignal();
        }
    }

    private void Refill()
    {
        if (double.IsPositiveInfinity(_perSecond)) { _level = _burst; return; }
        var now = _time.GetTimestamp();
        _level = Math.Min(_burst, _level + _time.GetElapsedTime(_at, now).TotalSeconds * _perSecond);
        _at = now;
    }
}
