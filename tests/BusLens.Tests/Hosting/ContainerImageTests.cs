using Aspire.Hosting;
using Aspire.Hosting.Testing;

namespace BusLens.Tests.Hosting;

/// <summary>
/// Runs the published image next to its own emulator, the way other repositories use it (AddBusLens without a project),
/// and checks it reaches the emulator over the Aspire container network.
/// Build the image first: dotnet publish src/BusLens -c Release -t:PublishContainer (gives buslens:1.0.0).
/// It runs on its own after the parallel tests (a second emulator and SQL Server starting next to them slows the
/// shared emulator enough to time out UI tests).
/// </summary>
[Collection(nameof(ContainerImageTests))]
public class ContainerImageTests
{
    /// <summary>The image the SDK builds locally (ContainerRepository=buslens), tagged with the version.</summary>
    private const string LocalImage = "buslens";

    /// <summary>AppHost assemblies whose orchestrator (DCP) settings this test can borrow; the first one present is used.</summary>
    private static readonly string[] AppHostAssemblies = ["BusLens.TestHost", "BusLens.Sample.AppHost"];

    [Fact]
    public async Task ContainerOverload_ReachesTheEmulator_OverTheContainerNetwork()
    {
        var ct = TestContext.Current.CancellationToken;
        var tag = typeof(BusLensExtensions).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
        Assert.SkipUnless(await ImageExistsAsync($"{LocalImage}:{tag}"),
            $"Build the image first: dotnet publish src/BusLens -c Release -t:PublishContainer (needs {LocalImage}:{tag})");
        var appHost = AppHostAssemblies.FirstOrDefault(a => File.Exists(Path.Combine(AppContext.BaseDirectory, a + ".dll")));
        Assert.SkipWhen(appHost is null, "No AppHost assembly next to the tests to borrow orchestrator settings from.");

        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            AssemblyName = appHost, // borrows its orchestrator settings only
            DisableDashboard = true,
        });
        var sb = builder.AddAzureServiceBus("sbc").RunAsEmulator();
        sb.AddServiceBusQueue("probe-queue");
        builder.AddBusLens("buslens-image", sb, port: null, image: LocalImage);

        await using var app = builder.Build();
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("buslens-image", ct).WaitAsync(TimeSpan.FromMinutes(4), ct);

        using var http = app.CreateHttpClient("buslens-image", "http");
        Assert.Equal("Healthy", await http.GetStringAsync("/health", ct));

        var deadline = DateTime.UtcNow.AddSeconds(30);
        string html;
        do
        {
            await Task.Delay(1000, ct);
            html = await http.GetStringAsync("/", ct);
        } while (!html.Contains("probe-queue") && DateTime.UtcNow < deadline);

        Assert.Contains("probe-queue", html);
        Assert.DoesNotContain("Can't reach the Service Bus emulator", html);
    }

    private static async Task<bool> ImageExistsAsync(string image)
    {
        try
        {
            using var docker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ContainerCli(), ["image", "inspect", image])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            await docker.WaitForExitAsync();
            return docker.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // no container CLI installed
        }
    }

    /// <summary>docker, or podman when Aspire is told to use it (ASPIRE_CONTAINER_RUNTIME=podman).</summary>
    private static string ContainerCli() =>
        Environment.GetEnvironmentVariable("ASPIRE_CONTAINER_RUNTIME") is { Length: > 0 } runtime ? runtime : "docker";
}

[CollectionDefinition(nameof(ContainerImageTests), DisableParallelization = true)]
public sealed class ContainerImageTestsCollection;
