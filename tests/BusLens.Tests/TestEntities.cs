namespace BusLens.Tests;

/// <summary>
/// Creates throw-away entities on the emulator and deletes them on dispose,
/// so tests stay inside the emulator's 50-entity limit. Also seeds the fixed topology of tests/BusLens.TestHost
/// with the kinds of messages a real app leaves behind (MassTransit faults, poison messages).
/// </summary>
public sealed class TestEntities(ExplorerAppFixture app) : IAsyncDisposable
{
    // Declared by tests/BusLens.TestHost.
    public const string Orders = "orders";
    public const string OrdersError = "orders_error";
    public const string OrdersSkipped = "orders_skipped";
    public const string OrderAccepted = "order-accepted";
    public const string NotificationSub = "notification-sub";
    public const string AuditSub = "audit-sub";

    public const string SubmitOrderType = "urn:message:Acme.Orders:SubmitOrder";
    public const string OrderAcceptedType = "urn:message:Acme.Orders:OrderAccepted";
    public const string FaultMessage = "Deliberate failure";

    private readonly ServiceBusAdministrationClient _admin = new(app.ManagementConnectionString);
    private readonly List<string> _queues = [];
    private readonly List<string> _topics = [];

    public ServiceBusClient Client => app.Client;

    public static string NewName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    public Task<string> CreateQueueAsync(bool requiresSession = false) =>
        CreateQueueAsync(NewName("mx-q"), requiresSession);

    public async Task<string> CreateQueueAsync(string name, bool requiresSession = false, string? forwardTo = null, int? maxDeliveryCount = null)
    {
        var options = new CreateQueueOptions(name) { RequiresSession = requiresSession, ForwardTo = forwardTo };
        if (maxDeliveryCount is { } max) options.MaxDeliveryCount = max;
        await _admin.CreateQueueAsync(options);
        _queues.Add(name);
        return name;
    }

    public Task<(string Topic, string[] Subs)> CreateTopicAsync(int subs) => CreateTopicAsync(NewName("mx-t"), subs);

    public async Task<(string Topic, string[] Subs)> CreateTopicAsync(string topic, int subs)
    {
        await _admin.CreateTopicAsync(topic);
        _topics.Add(topic);
        var names = Enumerable.Range(1, subs).Select(i => $"sub-{i}").ToArray();
        foreach (var s in names)
            await _admin.CreateSubscriptionAsync(topic, s);
        return (topic, names);
    }

    public async Task SendAsync(string entity, params string[] messageIds)
    {
        await using var sender = Client.CreateSender(entity);
        foreach (var id in messageIds)
        {
            var message = new ServiceBusMessage(BinaryData.FromString($$"""{"id":"{{id}}","note":"hello {{id}}"}"""))
            {
                MessageId = id,
                ContentType = "application/json",
                Subject = "TestMessage",
            };
            message.ApplicationProperties["tenant"] = "tenant-" + id;
            await sender.SendMessageAsync(message);
        }
    }

    /// <summary>
    /// Sends <paramref name="count"/> ~1 KB messages (about the size of a MassTransit envelope) at ~50 a second.
    /// Sending flat out trips the emulator's namespace-wide throttling and stalls every other test; tests that use this
    /// belong in the "TimingTests" collection, which runs alone.
    /// </summary>
    public async Task SendManyAsync(string entity, int count)
    {
        await using var sender = Client.CreateSender(entity);
        var body = BinaryData.FromString(new string('x', 900));
        for (var sent = 0; sent < count;)
        {
            var n = Math.Min(25, count - sent);
            try
            {
                await sender.SendMessagesAsync(Enumerable.Range(sent, n).Select(i => new ServiceBusMessage(body) { MessageId = $"bulk-{i}" }));
                sent += n;
                await Task.Delay(500);
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.ServiceBusy)
            {
                await Task.Delay(500);
            }
        }
    }

    /// <summary>Deletes a queue now (and forgets it, so dispose doesn't delete it twice).</summary>
    public async Task DeleteQueueAsync(string name)
    {
        await _admin.DeleteQueueAsync(name);
        _queues.Remove(name);
    }

    /// <summary>Receives the next message from the queue or subscription and dead-letters it.</summary>
    public async Task DeadLetterNextAsync(string queueOrTopic, string? subscription = null, string reason = "ManualTest")
    {
        await using var receiver = subscription is null
            ? Client.CreateReceiver(queueOrTopic)
            : Client.CreateReceiver(queueOrTopic, subscription);
        var msg = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(10))
            ?? throw new InvalidOperationException($"Nothing to dead-letter on {queueOrTopic}/{subscription}");
        await receiver.DeadLetterMessageAsync(msg, reason, "dead-lettered by a test");
    }

    /// <summary>
    /// Writes what MassTransit (any version) leaves on an _error queue when a consumer gives up: the original
    /// JSON envelope, with the MT-Fault-* headers describing the exception.
    /// </summary>
    public async Task<SeededMessage> SendMassTransitFaultAsync(string errorQueue = OrdersError, string inputQueue = Orders)
    {
        var seeded = new SeededMessage(Guid.NewGuid().ToString(), Guid.NewGuid());
        var message = MassTransitMessage(seeded, SubmitOrderType, $$"""{ "orderId": "{{seeded.OrderId}}", "sku": "WIDGET-42", "quantity": 3 }""", inputQueue);
        foreach (var (key, value) in FaultHeaders(inputQueue))
            message.ApplicationProperties[key] = value;
        message.ApplicationProperties["MT-Reason"] = "fault";

        await using var sender = Client.CreateSender(errorQueue);
        await sender.SendMessageAsync(message);
        return seeded;
    }

    /// <summary>
    /// Publishes a poison event (empty order id) to the topic and dead-letters it in one subscription with MassTransit's
    /// fault headers, as MassTransit does for a subscription endpoint that has no _error queue.
    /// </summary>
    public async Task<SeededMessage> DeadLetterPoisonEventAsync(string topic = OrderAccepted, string subscription = NotificationSub)
    {
        var seeded = new SeededMessage(Guid.NewGuid().ToString(), Guid.Empty);
        var inputAddress = $"{topic}/Subscriptions/{subscription}";
        await using (var sender = Client.CreateSender(topic))
            await sender.SendMessageAsync(MassTransitMessage(seeded, OrderAcceptedType, $$"""{ "orderId": "{{Guid.Empty}}" }""", topic));

        // Other messages may be waiting in the subscription: put them back and keep looking. Topic → subscription
        // delivery is asynchronous on the emulator, so allow some time for it to arrive.
        await using var receiver = Client.CreateReceiver(topic, subscription);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            foreach (var m in await receiver.ReceiveMessagesAsync(50, TimeSpan.FromSeconds(2)))
            {
                if (m.MessageId != seeded.MessageId)
                {
                    await receiver.AbandonMessageAsync(m);
                    continue;
                }
                await receiver.DeadLetterMessageAsync(m, FaultHeaders(inputAddress), "Fault", $"{FaultMessage}: empty order id");
                return seeded;
            }
        }
        throw new InvalidOperationException($"Message {seeded.MessageId} never reached {topic}/{subscription}");
    }

    private static ServiceBusMessage MassTransitMessage(SeededMessage seeded, string messageType, string messageJson, string destination)
    {
        var sent = DateTime.UtcNow.ToString("O");
        var envelope = $$"""
            {
              "messageId": "{{seeded.MessageId}}",
              "conversationId": "{{Guid.NewGuid()}}",
              "sourceAddress": "sb://localhost/build-agent_AcmeOrdersApi_bus_test",
              "destinationAddress": "sb://localhost/{{destination}}",
              "messageType": [ "{{messageType}}" ],
              "message": {{messageJson}},
              "sentTime": "{{sent}}",
              "headers": {},
              "host": {
                "machineName": "build-agent",
                "processName": "Acme.Orders.Api",
                "processId": 4242,
                "assembly": "Acme.Orders.Api",
                "assemblyVersion": "1.0.0.0",
                "frameworkVersion": "10.0.0",
                "operatingSystemVersion": "Unix 6.8.0"
              }
            }
            """;
        var message = new ServiceBusMessage(BinaryData.FromString(envelope))
        {
            MessageId = seeded.MessageId,
            ContentType = MassTransitEnvelope.ContentType,
        };
        message.ApplicationProperties["MT-Host-MachineName"] = "build-agent";
        message.ApplicationProperties["MT-Host-ProcessName"] = "Acme.Orders.Api";
        return message;
    }

    private static Dictionary<string, object> FaultHeaders(string inputAddress) => new()
    {
        ["MT-Fault-ExceptionType"] = "System.InvalidOperationException",
        ["MT-Fault-Message"] = FaultMessage,
        ["MT-Fault-StackTrace"] = "   at Acme.Orders.OrderConsumer.Consume(ConsumeContext`1 context) in OrderConsumer.cs:line 21",
        ["MT-Fault-InputAddress"] = $"sb://localhost/{inputAddress}",
        ["MT-Fault-ConsumerType"] = "Acme.Orders.OrderConsumer",
        ["MT-Fault-RetryCount"] = 3,
        ["MT-Fault-Timestamp"] = DateTime.UtcNow.ToString("O"),
    };

    public async ValueTask DisposeAsync()
    {
        foreach (var q in _queues)
            try { await _admin.DeleteQueueAsync(q); } catch (ServiceBusException) { }
        foreach (var t in _topics)
            try { await _admin.DeleteTopicAsync(t); } catch (ServiceBusException) { }
    }
}

/// <summary>A message seeded on the fixed topology: its MessageId, and the order id inside its body.</summary>
public sealed record SeededMessage(string MessageId, Guid OrderId);
