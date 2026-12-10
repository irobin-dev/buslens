using System.Runtime.CompilerServices;
using Azure.Messaging.ServiceBus;

namespace BusLens.Bus;

/// <summary>Interactive: a person is waiting on this read (a page, a message). Bulk: long reads (search) that must leave
/// <see cref="PeekBudget.Reserve"/> for interactive ones.</summary>
public enum PeekPriority { Interactive, Bulk }

/// <summary>
/// Read-only access to messages. Everything here peeks: nothing is locked, received or changed,
/// and delivery counts stay as they are. Every peek draws from the shared <see cref="PeekBudget"/>.
/// </summary>
public sealed class MessagePeeker(BusConnection bus, PeekBudget? budget = null)
{
    private const int Batch = 250;

    public PeekBudget Budget { get; } = budget ?? PeekBudget.Unlimited();

    /// <summary>Oldest first, at most <paramref name="cap"/> messages.</summary>
    public async IAsyncEnumerable<PeekedMessage> PeekAllAsync(
        EntityRef entity, SubQueueKind sub, int cap, [EnumeratorCancellation] CancellationToken ct,
        PeekPriority priority = PeekPriority.Interactive)
    {
        if (entity.Kind == EntityKind.Topic || cap <= 0) yield break;

        long from = 0;
        var yielded = 0;
        while (yielded < cap)
        {
            var batch = await PeekBatchAsync(entity, sub, Math.Min(Batch, cap - yielded), from, ct, priority);
            if (batch.Count == 0) yield break;

            foreach (var m in batch)
            {
                yield return Map(m);
                if (++yielded >= cap) yield break;
            }
            from = batch[^1].SequenceNumber + 1;
        }
    }

    /// <summary>Waits for budget if it must; bulk reads leave the reserve for interactive ones.</summary>
    private async Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekBatchAsync(
        EntityRef entity, SubQueueKind sub, int max, long from, CancellationToken ct, PeekPriority priority = PeekPriority.Interactive)
    {
        var granted = await Budget.TakeAsync(max, ct, priority == PeekPriority.Bulk ? Budget.Reserve : 0);
        var got = 0;
        try
        {
            var batch = await RawPeekAsync(entity, sub, granted, from, ct);
            got = batch.Count;
            return batch;
        }
        finally { Budget.Return(granted - got); }
    }

    /// <summary>
    /// Background: sequence numbers only, never waits. Null when the budget (above <paramref name="keep"/>) is spent for now;
    /// a single-message probe (<paramref name="max"/> = 1) always runs (see <see cref="PeekBudget.TakeProbe"/>).
    /// </summary>
    public async Task<IReadOnlyList<long>?> TryPeekSequencesAsync(
        EntityRef entity, SubQueueKind sub, long from, int max, int keep, CancellationToken ct)
    {
        var granted = max == 1 ? Budget.TakeProbe() : Budget.TryTake(max, keep);
        if (granted == 0) return null;
        var got = 0;
        try
        {
            var batch = await RawPeekAsync(entity, sub, granted, from, ct);
            got = batch.Count;
            return batch.Select(m => m.SequenceNumber).ToList();
        }
        finally { Budget.Return(granted - got); }
    }

    private async Task<IReadOnlyList<ServiceBusReceivedMessage>> RawPeekAsync(
        EntityRef entity, SubQueueKind sub, int max, long from, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var receiver = bus.GetPeekReceiver(entity, sub);
            try
            {
                return await receiver.PeekMessagesAsync(max, from, ct);
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
            {
                await bus.ForgetPeekReceiverAsync(entity, sub, receiver); // deleted (maybe re-created later): don't reuse the link
                throw;
            }
            catch (ObjectDisposedException) when (attempt == 0)
            {
                // The cached receiver was closed (e.g. by a concurrent caller that saw the entity vanish): open a fresh one.
                await bus.ForgetPeekReceiverAsync(entity, sub, receiver);
            }
            catch (InvalidOperationException ex) when (ex is not ObjectDisposedException
                                                       && ex.Message.Contains("auto-forwarding", StringComparison.OrdinalIgnoreCase))
            {
                // The broker refuses to browse an auto-forwarding entity. Its messages move on immediately, so it is empty.
                return [];
            }
        }
    }

    /// <summary>
    /// Newest first. <paramref name="beforeSequenceNumber"/> is the last sequence number of the previous page (null for the first page).
    /// Reads about one page, not the whole sub-queue: it finds the end with single-message probes, then reads backwards in
    /// growing windows (sequence numbers rise but have gaps where messages were removed).
    /// </summary>
    public async Task<IReadOnlyList<PeekedMessage>> PeekPageAsync(
        EntityRef entity, SubQueueKind sub, long? beforeSequenceNumber, int pageSize, CancellationToken ct)
    {
        if (entity.Kind == EntityKind.Topic || pageSize <= 0) return [];

        var head = await PeekBatchAsync(entity, sub, 1, 0, ct);
        if (head.Count == 0) return [];
        var floor = head[0].SequenceNumber;
        var upper = beforeSequenceNumber ?? await FindEndAsync(entity, sub, floor, ct); // exclusive
        if (upper <= floor) return [];

        for (var span = (long)pageSize; ; span *= 2)
        {
            var from = Math.Max(floor, upper - span);
            var window = await ReadRangeAsync(entity, sub, from, upper, ct);
            if (window.Count >= pageSize || from == floor)
                return window.TakeLast(pageSize).Reverse().ToList();
        }
    }

    /// <summary>A sequence number with no message at or after it: gallop forward from a known message, then bisect.</summary>
    private async Task<long> FindEndAsync(EntityRef entity, SubQueueKind sub, long known, CancellationToken ct)
    {
        long last = known, empty;
        for (long step = 1; ; step *= 2)
        {
            var probe = await PeekBatchAsync(entity, sub, 1, last + step, ct);
            if (probe.Count == 0) { empty = last + step; break; }
            last = probe[0].SequenceNumber;
        }
        while (empty - last > 1)
        {
            var mid = last + (empty - last) / 2;
            var probe = await PeekBatchAsync(entity, sub, 1, mid, ct);
            if (probe.Count == 0) empty = mid;
            else last = probe[0].SequenceNumber;
        }
        return Math.Max(empty, last + 1); // a message that arrived during the search can sit past "empty"
    }

    /// <summary>Every message with <paramref name="from"/> ≤ sequence number &lt; <paramref name="upper"/>, oldest first.</summary>
    private async Task<List<PeekedMessage>> ReadRangeAsync(EntityRef entity, SubQueueKind sub, long from, long upper, CancellationToken ct)
    {
        var result = new List<PeekedMessage>();
        while (from < upper)
        {
            var batch = await PeekBatchAsync(entity, sub, (int)Math.Min(Batch, upper - from), from, ct);
            if (batch.Count == 0) break;
            foreach (var m in batch)
                if (m.SequenceNumber < upper) result.Add(Map(m));
            from = batch[^1].SequenceNumber + 1;
        }
        return result;
    }

    /// <summary>Counts by peeking (the emulator's runtime counts are not reliable). Stops at <paramref name="cap"/>.</summary>
    public async Task<MessageCount> CountAsync(EntityRef entity, SubQueueKind sub, int cap, CancellationToken ct)
    {
        var n = 0;
        await foreach (var _ in PeekAllAsync(entity, sub, cap + 1, ct))
            n++;
        return n > cap ? new MessageCount(cap, true) : new MessageCount(n, false);
    }

    internal static PeekedMessage Map(ServiceBusReceivedMessage m) => new(
        m.SequenceNumber,
        m.MessageId,
        m.CorrelationId,
        m.Subject,
        m.ContentType,
        m.EnqueuedTime,
        m.DeliveryCount,
        m.ScheduledEnqueueTime == default ? null : m.ScheduledEnqueueTime,
        m.TimeToLive,
        m.DeadLetterReason,
        m.DeadLetterErrorDescription,
        m.DeadLetterSource,
        m.ApplicationProperties,
        m.Body,
        m.State.ToString());
}
