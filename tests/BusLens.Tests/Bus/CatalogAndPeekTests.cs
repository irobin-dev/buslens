namespace BusLens.Tests.Bus;

public sealed class CatalogAndPeekTests(ExplorerAppFixture app) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private BusConnection _bus = null!;
    private EntityCatalog _catalog = null!;
    private MessagePeeker _peeker = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _bus = app.Bus;
        _catalog = new EntityCatalog(_bus);
        _peeker = new MessagePeeker(_bus);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _entities.DisposeAsync();
    }

    private static EntityRef Q(string name) => new(EntityKind.Queue, name, null);

    [Fact]
    public async Task Catalog_ListsQueuesTopicsAndSubscriptions()
    {
        var list = await _catalog.ListAsync(Ct);

        Assert.Contains(list, e => e.Ref == Q(TestEntities.Orders));
        var topicIndex = list.ToList().FindIndex(e => e.Ref == new EntityRef(EntityKind.Topic, TestEntities.OrderAccepted, null));
        Assert.True(topicIndex >= 0);
        // A topic is followed by its subscriptions, by name.
        Assert.Equal(new EntityRef(EntityKind.Subscription, TestEntities.AuditSub, TestEntities.OrderAccepted), list[topicIndex + 1].Ref);
        Assert.Equal(new EntityRef(EntityKind.Subscription, TestEntities.NotificationSub, TestEntities.OrderAccepted), list[topicIndex + 2].Ref);
        // Queues come before topics.
        Assert.True(list.ToList().FindLastIndex(e => e.Ref.Kind == EntityKind.Queue) < topicIndex);
    }

    [Fact]
    public async Task Catalog_FlagsMassTransitErrorQueues()
    {
        var name = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q") + "_error");

        var info = Assert.Single(await _catalog.ListAsync(Ct), e => e.Ref.Name == name);

        Assert.True(info.IsMassTransitErrorQueue);
        Assert.False(Assert.Single(await _catalog.ListAsync(Ct), e => e.Ref.Name == TestEntities.Orders).IsMassTransitErrorQueue);
    }

    [Fact]
    public async Task Catalog_FlagsSessionQueues()
    {
        var name = await _entities.CreateQueueAsync(requiresSession: true);

        Assert.True(Assert.Single(await _catalog.ListAsync(Ct), e => e.Ref.Name == name).RequiresSession);
    }

    [Fact]
    public async Task Peek_ReturnsNewestFirst_AndDoesNotChangeDeliveryCount()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1", "2", "3");

        var first = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, null, 10, Ct);
        var second = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, null, 10, Ct);

        Assert.Equal(["3", "2", "1"], first.Select(m => m.MessageId));
        Assert.All(first, m => Assert.Equal(0, m.DeliveryCount));
        Assert.Equal(first.Select(m => (m.SequenceNumber, m.MessageId, m.DeliveryCount)),
                     second.Select(m => (m.SequenceNumber, m.MessageId, m.DeliveryCount)));
    }

    [Fact]
    public async Task Peek_PagesBySequenceNumber()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1", "2", "3", "4", "5");

        var p1 = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, null, 2, Ct);
        var p2 = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, p1[^1].SequenceNumber, 2, Ct);
        var p3 = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, p2[^1].SequenceNumber, 2, Ct);

        Assert.Equal(["5", "4"], p1.Select(m => m.MessageId));
        Assert.Equal(["3", "2"], p2.Select(m => m.MessageId));
        Assert.Equal(["1"], p3.Select(m => m.MessageId));
    }

    [Fact]
    public async Task Peek_PagesCorrectly_WhenTheOldestMessagesAreGone()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, [.. Enumerable.Range(1, 12).Select(i => i.ToString())]);
        for (var i = 0; i < 5; i++) await _entities.DeadLetterNextAsync(q);

        var p1 = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, null, 4, Ct);
        var p2 = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, p1[^1].SequenceNumber, 4, Ct);
        var all = await _peeker.PeekPageAsync(Q(q), SubQueueKind.Active, null, 100, Ct);

        Assert.Equal(["12", "11", "10", "9"], p1.Select(m => m.MessageId));
        Assert.Equal(["8", "7", "6"], p2.Select(m => m.MessageId));
        Assert.Equal(7, all.Count);
    }

    [Fact]
    public async Task Count_ActiveAndDeadLetter()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1", "2", "3");
        await _entities.DeadLetterNextAsync(q);

        Assert.Equal(new MessageCount(2, false), await _peeker.CountAsync(Q(q), SubQueueKind.Active, 5000, Ct));
        Assert.Equal(new MessageCount(1, false), await _peeker.CountAsync(Q(q), SubQueueKind.DeadLetter, 5000, Ct));
    }

    [Fact]
    public async Task Count_IsCapped()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1", "2", "3", "4", "5");

        var count = await _peeker.CountAsync(Q(q), SubQueueKind.Active, 3, Ct);

        Assert.Equal(3, count.Value);
        Assert.True(count.Capped);
        Assert.Equal("3+", count.Display);
    }

    [Fact]
    public async Task Peek_Subscription_AndItsDeadLetter()
    {
        var (topic, subs) = await _entities.CreateTopicAsync(1);
        await _entities.SendAsync(topic, "a", "b");
        await _entities.DeadLetterNextAsync(topic, subs[0]);
        var sub = new EntityRef(EntityKind.Subscription, subs[0], topic);

        var active = await _peeker.PeekPageAsync(sub, SubQueueKind.Active, null, 10, Ct);
        var dead = await _peeker.PeekPageAsync(sub, SubQueueKind.DeadLetter, null, 10, Ct);

        Assert.Equal(["b"], active.Select(m => m.MessageId));
        var d = Assert.Single(dead);
        Assert.Equal("a", d.MessageId);
        Assert.Equal("ManualTest", d.DeadLetterReason);
    }

    [Fact]
    public async Task Peek_Topic_IsEmpty() =>
        Assert.Empty(await _peeker.PeekPageAsync(new EntityRef(EntityKind.Topic, TestEntities.OrderAccepted, null), SubQueueKind.Active, null, 10, Ct));

    [Fact]
    public async Task Catalog_ExposesAutoForwarding_AndPeekOfForwarderIsEmpty()
    {
        var target = await _entities.CreateQueueAsync();
        var forwarder = await _entities.CreateQueueAsync(TestEntities.NewName("mx-q"), forwardTo: target);

        var info = Assert.Single(await _catalog.ListAsync(Ct), e => e.Ref.Name == forwarder);

        Assert.Equal(target, info.ForwardTo, ignoreCase: true);
        Assert.Empty(await _peeker.PeekPageAsync(Q(forwarder), SubQueueKind.Active, null, 10, Ct));
        Assert.Equal(new MessageCount(0, false), await _peeker.CountAsync(Q(forwarder), SubQueueKind.Active, 10, Ct));
    }

    [Fact]
    public async Task Peek_Recovers_WhenCachedReceiverWasDisposed()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1");
        Assert.Equal(1, (await _peeker.CountAsync(Q(q), SubQueueKind.Active, 10, Ct)).Value); // caches the receiver

        await _bus.GetPeekReceiver(Q(q), SubQueueKind.Active).DisposeAsync(); // e.g. disposed by a concurrent caller

        Assert.Equal(1, (await _peeker.CountAsync(Q(q), SubQueueKind.Active, 10, Ct)).Value);
    }
}
