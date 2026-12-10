using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using BusLens.Tests;

[assembly: AssemblyFixture(typeof(ExplorerAppFixture))]

namespace BusLens.Tests;

/// <summary>
/// Starts the test app host (tests/BusLens.TestHost) once for the whole test assembly: a fresh (session-lifetime)
/// emulator with a small order-processing topology, and BusLens on a random port. There is no sample app:
/// tests seed messages themselves through <see cref="Client"/> (see <see cref="TestEntities"/>).
/// </summary>
public sealed class ExplorerAppFixture : IAsyncLifetime
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(6);

    public DistributedApplication App { get; private set; } = null!;
    public string MessagingConnectionString { get; private set; } = "";
    public string ManagementConnectionString { get; private set; } = "";
    public Uri? ExplorerUrl { get; private set; }

    /// <summary>Shared by all tests: the emulator allows only 10 connections, and every client is one.</summary>
    public ServiceBusClient Client { get; private set; } = null!;

    /// <summary>Shared explorer connection for tests that exercise the Bus classes directly.</summary>
    public BusConnection Bus { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        using var cts = new CancellationTokenSource(StartTimeout);

        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.BusLens_TestHost>(
            ["Emulator:Lifetime=Session", "BusLens:Port=0"], cts.Token);

        App = await builder.BuildAsync(cts.Token);
        await App.StartAsync(cts.Token);
        _logPump = PumpExplorerLogsAsync(_stop.Token);

        await App.ResourceNotifications.WaitForResourceHealthyAsync("sb", cts.Token);

        MessagingConnectionString = await App.GetConnectionStringAsync("sb", cts.Token)
            ?? throw new InvalidOperationException("No 'sb' connection string.");
        ManagementConnectionString = await App.GetConnectionStringAsync("sb-admin", cts.Token)
            ?? throw new InvalidOperationException("No 'sb-admin' connection string.");

        await App.ResourceNotifications.WaitForResourceHealthyAsync("buslens", cts.Token);
        ExplorerUrl = App.GetEndpoint("buslens", "http");

        Client = new ServiceBusClient(MessagingConnectionString);
        Bus = new BusConnection(MessagingConnectionString, ManagementConnectionString);
    }

    private readonly CancellationTokenSource _stop = new();
    private Task? _logPump;

    /// <summary>The explorer's own console output, for diagnosing UI test failures.</summary>
    public static string ExplorerLogPath { get; } = Path.Combine(AppContext.BaseDirectory, "buslens.log");

    private async Task PumpExplorerLogsAsync(CancellationToken ct)
    {
        try
        {
            await using var file = new StreamWriter(ExplorerLogPath, append: false) { AutoFlush = true };
            var logs = App.Services.GetRequiredService<ResourceLoggerService>();
            string? id = null;
            await foreach (var e in App.ResourceNotifications.WatchAsync(ct))
                if (e.Resource.Name == "buslens") { id = e.ResourceId; break; }
            await file.WriteLineAsync($"# watching {id}");
            await foreach (var batch in logs.WatchAsync(id!).WithCancellation(ct))
                foreach (var line in batch)
                    await file.WriteLineAsync(line.Content);
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_logPump is not null) await _logPump;
        if (Bus is not null) await Bus.DisposeAsync();
        if (Client is not null) await Client.DisposeAsync();
        if (App is not null) await App.DisposeAsync();
    }
}
