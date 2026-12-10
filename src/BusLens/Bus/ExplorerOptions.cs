namespace BusLens.Bus;

public sealed class ExplorerOptions
{
    public string MessagingConnectionString { get; set; } = "";
    public string ManagementConnectionString { get; set; } = "";
    /// <summary>How often counts refresh. Each tick reads only what can have changed (see <see cref="SubQueueTracker"/>).</summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How often the entity list is re-read, in the background (each admin list call costs ~250 ms on the emulator).
    /// A changed list is published as soon as it arrives.</summary>
    public TimeSpan CatalogInterval { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>Rows per page. Each page read costs about this many peeked messages from the budget; ~25 fit on screen.</summary>
    public int PageSize { get; set; } = 50;
    public int CountCap { get; set; } = 5000;

    /// <summary>Messages the explorer may peek per second, sustained. The emulator throttles the whole namespace — the app
    /// under test included, ~10 s stalls — when its allowance (~500–1,000 messages, slow refill) runs out: 100/s trips it
    /// within seconds, and 50/s plus a 400 burst tripped it during minutes of back-to-back searches. 40/s for 2 minutes
    /// alongside app traffic was clean.</summary>
    public double PeekBudgetPerSecond { get; set; } = 40;

    /// <summary>Messages the explorer may peek at once after a quiet spell; under the ~500 the emulator absorbs at once.</summary>
    public int PeekBurst { get; set; } = 300;

    /// <summary>Of the burst, what only clicks may use: searches leave it, so opening a queue (~75 messages) or
    /// "Load more" (~50) stays instant while a big search runs.</summary>
    public int ClickReserve { get; set; } = 150;

    /// <summary>What the background count leaves: it runs on the refill and never delays a search or a click.</summary>
    public int BackgroundReserve { get; set; } = 250;

    /// <summary>How often a sub-queue is re-checked for messages removed from its middle; big ones less often (~10 messages/s each).</summary>
    public TimeSpan RescanInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Null when the settings work together; otherwise what is wrong, by environment variable name. Checked once at
    /// startup: a burst at or below a reserve would leave search waiting forever and counting stuck on single-message probes.</summary>
    public string? Problem()
    {
        var problems = new List<string>();
        if (!(PeekBudgetPerSecond > 0))
            problems.Add($"BusLens__PeekBudgetPerSecond must be greater than 0 (it is {PeekBudgetPerSecond}). Lower it, e.g. to 10, to read less.");
        if (PeekBurst <= 0)
            problems.Add($"BusLens__PeekBurst must be greater than 0 (it is {PeekBurst}).");
        if (ClickReserve < 0)
            problems.Add($"BusLens__ClickReserve must be 0 or more (it is {ClickReserve}).");
        if (BackgroundReserve < 0)
            problems.Add($"BusLens__BackgroundReserve must be 0 or more (it is {BackgroundReserve}).");
        if (PeekBurst > 0 && ClickReserve >= PeekBurst)
            problems.Add($"BusLens__ClickReserve ({ClickReserve}) must be less than BusLens__PeekBurst ({PeekBurst}), or search never gets to read. " +
                         "Lower the reserve along with the burst, e.g. about half of it.");
        if (PeekBurst > 0 && BackgroundReserve >= PeekBurst)
            problems.Add($"BusLens__BackgroundReserve ({BackgroundReserve}) must be less than BusLens__PeekBurst ({PeekBurst}), or counts stop moving. " +
                         "Lower the reserve along with the burst, e.g. to about 80% of it.");
        if (PageSize <= 0)
            problems.Add($"BusLens__PageSize must be greater than 0 (it is {PageSize}).");
        if (CountCap <= 0)
            problems.Add($"BusLens__CountCap must be greater than 0 (it is {CountCap}).");
        if (RefreshInterval <= TimeSpan.Zero)
            problems.Add($"BusLens__RefreshInterval must be greater than 0 (it is {RefreshInterval}).");
        if (CatalogInterval <= TimeSpan.Zero)
            problems.Add($"BusLens__CatalogInterval must be greater than 0 (it is {CatalogInterval}).");
        if (RescanInterval <= TimeSpan.Zero)
            problems.Add($"BusLens__RescanInterval must be greater than 0 (it is {RescanInterval}).");
        if (problems.Count == 0) return null;

        return "BusLens can't start: its settings don't fit together." + Environment.NewLine +
               string.Join(Environment.NewLine, problems.Select(p => "  - " + p)) + Environment.NewLine +
               "See https://github.com/irobin-dev/buslens/blob/main/docs/limits.md#tuning";
    }
}
