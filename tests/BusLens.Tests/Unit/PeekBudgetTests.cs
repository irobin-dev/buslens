namespace BusLens.Tests.Unit;

public sealed class PeekBudgetTests
{
    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    [Fact]
    public void StartsFull_GrantsUpToTheBurst_ThenNothing()
    {
        var budget = new PeekBudget(perSecond: 50, burst: 400, new ManualTime());

        Assert.Equal(250, budget.TryTake(250));
        Assert.Equal(150, budget.TryTake(250)); // partial grant: what is left
        Assert.Equal(0, budget.TryTake(1));
        Assert.Equal(400, budget.Spent);
    }

    [Fact]
    public void Refills_AtTheRate_ButNeverAboveTheBurst()
    {
        var time = new ManualTime();
        var budget = new PeekBudget(perSecond: 50, burst: 400, time);
        budget.TryTake(400);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(50, budget.TryTake(1000));

        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(400, budget.TryTake(1000));
    }

    [Fact]
    public void Background_TakesOnlyAboveTheReserve()
    {
        var budget = new PeekBudget(perSecond: 50, burst: 400, new ManualTime());

        Assert.Equal(250, budget.TryTake(1000, keep: 150));
        Assert.Equal(0, budget.TryTake(1, keep: 150));
        Assert.Equal(150, budget.TryTake(1000)); // interactive work still gets the reserve
    }

    [Fact]
    public void Return_GivesBackWhatAPeekDidNotUse()
    {
        var budget = new PeekBudget(perSecond: 50, burst: 400, new ManualTime());
        var granted = budget.TryTake(250);

        budget.Return(granted - 3); // the peek found only 3 messages

        Assert.Equal(3, budget.Spent);
        Assert.Equal(397, budget.TryTake(1000));
    }

    [Fact]
    public async Task TakeAsync_WaitsForTheRefill_WhenEmpty()
    {
        var budget = new PeekBudget(perSecond: 20, burst: 100); // one message every 50 ms
        budget.TryTake(100);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var granted = await budget.TakeAsync(50, TestContext.Current.CancellationToken);

        Assert.True(granted >= 1);
        Assert.InRange(timer.ElapsedMilliseconds, 30, 2000);
    }

    [Fact]
    public void TakeProbe_AlwaysGrantsOne_EvenIntoDebt()
    {
        var time = new ManualTime();
        var budget = new PeekBudget(perSecond: 50, burst: 400, time);
        budget.TryTake(400);

        Assert.Equal(1, budget.TakeProbe());
        Assert.Equal(1, budget.TakeProbe());
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(48, budget.TryTake(1000)); // the debt is repaid from the refill
    }

    [Fact]
    public async Task TakeAsync_WakesAsSoonAsTokensAreReturned()
    {
        var budget = new PeekBudget(perSecond: 1, burst: 10); // a refill alone would take a second
        var held = budget.TryTake(10);

        var waiting = budget.TakeAsync(250, TestContext.Current.CancellationToken).AsTask();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        budget.Return(held - 2); // a peek found only 2 messages

        Assert.True(await waiting >= 8);
        Assert.True(timer.ElapsedMilliseconds < 300, $"woke after {timer.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task TakeAsync_WithAReserve_WaitsUntilThereIsMoreThanTheReserve()
    {
        var budget = new PeekBudget(perSecond: 1, burst: 100);
        var held = budget.TryTake(60); // 40 left, below a reserve of 50

        var bulk = budget.TakeAsync(250, TestContext.Current.CancellationToken, keep: 50).AsTask();
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.False(bulk.IsCompleted, "bulk work must not dip into the reserve kept for clicks");
        Assert.Equal(10, budget.TryTake(10)); // a click still gets tokens at once

        budget.Return(held); // 90 left
        Assert.InRange(await bulk, 39, 41);
    }

    [Fact]
    public async Task Unlimited_NeverWaitsOrRunsOut()
    {
        var budget = PeekBudget.Unlimited();
        for (var i = 0; i < 100; i++)
            Assert.Equal(250, await budget.TakeAsync(250, TestContext.Current.CancellationToken));
        Assert.Equal(250, budget.TryTake(250, keep: 150));
    }
}
