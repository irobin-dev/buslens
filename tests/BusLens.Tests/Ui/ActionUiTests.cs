using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BusLens.Tests.Ui;

public sealed class ActionUiTests(ExplorerAppFixture app, PlaywrightFixture browser) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private readonly List<IPage> _pages = [];
    private MessagePeeker _peeker = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _peeker = new MessagePeeker(app.Bus);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var p in _pages) await p.Context.CloseAsync();
        await _entities.DisposeAsync();
    }

    private async Task<IPage> Open(string query)
    {
        var page = await browser.NewPageAsync(new Uri(app.ExplorerUrl!, "/" + query));
        _pages.Add(page);
        return page;
    }

    private Task<IReadOnlyList<PeekedMessage>> Peek(string q, SubQueueKind sub) =>
        _peeker.PeekPageAsync(new EntityRef(EntityKind.Queue, q, null), sub, null, 100, Ct);

    private static ILocator Row(IPage page, string messageId) =>
        page.GetByTestId("message-list").Locator($"[data-message-id='{messageId}']");

    [Fact]
    public async Task Resend_FromDeadLetter_InUi_MovesMessage()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "r1");
        await _entities.DeadLetterNextAsync(q);
        var page = await Open($"?entity={q}&sub=dlq");

        await Row(page, "r1").Locator("input[type=checkbox]").CheckAsync();
        await page.GetByTestId("action-resend").ClickAsync();

        var dialog = page.GetByTestId("confirm-dialog");
        await Expect(dialog).ToContainTextAsync($"Move 1 message from {q} (dead-letter) to {q}?");
        await dialog.GetByTestId("confirm-ok").ClickAsync();

        await Expect(page.GetByTestId("toast")).ToContainTextAsync($"Resent 1 of 1 to {q}");
        Assert.Empty(await Peek(q, SubQueueKind.DeadLetter));
        Assert.Equal("r1", Assert.Single(await Peek(q, SubQueueKind.Active)).MessageId);
        await Expect(page.GetByTestId("message-list")).ToContainTextAsync("No dead-lettered messages.");
    }

    [Fact]
    public async Task Delete_InUi_AsksForConfirmation_AndRemoves()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "d1", "d2");
        await _entities.DeadLetterNextAsync(q);
        await _entities.DeadLetterNextAsync(q);
        var page = await Open($"?entity={q}&sub=dlq&msg=d1");

        await page.GetByTestId("detail-delete").ClickAsync();
        var dialog = page.GetByTestId("confirm-dialog");
        await Expect(dialog).ToContainTextAsync($"Permanently delete 1 message from {q} (dead-letter)? This can't be undone.");
        await dialog.GetByTestId("confirm-cancel").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        Assert.Equal(2, (await Peek(q, SubQueueKind.DeadLetter)).Count); // cancel did nothing

        await page.GetByTestId("detail-delete").ClickAsync();
        await page.GetByTestId("confirm-ok").ClickAsync();

        await Expect(page.GetByTestId("toast")).ToContainTextAsync("Deleted 1 of 1");
        Assert.Equal("d2", Assert.Single(await Peek(q, SubQueueKind.DeadLetter)).MessageId);
    }

    [Fact]
    public async Task Delete_WhenEntityIsGone_ShowsProblemToast_AndKeepsTheAppAlive()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "g1");
        await _entities.DeadLetterNextAsync(q);
        var page = await Open($"?entity={q}&sub=dlq&msg=g1");
        await page.GetByTestId("detail-delete").ClickAsync();
        await Expect(page.GetByTestId("confirm-dialog")).ToBeVisibleAsync();

        await _entities.DeleteQueueAsync(q);
        await page.GetByTestId("confirm-ok").ClickAsync();

        await Expect(page.GetByTestId("toast")).ToContainTextAsync("Deleted 0 of 1");
        await Expect(page.GetByTestId("toast")).ToContainTextAsync("no longer exists");
        await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task WaitingTab_OfNormalQueue_HasNoResendOrDelete()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "w1");
        var page = await Open($"?entity={q}&msg=w1");

        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("w1");
        await Expect(page.GetByTestId("action-purge")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("action-send")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("detail-clone")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("action-resend")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("action-delete")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("detail-resend")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("detail-delete")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("message-list").Locator("input[type=checkbox]")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Purge_WarnsAboutConsumers_OnWaitingTab()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "p1", "p2", "p3");
        var page = await Open($"?entity={q}");
        await Expect(page.GetByTestId("tab-active")).ToContainTextAsync("3");

        await page.GetByTestId("action-purge").ClickAsync();
        var dialog = page.GetByTestId("confirm-dialog");
        await Expect(dialog).ToContainTextAsync($"Permanently delete all 3 messages in {q}? This can't be undone.");
        await Expect(dialog).ToContainTextAsync("Consumers may be taking messages at the same time.");
        await dialog.GetByTestId("confirm-ok").ClickAsync();

        await Expect(page.GetByTestId("toast")).ToContainTextAsync("Purged 3");
        Assert.Empty(await Peek(q, SubQueueKind.Active));
    }

    [Fact]
    public async Task Send_FromDialog_ArrivesInQueue()
    {
        var q = await _entities.CreateQueueAsync();
        var page = await Open($"?entity={q}");

        await page.GetByTestId("action-send").ClickAsync();
        var dialog = page.GetByTestId("send-dialog");
        await Expect(dialog.GetByTestId("send-target")).ToHaveValueAsync($"queue:{q}");
        await dialog.GetByTestId("send-body").FillAsync("""{"orderId":42}""");
        await dialog.GetByTestId("send-subject").FillAsync("Manual");
        await dialog.GetByTestId("add-property").ClickAsync();
        await dialog.GetByTestId("property-key-0").FillAsync("tenant");
        await dialog.GetByTestId("property-value-0").FillAsync("acme");
        await dialog.GetByTestId("send-ok").ClickAsync();

        await Expect(page.GetByTestId("toast")).ToContainTextAsync($"Sent 1 of 1 to {q}");
        var m = Assert.Single(await Peek(q, SubQueueKind.Active));
        Assert.Equal("""{"orderId":42}""", m.Body.ToString());
        Assert.Equal("Manual", m.Subject);
        Assert.Equal("acme", m.ApplicationProperties["tenant"]);
        await Expect(page.GetByTestId("message-list").Locator("[data-message-id]")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Send_ShowsJsonHint_ButAllowsPlainText()
    {
        var q = await _entities.CreateQueueAsync();
        var page = await Open($"?entity={q}");
        await page.GetByTestId("action-send").ClickAsync();
        var dialog = page.GetByTestId("send-dialog");

        await dialog.GetByTestId("send-body").FillAsync("not json {");
        await Expect(dialog.GetByTestId("json-hint")).ToContainTextAsync("Not valid JSON");
        await dialog.GetByTestId("send-ok").ClickAsync();

        await Expect(page.GetByTestId("toast")).ToContainTextAsync("Sent 1 of 1");
        Assert.Equal("not json {", Assert.Single(await Peek(q, SubQueueKind.Active)).Body.ToString());
    }

    [Fact]
    public async Task Clone_PrefillsBody()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "c1");
        var page = await Open($"?entity={q}&msg=c1");

        await page.GetByTestId("detail-clone").ClickAsync();

        var dialog = page.GetByTestId("send-dialog");
        await Expect(dialog.GetByTestId("send-body")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("hello c1"));
        await Expect(dialog.GetByTestId("send-target")).ToHaveValueAsync($"queue:{q}");
        await Expect(dialog.GetByTestId("send-subject")).ToHaveValueAsync("TestMessage");
        await Expect(dialog.GetByTestId("property-value-0")).ToHaveValueAsync("tenant-c1");
    }
}
