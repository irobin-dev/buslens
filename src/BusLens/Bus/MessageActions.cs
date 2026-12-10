using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace BusLens.Bus;

/// <param name="Target">Where messages went (resend/send), when that is one place or a short list.</param>
public sealed record ActionResult(int Succeeded, int NotFound, IReadOnlyList<string> Failures, IReadOnlyList<string> Warnings, string? Target = null)
{
    public int Total => Succeeded + NotFound + Failures.Count;

    /// <summary>"Resent 3 of 3 to submit-order · 1 not found (already gone)". <paramref name="target"/> includes its preposition.</summary>
    public string Summary(string verb, string target)
    {
        var text = $"{verb} {Succeeded} of {Total}{(string.IsNullOrEmpty(target) ? "" : " " + target)}";
        if (NotFound > 0) text += $" · {NotFound} not found (already gone)";
        if (Failures.Count > 0) text += $" · {Failures.Count} failed";
        return text;
    }
}

public sealed record SendRequest(
    EntityKind Kind,
    string EntityName,
    string Body,
    string ContentType,
    string? Subject,
    string? MessageId,
    string? CorrelationId,
    IReadOnlyDictionary<string, string> ApplicationProperties);

/// <summary>
/// The only code that changes messages. Single-message actions find their targets by sequence number with a
/// peek-lock receiver; messages that are not targets are held until the scan ends and then abandoned.
/// </summary>
public sealed class MessageActions(BusConnection bus, EntityCatalog catalog)
{
    private const int Batch = 250;
    private static readonly TimeSpan ReceiveWait = TimeSpan.FromSeconds(2);
    /// <summary>Extra receives allowed to come back empty while a peek still sees a target (a slow or cold link).</summary>
    private const int MaxEmptyReceives = 3;
    private readonly ConcurrentDictionary<string, int> _maxDeliveryCount = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resend and delete per message are offered only where a message is "parked": dead-letter queues and MassTransit _error/_skipped queues.</summary>
    public static bool CanActOnSingleMessages(EntityInfo entity, SubQueueKind sub) =>
        sub == SubQueueKind.DeadLetter || entity.IsMassTransitErrorQueue;

    /// <summary>
    /// A copy that keeps MessageId, body and properties, minus MassTransit's fault details (MT-Fault-* exception headers
    /// and MT-Reason; MT-Fault-Address is kept, it is routing). The SDK drops dead-letter properties.
    /// </summary>
    public static ServiceBusMessage BuildResendCopy(ServiceBusReceivedMessage received)
    {
        var copy = new ServiceBusMessage(received);
        foreach (var key in copy.ApplicationProperties.Keys.Where(MassTransitEnvelope.IsFaultDetailHeader).ToList())
            copy.ApplicationProperties.Remove(key);
        return copy;
    }

    /// <summary>Moves messages: sends the copy to the resend target first, then completes the original.</summary>
    public async Task<ActionResult> ResendAsync(EntityRef source, SubQueueKind sub, IReadOnlyCollection<long> sequenceNumbers, CancellationToken ct)
    {
        var subsByTopic = await SubscriptionsByTopicAsync(ct);
        var warnings = new List<string>();
        var targets = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var senders = new Dictionary<string, ServiceBusSender>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var result = await ForEachTargetAsync(source, sub, sequenceNumbers, async (receiver, message) =>
            {
                var target = ResendTargetResolver.Resolve(source, sub, MessagePeeker.Map(message), subsByTopic);
                if (target is null)
                    return Outcome.Fail($"#{message.SequenceNumber}: not resendable from {Describe(source, sub)}");

                if (!senders.TryGetValue(target.EntityName, out var sender))
                    senders[target.EntityName] = sender = bus.Client.CreateSender(target.EntityName);

                try
                {
                    await sender.SendMessageAsync(BuildResendCopy(message), ct);
                }
                catch (Exception ex) when (ex is ServiceBusException or InvalidOperationException)
                {
                    return Outcome.Fail($"#{message.SequenceNumber}: could not send to {target.EntityName}: {ex.Message}");
                }

                targets.Add(target.EntityName);
                if (target.Kind == EntityKind.Topic)
                    warnings.Add(FanOutWarning(target));

                try
                {
                    await receiver.CompleteMessageAsync(message, ct);
                }
                catch (ServiceBusException ex)
                {
                    warnings.Add($"#{message.SequenceNumber} was sent to {target.EntityName} but could not be removed from " +
                                 $"{Describe(source, sub)} ({ex.Reason}). It now exists in both places.");
                }
                return Outcome.Ok;
            }, ct);

            return result with { Warnings = [.. warnings.Distinct()], Target = targets.Count == 0 ? null : string.Join(", ", targets) };
        }
        finally
        {
            foreach (var s in senders.Values) await s.DisposeAsync();
        }
    }

    public Task<ActionResult> DeleteAsync(EntityRef source, SubQueueKind sub, IReadOnlyCollection<long> sequenceNumbers, CancellationToken ct) =>
        ForEachTargetAsync(source, sub, sequenceNumbers, async (receiver, message) =>
        {
            await receiver.CompleteMessageAsync(message, ct);
            return Outcome.Ok;
        }, ct);

    /// <summary>
    /// Receive-and-delete what was in one sub-queue when the purge started. It stops at the first message enqueued
    /// after that (so a producer that keeps sending can't make it run forever) or when a 1 s receive comes back empty.
    /// </summary>
    public async Task<ActionResult> PurgeAsync(EntityRef source, SubQueueKind sub, CancellationToken ct)
    {
        var options = new ServiceBusReceiverOptions
        {
            ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete,
            SubQueue = sub == SubQueueKind.DeadLetter ? SubQueue.DeadLetter : SubQueue.None,
        };
        await using var receiver = source.Kind == EntityKind.Subscription
            ? bus.Client.CreateReceiver(source.TopicName!, source.Name, options)
            : bus.Client.CreateReceiver(source.Name, options);

        var started = DateTimeOffset.UtcNow;
        // A peek answers "anything there?" at once; a cold receive link can come back empty for a while.
        if (await receiver.PeekMessageAsync(cancellationToken: ct) is null)
            return new ActionResult(0, 0, [], [], Describe(source, sub));

        var purged = 0;
        var wait = TimeSpan.FromSeconds(5);
        while (true)
        {
            var batch = await receiver.ReceiveMessagesAsync(Batch, wait, ct);
            wait = TimeSpan.FromSeconds(1);
            if (batch.Count == 0) break;
            purged += batch.Count;
            if (batch.Any(m => m.EnqueuedTime > started)) break; // caught up with messages that arrived after the click
        }
        return new ActionResult(purged, 0, [], [], Describe(source, sub));
    }

    public async Task<ActionResult> SendAsync(SendRequest request, CancellationToken ct)
    {
        if (request.Kind == EntityKind.Subscription)
            return new ActionResult(0, 0, ["Messages are sent to a queue or a topic, not to a subscription."], []);

        var message = new ServiceBusMessage(BinaryData.FromString(request.Body))
        {
            ContentType = string.IsNullOrWhiteSpace(request.ContentType) ? null : request.ContentType,
            Subject = Blank(request.Subject),
            CorrelationId = Blank(request.CorrelationId),
        };
        if (Blank(request.MessageId) is { } id) message.MessageId = id;
        foreach (var (key, value) in request.ApplicationProperties)
            message.ApplicationProperties[key] = value;

        await using var sender = bus.Client.CreateSender(request.EntityName);
        try
        {
            await sender.SendMessageAsync(message, ct);
        }
        catch (Exception ex) when (IsBusFailure(ex))
        {
            return new ActionResult(0, 0, [$"Could not send to {request.EntityName}. {Explain(ex)}"], [], request.EntityName);
        }

        return new ActionResult(1, 0, [], [], request.EntityName);
    }

    public static bool IsBusFailure(Exception ex) =>
        ex is ServiceBusException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or ArgumentException;

    /// <summary>A plain-language reason for a failure, for toasts. The exception itself goes to the log.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityNotFound } => "The entity no longer exists.",
        ServiceBusException { Reason: ServiceBusFailureReason.MessageLockLost } => "The message lock expired; try again.",
        ServiceBusException { Reason: ServiceBusFailureReason.ServiceCommunicationProblem or ServiceBusFailureReason.ServiceTimeout } or TimeoutException
            => "The emulator didn't respond. Check the counts before trying again.",
        ArgumentException => "The emulator rejected the request: " + ex.Message.Split('.')[0] + ".",
        _ => "The emulator couldn't complete the request. Check the counts before trying again.",
    };

    private readonly record struct Outcome(string? Failure)
    {
        public static Outcome Ok => new(null);
        public static Outcome Fail(string why) => new(why);
    }

    private async Task<ActionResult> ForEachTargetAsync(
        EntityRef source, SubQueueKind sub, IReadOnlyCollection<long> sequenceNumbers,
        Func<ServiceBusReceiver, ServiceBusReceivedMessage, Task<Outcome>> act, CancellationToken ct)
    {
        var wanted = sequenceNumbers.ToHashSet();
        var succeeded = 0;
        var failures = new List<string>();
        var held = new List<ServiceBusReceivedMessage>();

        var limit = await DeliveryLimitAsync(source, sub, ct);
        await using var receiver = bus.CreateReceiver(source, sub);
        var emptyReceives = 0;
        try
        {
            while (wanted.Count > 0)
            {
                var batch = await receiver.ReceiveMessagesAsync(Batch, ReceiveWait, ct);
                if (batch.Count == 0)
                {
                    // An empty receive does not prove the rest are gone: a cold link or a busy emulator can return
                    // nothing while they are there. A peek tells; really missing messages still end the scan at once.
                    if (++emptyReceives > MaxEmptyReceives || !await AnyStillThereAsync(receiver, wanted, ct)) break;
                    continue;
                }

                foreach (var message in batch)
                {
                    if (!wanted.Remove(message.SequenceNumber))
                    {
                        held.Add(message);
                        continue;
                    }

                    var outcome = await act(receiver, message);
                    if (outcome.Failure is null) succeeded++;
                    else
                    {
                        failures.Add(outcome.Failure);
                        held.Add(message);
                    }
                }
            }
        }
        catch (Exception ex) when (IsBusFailure(ex))
        {
            // Stop and report what got done; the rest is untouched.
            failures.AddRange(wanted.Select(_ => Explain(ex)));
            wanted.Clear();
        }
        finally
        {
            await ReleaseAsync(receiver, source, held, limit);
        }

        return new ActionResult(succeeded, wanted.Count, failures, []);
    }

    /// <summary>True when a peek from the lowest wanted sequence number still finds one of them.</summary>
    private static async Task<bool> AnyStillThereAsync(ServiceBusReceiver receiver, HashSet<long> wanted, CancellationToken ct)
    {
        var peeked = await receiver.PeekMessagesAsync(Batch, fromSequenceNumber: wanted.Min(), cancellationToken: ct);
        return peeked.Any(m => wanted.Contains(m.SequenceNumber));
    }

    /// <summary>
    /// Gives back the messages that weren't targets. Scanning an active queue receives every older message, and
    /// each receive raises its delivery count, so on a MassTransit _error queue (MaxDeliveryCount 5) a few actions
    /// would dead-letter the messages left alone. A message that has reached the limit is replaced by an identical
    /// copy (same MessageId, body and properties, delivery count 0) instead of being abandoned into the DLQ.
    /// </summary>
    private async Task ReleaseAsync(ServiceBusReceiver receiver, EntityRef source, List<ServiceBusReceivedMessage> held, int limit)
    {
        var atLimit = source.Kind == EntityKind.Queue ? held.Where(m => m.DeliveryCount >= limit).ToList() : [];
        if (atLimit.Count > 0)
        {
            await using var sender = bus.Client.CreateSender(source.Name);
            foreach (var m in atLimit)
            {
                try
                {
                    await sender.SendMessageAsync(new ServiceBusMessage(m), CancellationToken.None);
                    await receiver.CompleteMessageAsync(m, CancellationToken.None);
                    held.Remove(m);
                }
                catch (ServiceBusException) { /* fall back to abandon below */ }
            }
        }

        await Parallel.ForEachAsync(held, new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (m, _) =>
        {
            try { await receiver.AbandonMessageAsync(m, cancellationToken: CancellationToken.None); }
            catch (ServiceBusException) { /* lock lost: the message becomes visible again on its own */ }
        });
    }

    /// <summary>The queue's MaxDeliveryCount (cached); dead-letter queues and subscriptions have no limit we act on.</summary>
    private async Task<int> DeliveryLimitAsync(EntityRef source, SubQueueKind sub, CancellationToken ct)
    {
        if (sub == SubQueueKind.DeadLetter || source.Kind != EntityKind.Queue) return int.MaxValue;
        if (_maxDeliveryCount.TryGetValue(source.Name, out var cached)) return cached;
        QueueProperties queue = await bus.Admin.GetQueueAsync(source.Name, ct);
        return _maxDeliveryCount[source.Name] = queue.MaxDeliveryCount;
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> SubscriptionsByTopicAsync(CancellationToken ct) =>
        (await catalog.ListAsync(ct))
            .Where(e => e.Ref.Kind == EntityKind.Subscription)
            .GroupBy(e => e.Ref.TopicName!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(e => e.Ref.Name).ToList(), StringComparer.OrdinalIgnoreCase);

    private static string FanOutWarning(ResendTarget target) =>
        $"Sent to topic {target.EntityName}, so every subscription receives a copy: {string.Join(", ", target.FanOutSubscriptions)}.";

    internal static string Describe(EntityRef entity, SubQueueKind sub) =>
        sub == SubQueueKind.DeadLetter ? $"{entity.Path}/$DeadLetterQueue" : entity.Path;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
