using BusLens;
using BusLens.Bus;
using BusLens.Components;
using Microsoft.FluentUI.AspNetCore.Components;

// "BusLens health": a probe for container health checks (the image has no curl or wget).
if (args is ["health", ..])
    return await HealthProbe.RunAsync();

var builder = WebApplication.CreateBuilder(args);

// Serve package assets (Fluent UI, Blazor) when run from build output in any environment; a no-op when published.
builder.WebHost.UseStaticWebAssets();

// Local development only: refuse to start against anything but the emulator.
var messaging = builder.Configuration.GetConnectionString("messaging");
var management = builder.Configuration.GetConnectionString("management");
if (StartupCheck.Problem(messaging, management) is { } problem)
{
    Console.Error.WriteLine(problem);
    return 2;
}

// Settings: BusLens__PeekBudgetPerSecond=40 (or "BusLens": { ... } in appsettings.json). See docs/install.md#settings.
// Checked here, like the connection strings, so a bad combination (e.g. a burst below a reserve) is a clear message, not a hang.
if ((builder.Configuration.GetSection("BusLens").Get<ExplorerOptions>() ?? new ExplorerOptions()).Problem() is { } settingsProblem)
{
    Console.Error.WriteLine(settingsProblem);
    return 2;
}
builder.Services.Configure<ExplorerOptions>(builder.Configuration.GetSection("BusLens"));
builder.Services.PostConfigure<ExplorerOptions>(o =>
{
    o.MessagingConnectionString = messaging!;
    o.ManagementConnectionString = management!;
});

builder.Services.AddSingleton<BusConnection>();
builder.Services.AddSingleton<EntityCatalog>();
builder.Services.AddSingleton(sp =>
{
    var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ExplorerOptions>>().Value;
    return new PeekBudget(o.PeekBudgetPerSecond, o.PeekBurst) { Reserve = o.ClickReserve };
});
builder.Services.AddSingleton<MessagePeeker>();
builder.Services.AddSingleton<MessageSearch>();
builder.Services.AddScoped<CircuitLifetime>();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler>(sp => sp.GetRequiredService<CircuitLifetime>());
builder.Services.AddSingleton<MessageActions>();
builder.Services.AddSingleton<BusMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BusMonitor>());

// BusLens has no authentication, so it answers only to local host names: localhost, *.localhost, 127.0.0.1, [::1]
// (also when appsettings.json is missing). That stops a web page using DNS rebinding from driving it from the browser.
// Set AllowedHosts (e.g. AllowedHosts="localhost;my-devbox") to reach it under another name.
builder.Services.AddHostFiltering(o =>
{
    var hosts = builder.Configuration["AllowedHosts"]?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    o.AllowedHosts = hosts is { Length: > 0 } ? hosts : ["localhost", "*.localhost", "127.0.0.1", "[::1]"];
});

builder.AddServiceDefaults();
builder.Services.AddFluentUIComponents();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

app.UseHostFiltering();

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAntiforgery();

app.MapStaticAssets();
// Always on (not just in Development): Aspire's health check and the container image both rely on it.
// It reports the web app only, so BusLens stays "healthy" (and shows its own banner) while the emulator restarts.
app.MapHealthChecks("/health");
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
return 0;

namespace BusLens
{
    /// <summary>Checks the two emulator connection strings before anything starts, with a message that says how to fix them.</summary>
    public static class StartupCheck
    {
        public const string DocsUrl = "https://github.com/irobin-dev/buslens/blob/main/docs/install.md";

        private const string Example =
            "Endpoint=sb://HOST:PORT;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

        /// <summary>Null when both are emulator connection strings; otherwise what is wrong and how to fix it.</summary>
        public static string? Problem(string? messaging, string? management)
        {
            var problems = new List<string>();
            Check(messaging, "messaging", "the emulator's AMQP endpoint, container port 5672", problems);
            Check(management, "management", "the emulator's management endpoint, container port 5300", problems);
            if (problems.Count == 0) return null;

            return $"""
                BusLens can't start:
                {string.Join(Environment.NewLine, problems.Select(p => "  - " + p))}

                BusLens needs two connection strings for the Azure Service Bus emulator, as environment variables
                (or "ConnectionStrings": {"{"} "messaging": ..., "management": ... {"}"} in appsettings.json):
                  ConnectionStrings__messaging   the emulator's AMQP endpoint      (container port 5672)
                  ConnectionStrings__management  the emulator's management endpoint (container port 5300)
                Both look like this:
                  {Example}

                Example, with the emulator's ports 5672 and 5300 published on this machine:
                  docker run --rm -p 127.0.0.1:5180:8080 \
                    -e ConnectionStrings__messaging="Endpoint=sb://host.docker.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
                    -e ConnectionStrings__management="Endpoint=sb://host.docker.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
                    ghcr.io/irobin-dev/buslens
                (Podman: use host.containers.internal. Same Docker/Podman network as the emulator: use its container name and ports 5672/5300.)
                In an Aspire AppHost, builder.AddBusLens("buslens", serviceBus) sets both for you.
                More: {DocsUrl}
                """;
        }

        private static void Check(string? value, string name, string what, List<string> problems)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                problems.Add($"ConnectionStrings__{name} is not set ({what}).");
                return;
            }
            try
            {
                EmulatorGuard.EnsureEmulator(value, name);
            }
            catch (InvalidOperationException)
            {
                problems.Add($"ConnectionStrings__{name} is not an emulator connection string: it must contain UseDevelopmentEmulator=true. " +
                             "BusLens has no authentication and can purge messages, so it never connects to a real Service Bus namespace.");
            }
        }
    }

    /// <summary>Exits 0 when this machine's BusLens answers /health, 1 otherwise. Used as the container health check.</summary>
    public static class HealthProbe
    {
        public static async Task<int> RunAsync()
        {
            var ports = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS");
            var port = ports?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "8080";
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                using var response = await http.GetAsync($"http://127.0.0.1:{port}/health");
                return response.IsSuccessStatusCode ? 0 : 1;
            }
            catch (Exception)
            {
                return 1;
            }
        }
    }
}
