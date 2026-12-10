using Xunit.Sdk;

namespace BusLens.Tests.Bus;

public sealed class ActionTests(ExplorerAppFixture app) : IAsyncLifetime
{
    private readonly TestEntities _entities = new(app);
    private BusConnection _bus = null!;
    private EntityCatalog _catalog = null!;
    private MessagePeeker _peeker = null!;
    private MessageActions _actions = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _bus = app.Bus;
        _catalog = new EntityCatalog(_bus);
        _peeker = new MessagePeeker(_bus);
        _actions = new MessageActions(_bus, _catalog);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _entities.DisposeAsync();
    }

    private static EntityRef Q(string name) => new(EntityKind.Queue, name, null);

    private async Task<IReadOnlyList<PeekedMessage>> Peek(EntityRef e, SubQueueKind sub)
    {
        try { return await _peeker.PeekPageAsync(e, sub, null, 100, Ct); }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound) { return []; }
    }

    private static async Task<T> Eventually<T>(Func<Task<T>> probe, Func<T, bool> done, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var value = await probe();
            if (done(value)) return value;
            if (DateTime.UtcNow > deadline) throw new XunitException($"Condition not met within {seconds}s; last value: {value}");
            await Task.Delay(500, Ct);
        }
    }

    [Fact]
    public async Task Resend_FromQueueDeadLetter_MovesToQueue_KeepsMessageId()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "m1");
        await _entities.DeadLetterNextAsync(q);
        var dead = Assert.Single(await Peek(Q(q), SubQueueKind.DeadLetter));

        var result = await _actions.ResendAsync(Q(q), SubQueueKind.DeadLetter, [dead.SequenceNumber], Ct);

        Assert.Equal(1, result.Succeeded);
        Assert.Empty(result.Failures);
        Assert.Equal($"Resent 1 of 1 to {q}", result.Summary("Resent", $"to {q}"));
        Assert.Empty(await Peek(Q(q), SubQueueKind.DeadLetter));
        var moved = Assert.Single(await Peek(Q(q), SubQueueKind.Active));
        Assert.Equal("m1", moved.MessageId);
        Assert.Null(moved.DeadLetterReason); // the SDK copy constructor drops dead-letter properties
        Assert.Equal(dead.Body.ToString(), moved.Body.ToString());
    }

    [Fact]
    public async Task Resend_FromSubscriptionDeadLetter_GoesToTopic_AllSubscriptionsReceive()
    {
        var (topic, subs) = await _entities.CreateTopicAsync(2);
        await _entities.SendAsync(topic, "e1");
        await _entities.DeadLetterNextAsync(topic, subs[0]);
        var s1 = new EntityRef(EntityKind.Subscription, subs[0], topic);
        var s2 = new EntityRef(EntityKind.Subscription, subs[1], topic);
        var dead = Assert.Single(await Peek(s1, SubQueueKind.DeadLetter));

        var result = await _actions.ResendAsync(s1, SubQueueKind.DeadLetter, [dead.SequenceNumber], Ct);

        Assert.Equal(1, result.Succeeded);
        Assert.Contains(result.Warnings, w => w.Contains(subs[1]) && w.Contains(subs[0]));
        Assert.Empty(await Peek(s1, SubQueueKind.DeadLetter));
        Assert.Single(await Peek(s1, SubQueueKind.Active));
        Assert.Equal(2, (await Peek(s2, SubQueueKind.Active)).Count); // original + fan-out copy
    }

    [Fact]
    public async Task Resend_FromMassTransitError_GoesToOriginalQueue_WithoutFaultHeaders()
    {
        var seeded = await _entities.SendMassTransitFaultAsync();
        var error = Q(TestEntities.OrdersError);
        var faulted = await Eventually(
            async () => (await Peek(error, SubQueueKind.Active)).FirstOrDefault(m => m.MessageId == seeded.MessageId),
            m => m is not null);
        Assert.Contains("MT-Fault-ExceptionType", faulted!.ApplicationProperties.Keys);

        var result = await _actions.ResendAsync(error, SubQueueKind.Active, [faulted.SequenceNumber], Ct);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(TestEntities.Orders, result.Target); // from MT-Fault-InputAddress
        Assert.DoesNotContain(await Peek(error, SubQueueKind.Active), m => m.MessageId == seeded.MessageId);
        // Nothing consumes the input queue in the test host, so the copy waits there to be inspected.
        var copy = await Eventually(
            async () => (await Peek(Q(TestEntities.Orders), SubQueueKind.Active)).FirstOrDefault(m => m.MessageId == seeded.MessageId),
            m => m is not null);
        Assert.Equal(faulted.Body.ToString(), copy!.Body.ToString());
        Assert.Contains(seeded.OrderId.ToString(), copy.Body.ToString());
        Assert.Equal(MassTransitEnvelope.ContentType, copy.ContentType);
        Assert.DoesNotContain(copy.ApplicationProperties.Keys, k => k.StartsWith("MT-Fault-"));
        Assert.Equal("build-agent", copy.ApplicationProperties["MT-Host-MachineName"]);
    }

    [Fact]
    public void Resend_Copy_StripsFaultHeaders()
    {
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"), messageId: "x",
            properties: new Dictionary<string, object>
            {
                ["MT-Fault-Message"] = "boom",
                ["MT-Fault-ExceptionType"] = "E",
                ["MT-Host-MachineName"] = "m",
                ["tenant"] = "t1",
            });

        var copy = MessageActions.BuildResendCopy(received);

        Assert.Equal("x", copy.MessageId);
        Assert.DoesNotContain(copy.ApplicationProperties.Keys, k => k.StartsWith("MT-Fault-"));
        Assert.Equal("t1", copy.ApplicationProperties["tenant"]);
        Assert.Equal("m", copy.ApplicationProperties["MT-Host-MachineName"]);
    }

    [Fact]
    public async Task Resend_FromSubscriptionEndpointFault_GoesToTopic()
    {
        // MassTransit on Azure Service Bus does not create an _error queue for a subscription endpoint:
        // the faulted message is dead-lettered in the subscription itself, with the MT-Fault-* headers.
        var sub = new EntityRef(EntityKind.Subscription, TestEntities.NotificationSub, TestEntities.OrderAccepted);
        var seeded = await _entities.DeadLetterPoisonEventAsync(TestEntities.OrderAccepted, TestEntities.NotificationSub);

        var faulted = await Eventually(
            async () => (await Peek(sub, SubQueueKind.DeadLetter)).FirstOrDefault(m => m.MessageId == seeded.MessageId),
            m => m is not null, seconds: 45);
        Assert.NotNull(faulted);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"reason={faulted.DeadLetterReason}; props={string.Join(", ", faulted.ApplicationProperties.Keys)}");
        Assert.Contains(Guid.Empty.ToString(), faulted.Body.ToString());
        Assert.Contains("MT-Fault-ExceptionType", faulted.ApplicationProperties.Keys);

        var subs = new Dictionary<string, IReadOnlyList<string>>
        {
            [TestEntities.OrderAccepted] = [TestEntities.NotificationSub, TestEntities.AuditSub],
        };
        var target = ResendTargetResolver.Resolve(sub, SubQueueKind.DeadLetter, faulted, subs);
        Assert.NotNull(target);
        Assert.Equal(EntityKind.Topic, target.Kind);
        Assert.Equal(TestEntities.OrderAccepted, target.EntityName);

        var result = await _actions.ResendAsync(sub, SubQueueKind.DeadLetter, [faulted.SequenceNumber], Ct);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(TestEntities.OrderAccepted, result.Target);
        Assert.Contains(result.Warnings, w => w.Contains(TestEntities.NotificationSub) && w.Contains(TestEntities.AuditSub));
        Assert.DoesNotContain(await Peek(sub, SubQueueKind.DeadLetter), m => m.MessageId == seeded.MessageId);
    }

    [Fact]
    public async Task Delete_RemovesOnlyChosen_AndOthersKeepDeliveryCount()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "a", "b", "c");
        for (var i = 0; i < 3; i++) await _entities.DeadLetterNextAsync(q);
        var before = await Peek(Q(q), SubQueueKind.DeadLetter);
        Assert.Equal(["c", "b", "a"], before.Select(m => m.MessageId));
        var middle = before[1];

        var result = await _actions.DeleteAsync(Q(q), SubQueueKind.DeadLetter, [middle.SequenceNumber], Ct);

        Assert.Equal(1, result.Succeeded);
        var after = await Peek(Q(q), SubQueueKind.DeadLetter);
        Assert.Equal(["c", "a"], after.Select(m => m.MessageId));
        Assert.Equal(
            before.Where(m => m.MessageId != "b").Select(m => m.DeliveryCount),
            after.Select(m => m.DeliveryCount));
    }

    [Fact]
    public async Task Delete_OnErrorQueue_Repeatedly_NeverDeadLettersTheOthers()
    {
        // _error queues are normal queues: every peek-lock pass over the others raises their delivery count.
        var q = await _entities.CreateQueueAsync(TestEntities.NewName("mx-e") + "_error", maxDeliveryCount: 2);
        await _entities.SendAsync(q, "keep1", "keep2");

        for (var i = 1; i <= 3; i++)
        {
            await _entities.SendAsync(q, $"t{i}");
            var target = (await Peek(Q(q), SubQueueKind.Active)).Single(m => m.MessageId == $"t{i}");
            var result = await _actions.DeleteAsync(Q(q), SubQueueKind.Active, [target.SequenceNumber], Ct);
            Assert.Equal(1, result.Succeeded);
        }

        Assert.Empty(await Peek(Q(q), SubQueueKind.DeadLetter));
        Assert.Equal(["keep2", "keep1"], (await Peek(Q(q), SubQueueKind.Active)).Select(m => m.MessageId));
    }

    [Fact]
    public async Task Delete_ReportsNotFound_ForMissingSequenceNumber()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "a");
        await _entities.DeadLetterNextAsync(q);
        var dead = Assert.Single(await Peek(Q(q), SubQueueKind.DeadLetter));

        var result = await _actions.DeleteAsync(Q(q), SubQueueKind.DeadLetter, [dead.SequenceNumber, 999_999], Ct);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.NotFound);
        Assert.Equal($"Deleted 1 of 2 from {q} · 1 not found (already gone)", result.Summary("Deleted", $"from {q}"));
    }

    [Fact]
    public async Task Purge_Finishes_WhileAProducerKeepsSending()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "old1", "old2", "old3");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var producer = Task.Run(async () =>
        {
            await using var sender = _entities.Client.CreateSender(q);
            while (!stop.IsCancellationRequested)
            {
                await sender.SendMessageAsync(new ServiceBusMessage("new"), CancellationToken.None);
                await Task.Delay(20, CancellationToken.None);
            }
        }, CancellationToken.None);

        try
        {
            var purge = _actions.PurgeAsync(Q(q), SubQueueKind.Active, Ct);
            var finished = await Task.WhenAny(purge, Task.Delay(TimeSpan.FromSeconds(20), Ct));
            Assert.Same(purge, finished);
            Assert.True((await purge).Succeeded >= 3);
        }
        finally
        {
            await stop.CancelAsync();
            await producer;
        }
        Assert.DoesNotContain(await Peek(Q(q), SubQueueKind.Active), m => m.MessageId.StartsWith("old"));
    }

    [Fact]
    public async Task Purge_EmptiesOnlyThatSubQueue()
    {
        var q = await _entities.CreateQueueAsync();
        await _entities.SendAsync(q, "1", "2", "3", "4");
        await _entities.DeadLetterNextAsync(q);
        await _entities.DeadLetterNextAsync(q);
        await Eventually(() => Peek(Q(q), SubQueueKind.DeadLetter), m => m.Count == 2); // the emulator dead-letters asynchronously

        var result = await _actions.PurgeAsync(Q(q), SubQueueKind.DeadLetter, Ct);

        Assert.Equal(2, result.Succeeded);
        Assert.Empty(await Peek(Q(q), SubQueueKind.DeadLetter));
        Assert.Equal(2, (await Peek(Q(q), SubQueueKind.Active)).Count);
    }

    [Fact]
    public async Task Send_ToQueue_WithPropertiesAndContentType()
    {
        var q = await _entities.CreateQueueAsync();

        var result = await _actions.SendAsync(new SendRequest(EntityKind.Queue, q, """{"hello":"world"}""", "application/json",
            "Greeting", "id-1", "corr-1", new Dictionary<string, string> { ["tenant"] = "t1" }), Ct);

        Assert.Equal(1, result.Succeeded);
        var m = Assert.Single(await Peek(Q(q), SubQueueKind.Active));
        Assert.Equal("id-1", m.MessageId);
        Assert.Equal("corr-1", m.CorrelationId);
        Assert.Equal("Greeting", m.Subject);
        Assert.Equal("application/json", m.ContentType);
        Assert.Equal("t1", m.ApplicationProperties["tenant"]);
        Assert.Equal("""{"hello":"world"}""", m.Body.ToString());
    }

    [Fact]
    public async Task Send_ToTopic_ReachesSubscriptions()
    {
        var (topic, subs) = await _entities.CreateTopicAsync(2);

        await _actions.SendAsync(new SendRequest(EntityKind.Topic, topic, "hi", "text/plain", null, null, null,
            new Dictionary<string, string>()), Ct);

        // Topic → subscription delivery is asynchronous on the emulator.
        foreach (var s in subs)
            await Eventually(() => Peek(new EntityRef(EntityKind.Subscription, s, topic), SubQueueKind.Active), m => m.Count == 1);
    }

    [Fact]
    public void CanActOnSingleMessages_Rules()
    {
        var queue = new EntityInfo(Q("orders"), false, false);
        var error = new EntityInfo(Q("orders_error"), false, true);
        var sub = new EntityInfo(new EntityRef(EntityKind.Subscription, "s", "t"), false, false);

        Assert.True(MessageActions.CanActOnSingleMessages(queue, SubQueueKind.DeadLetter));
        Assert.True(MessageActions.CanActOnSingleMessages(sub, SubQueueKind.DeadLetter));
        Assert.True(MessageActions.CanActOnSingleMessages(error, SubQueueKind.Active));
        Assert.False(MessageActions.CanActOnSingleMessages(queue, SubQueueKind.Active));
        Assert.False(MessageActions.CanActOnSingleMessages(sub, SubQueueKind.Active));
    }
}
