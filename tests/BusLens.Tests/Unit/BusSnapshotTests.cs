namespace BusLens.Tests.Unit;

/// <summary>BusMonitor raises Changed only when !SameContentAs; the timestamp alone is not a change.</summary>
public class BusSnapshotTests
{
    private static BusSnapshot Snap(int active, DateTimeOffset at, BusState state = BusState.Connected, string? error = null) => new(
        state, error, at,
        [new EntityInfo(new EntityRef(EntityKind.Queue, "q", null), false, false)],
        new Dictionary<string, EntityCounts> { ["q"] = new(new MessageCount(active, false), new MessageCount(0, false)) });

    [Fact]
    public void SameContent_IgnoresTimestamp() =>
        Assert.True(Snap(1, DateTimeOffset.UtcNow).SameContentAs(Snap(1, DateTimeOffset.UtcNow.AddSeconds(3))));

    [Fact]
    public void DifferentCount_IsAChange() =>
        Assert.False(Snap(1, DateTimeOffset.UtcNow).SameContentAs(Snap(2, DateTimeOffset.UtcNow)));

    [Fact]
    public void DifferentState_IsAChange() =>
        Assert.False(Snap(1, DateTimeOffset.UtcNow).SameContentAs(Snap(1, DateTimeOffset.UtcNow, BusState.Disconnected, "down")));

    [Fact]
    public void DifferentEntities_IsAChange()
    {
        var a = Snap(1, DateTimeOffset.UtcNow);
        var b = a with { Entities = [.. a.Entities, new EntityInfo(new EntityRef(EntityKind.Queue, "r", null), false, false)] };
        Assert.False(a.SameContentAs(b));
    }
}
