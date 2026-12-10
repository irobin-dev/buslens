using Azure.Messaging.ServiceBus;

namespace BusLens.Bus;

/// <summary>Lists what exists on the emulator: queues, then each topic followed by its subscriptions.</summary>
public sealed class EntityCatalog(BusConnection bus)
{
    public async Task<IReadOnlyList<EntityInfo>> ListAsync(CancellationToken ct)
    {
        // Each admin call is an HTTP round trip; run them all at once instead of one after another.
        var queuesTask = ListQueuesAsync(ct);
        var topics = await ListTopicsAsync(ct);
        var subsTasks = topics.Select(t => ListSubscriptionsAsync(t, ct)).ToArray();
        var queues = await queuesTask;
        var subs = await Task.WhenAll(subsTasks);

        var result = new List<EntityInfo>(queues.Count + topics.Count * 2);
        result.AddRange(queues.OrderBy(q => q.Ref.Name, StringComparer.OrdinalIgnoreCase));
        foreach (var (topic, i) in topics.Select((t, i) => (t, i)).OrderBy(x => x.t, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(new EntityInfo(new EntityRef(EntityKind.Topic, topic, null), false, false));
            result.AddRange(subs[i].OrderBy(s => s.Ref.Name, StringComparer.OrdinalIgnoreCase));
        }
        return result;
    }

    private async Task<List<EntityInfo>> ListQueuesAsync(CancellationToken ct)
    {
        var queues = new List<EntityInfo>();
        await foreach (var q in bus.Admin.GetQueuesAsync(ct))
            queues.Add(new EntityInfo(new EntityRef(EntityKind.Queue, q.Name, null), q.RequiresSession,
                EntityInfo.IsErrorQueueName(q.Name), EntityInfo.NormalizeForwardTo(q.ForwardTo)));
        return queues;
    }

    private async Task<List<string>> ListTopicsAsync(CancellationToken ct)
    {
        var topics = new List<string>();
        await foreach (var t in bus.Admin.GetTopicsAsync(ct))
            topics.Add(t.Name);
        return topics;
    }

    private async Task<List<EntityInfo>> ListSubscriptionsAsync(string topic, CancellationToken ct)
    {
        var subs = new List<EntityInfo>();
        try
        {
            await foreach (var s in bus.Admin.GetSubscriptionsAsync(topic, ct))
                subs.Add(new EntityInfo(new EntityRef(EntityKind.Subscription, s.SubscriptionName, topic), s.RequiresSession,
                    false, EntityInfo.NormalizeForwardTo(s.ForwardTo)));
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
            // Topic deleted between listing topics and listing its subscriptions: the next pass drops it.
        }
        return subs;
    }
}
