namespace BusLens.Tests.Bus;

public sealed class SearchTests(ExplorerAppFixture app) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private BusConnection _bus = null!;
    private MessageSearch _search = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _bus = app.Bus;
        _search = new MessageSearch(new EntityCatalog(_bus), new MessagePeeker(_bus));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _entities.DisposeAsync();
    }

    private async Task<List<SearchHit>> Search(string text)
    {
        var hits = new List<SearchHit>();
        await foreach (var h in _search.SearchAsync(text, 5000, Ct)) hits.Add(h);
        return hits;
    }

    private static string Token() => "tok" + Guid.NewGuid().ToString("N")[..10];

    private async Task SendAsync(string entity, string body, Action<ServiceBusMessage>? configure = null)
    {
        await using var sender = _entities.Client.CreateSender(entity);
        var msg = new ServiceBusMessage(body);
        configure?.Invoke(msg);
        await sender.SendMessageAsync(msg, Ct);
    }

    [Fact]
    public async Task Search_FindsBodyText_InQueue()
    {
        var q = await _entities.CreateQueueAsync();
        var token = Token();
        await SendAsync(q, $$"""{"note":"{{token}}"}""");

        var hit = Assert.Single(await Search(token));

        Assert.Equal(new EntityRef(EntityKind.Queue, q, null), hit.Entity);
        Assert.Equal(SubQueueKind.Active, hit.SubQueue);
        Assert.Equal("Body", hit.MatchedIn);
    }

    [Fact]
    public async Task Search_FindsInDeadLetter_AndLabelsSubQueue()
    {
        var (topic, subs) = await _entities.CreateTopicAsync(1);
        var token = Token();
        await SendAsync(topic, token);
        await _entities.DeadLetterNextAsync(topic, subs[0]);

        var hit = Assert.Single(await Search(token));

        Assert.Equal(new EntityRef(EntityKind.Subscription, subs[0], topic), hit.Entity);
        Assert.Equal(SubQueueKind.DeadLetter, hit.SubQueue);
    }

    [Fact]
    public async Task Search_FindsByMessageId()
    {
        var q = await _entities.CreateQueueAsync();
        var token = Token();
        await SendAsync(q, "{}", m => m.MessageId = token);

        var hit = Assert.Single(await Search(token));
        Assert.Equal("MessageId", hit.MatchedIn);
        Assert.Equal(token, hit.Message.MessageId);
    }

    [Fact]
    public async Task Search_FindsByApplicationPropertyValue()
    {
        var q = await _entities.CreateQueueAsync();
        var token = Token();
        await SendAsync(q, "{}", m => m.ApplicationProperties["tenant"] = token);

        var hit = Assert.Single(await Search(token));
        Assert.Equal("Property:tenant", hit.MatchedIn);
    }

    [Fact]
    public async Task Search_IsCaseInsensitive()
    {
        var q = await _entities.CreateQueueAsync();
        var token = Token();
        await SendAsync(q, token.ToUpperInvariant());

        Assert.Single(await Search(token.ToLowerInvariant()));
    }

    [Fact]
    public async Task Search_IgnoresTooShortText()
    {
        var q = await _entities.CreateQueueAsync();
        await SendAsync(q, "x");

        Assert.Empty(await Search("x"));
        Assert.Empty(await Search(""));
        Assert.Empty(await Search("  "));
    }

    [Fact]
    public async Task Search_FindsMassTransitErrorMessage_ByOrderId()
    {
        var orderId = (await _entities.SendMassTransitFaultAsync()).OrderId.ToString();

        SearchHit? hit = null;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (hit is null && DateTime.UtcNow < deadline)
        {
            hit = (await Search(orderId)).FirstOrDefault(h => h.Entity.Name == TestEntities.OrdersError);
            if (hit is null) await Task.Delay(1000, Ct);
        }

        Assert.NotNull(hit);
        Assert.Equal(SubQueueKind.Active, hit.SubQueue);
        Assert.Equal("Body", hit.MatchedIn);
    }

    [Fact]
    public async Task Search_SkipsEntitiesThatNoLongerExist()
    {
        var q = await _entities.CreateQueueAsync();
        var token = Token();
        await SendAsync(q, token);
        EntityInfo[] entities =
        [
            new(new EntityRef(EntityKind.Queue, "mx-gone-" + Guid.NewGuid().ToString("N")[..8], null), false, false),
            new(new EntityRef(EntityKind.Queue, q, null), false, false),
        ];

        var hits = new List<SearchHit>();
        await foreach (var h in _search.SearchAsync(entities, token, 100, Ct)) hits.Add(h);

        Assert.Single(hits);
    }
}
