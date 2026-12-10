namespace BusLens.Tests.Unit;

public sealed class ExplorerOptionsTests
{
    [Fact]
    public void Defaults_AreValid() => Assert.Null(new ExplorerOptions().Problem());

    [Fact]
    public void BurstAtOrBelowTheClickReserve_IsRejected_BecauseSearchWouldNeverGetTokens()
    {
        var problem = new ExplorerOptions { PeekBurst = 100 }.Problem();

        Assert.NotNull(problem);
        Assert.Contains("BusLens__ClickReserve", problem);
        Assert.Contains("BusLens__PeekBurst", problem);
    }

    [Fact]
    public void BurstAtOrBelowTheBackgroundReserve_IsRejected()
    {
        var problem = new ExplorerOptions { PeekBurst = 250, ClickReserve = 100 }.Problem();

        Assert.NotNull(problem);
        Assert.Contains("BusLens__BackgroundReserve", problem);
    }

    [Fact]
    public void LowerBurst_WithLowerReserves_IsValid() =>
        Assert.Null(new ExplorerOptions { PeekBurst = 100, ClickReserve = 50, BackgroundReserve = 80 }.Problem());

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void ZeroOrNegativeRate_IsRejected_WithAClearMessage(double perSecond)
    {
        var problem = new ExplorerOptions { PeekBudgetPerSecond = perSecond }.Problem();

        Assert.NotNull(problem);
        Assert.Contains("BusLens__PeekBudgetPerSecond", problem);
    }

    [Fact]
    public void NegativeReservesAndNonPositiveSizesAndIntervals_AreRejected()
    {
        var problem = new ExplorerOptions
        {
            PeekBurst = 0,
            ClickReserve = -1,
            BackgroundReserve = -1,
            PageSize = 0,
            CountCap = 0,
            RefreshInterval = TimeSpan.Zero,
            CatalogInterval = TimeSpan.FromSeconds(-1),
            RescanInterval = TimeSpan.Zero,
        }.Problem();

        Assert.NotNull(problem);
        foreach (var name in new[] { "PeekBurst", "ClickReserve", "BackgroundReserve", "PageSize", "CountCap", "RefreshInterval", "CatalogInterval", "RescanInterval" })
            Assert.Contains("BusLens__" + name, problem);
    }
}
