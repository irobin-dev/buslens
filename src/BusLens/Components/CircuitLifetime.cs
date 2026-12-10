using Microsoft.AspNetCore.Components.Server.Circuits;

namespace BusLens.Components;

/// <summary>
/// One per browser tab (circuit). <see cref="Token"/> is cancelled when the tab's connection drops — closed, reloaded or
/// navigated away. Blazor keeps a disconnected circuit alive for minutes in case it reconnects; long work such as a search
/// links this token so it stops at once instead of using the shared peek budget for nobody.
/// </summary>
public sealed class CircuitLifetime : CircuitHandler, IDisposable
{
    private CancellationTokenSource _cts = new();

    public CancellationToken Token => _cts.Token;

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        _cts.Cancel();
        return Task.CompletedTask;
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (_cts.IsCancellationRequested)
        {
            var old = _cts;
            _cts = new CancellationTokenSource();
            old.Dispose();
        }
        return Task.CompletedTask;
    }

    public void Dispose() => _cts.Dispose();
}
