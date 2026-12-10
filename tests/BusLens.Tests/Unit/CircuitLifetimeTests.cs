using BusLens.Components;

namespace BusLens.Tests.Unit;

public sealed class CircuitLifetimeTests
{
    [Fact]
    public async Task Token_IsCancelled_WhenTheConnectionGoesDown_AndRenewedWhenItComesBack()
    {
        var lifetime = new CircuitLifetime();
        var first = lifetime.Token;
        Assert.False(first.IsCancellationRequested);

        await lifetime.OnConnectionDownAsync(null!, CancellationToken.None); // tab closed or network gone

        Assert.True(first.IsCancellationRequested);

        await lifetime.OnConnectionUpAsync(null!, CancellationToken.None);
        Assert.False(lifetime.Token.IsCancellationRequested);
    }
}
