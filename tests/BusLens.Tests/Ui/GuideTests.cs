using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BusLens.Tests.Ui;

public sealed class GuideTests(ExplorerAppFixture app, PlaywrightFixture browser) : IAsyncLifetime
{
    private const int Steps = 8;
    private readonly List<IPage> _pages = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var p in _pages) await p.Context.CloseAsync();
    }

    private async Task<IPage> Open(string path)
    {
        var page = await browser.NewPageAsync(new Uri(app.ExplorerUrl!, path));
        _pages.Add(page);
        return page;
    }

    [Fact]
    public async Task Guide_OpensFromTheAppBar_AndWalksEveryStep_BackToTheExplorer()
    {
        var page = await Open("/");
        await page.GetByTestId("guide-link").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/guide"));
        await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step 1 of {Steps}");
        await Expect(page.GetByTestId("guide-back")).ToBeDisabledAsync();

        var titles = new HashSet<string>();
        for (var step = 1; step <= Steps; step++)
        {
            await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step {step} of {Steps}");
            await Expect(page.GetByTestId("guide-scene")).ToBeVisibleAsync();
            titles.Add(await page.GetByTestId("guide-title").InnerTextAsync());
            if (step < Steps) await page.GetByTestId("guide-next").ClickAsync();
        }
        Assert.Equal(Steps, titles.Count); // every step says something different

        await page.GetByTestId("guide-finish").ClickAsync();
        await Expect(page.GetByTestId("emulator-host")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Guide_ArrowKeysMove_DotsJump_AndTheUrlKeepsTheStep()
    {
        var page = await Open("/guide");

        await page.Keyboard.PressAsync("ArrowRight");
        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step 3 of {Steps}");
        await Expect(page).ToHaveURLAsync(new Regex("step=3"));

        await page.Keyboard.PressAsync("ArrowLeft");
        await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step 2 of {Steps}");

        await page.GetByTestId("guide-dot-6").ClickAsync();
        await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step 6 of {Steps}");

        await page.Keyboard.PressAsync("Escape");
        await Expect(page.GetByTestId("emulator-host")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Guide_DeepLinkToAStep_OpensThatStep()
    {
        var page = await Open("/guide?step=4");
        await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step 4 of {Steps}");
        await Expect(page.GetByTestId("guide-title")).ToContainTextAsync("fails");
    }

    [Fact]
    public async Task Guide_ReducedMotion_StopsTheAnimations()
    {
        var page = await Open("/guide?step=2");
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });

        var animated = await page.GetByTestId("guide-scene").EvaluateAsync<int>(
            "s => [s, ...s.querySelectorAll('*')].filter(e => getComputedStyle(e).animationName !== 'none').length");
        Assert.Equal(0, animated);
    }

    [Fact]
    public async Task EmptyDetailPane_OffersTheTour()
    {
        var page = await Open("/");
        await page.GetByTestId("tour-hint").ClickAsync();
        await Expect(page.GetByTestId("guide-progress")).ToHaveTextAsync($"Step 1 of {Steps}");
    }
}
