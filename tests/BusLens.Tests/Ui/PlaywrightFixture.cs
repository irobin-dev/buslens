using BusLens.Tests.Ui;
using Microsoft.Playwright;

[assembly: AssemblyFixture(typeof(PlaywrightFixture))]

namespace BusLens.Tests.Ui;

/// <summary>One headless Chromium for the whole run. Installs the browser on first use.</summary>
public sealed class PlaywrightFixture : IAsyncLifetime
{
    private IPlaywright? _playwright;

    public IBrowser Browser { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        // The suite creates and deletes entities in parallel, far harder than real use; give the UI room under that load.
        Assertions.SetDefaultExpectTimeout(10_000);
        var exit = Microsoft.Playwright.Program.Main(["install", "chromium"]);
        if (exit != 0) throw new InvalidOperationException($"Playwright browser install failed with exit code {exit}");
        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async Task<IPage> NewPageAsync(Uri url)
    {
        var context = await Browser.NewContextAsync(new() { ViewportSize = new() { Width = 1440, Height = 900 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        var console = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Console += (_, m) => console.Enqueue($"{m.Type}: {m.Text}");
        page.PageError += (_, e) => console.Enqueue($"pageerror: {e}");
        Consoles.AddOrUpdate(page, console);
        await page.GotoAsync(url.ToString());
        // Interactive once Blazor's circuit is up.
        await page.WaitForSelectorAsync("[data-ready=true]");
        return page;
    }

    /// <summary>Browser console output per page, for diagnosing failures.</summary>
    public System.Runtime.CompilerServices.ConditionalWeakTable<IPage, System.Collections.Concurrent.ConcurrentQueue<string>> Consoles { get; } = new();

    public async ValueTask DisposeAsync()
    {
        if (Browser is not null) await Browser.DisposeAsync();
        _playwright?.Dispose();
    }
}
