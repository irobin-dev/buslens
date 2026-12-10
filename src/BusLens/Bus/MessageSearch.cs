using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Azure.Messaging.ServiceBus;

namespace BusLens.Bus;

/// <summary>Where a match was found: "Body", "MessageId", "CorrelationId", "Subject" or "Property:{key}".</summary>
public sealed record SearchHit(EntityRef Entity, SubQueueKind SubQueue, PeekedMessage Message, string MatchedIn);

/// <summary>Case-insensitive substring search across every queue and subscription, active and dead-letter.</summary>
public sealed class MessageSearch(EntityCatalog catalog, MessagePeeker peeker)
{
    public const int MinLength = 2;

    /// <summary>
    /// Searches every queue and subscription. <paramref name="known"/> (the live view's list) is searched first, for a
    /// fast first hit, while the full list is read from the emulator; entities created since are searched after.
    /// </summary>
    public async IAsyncEnumerable<SearchHit> SearchAsync(
        string text, int capPerSubQueue, [EnumeratorCancellation] CancellationToken ct, IReadOnlyList<EntityInfo>? known = null)
    {
        if (Normalize(text) is null) yield break;

        var listing = catalog.ListAsync(ct);
        _ = listing.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // observed even if we stop early

        var searched = new HashSet<EntityRef>();
        if (known is { Count: > 0 })
        {
            await foreach (var hit in SearchAsync(known, text, capPerSubQueue, ct))
                yield return hit;
            searched.UnionWith(known.Select(e => e.Ref));
        }

        var rest = (await listing).Where(e => !searched.Contains(e.Ref)).ToList();
        await foreach (var hit in SearchAsync(rest, text, capPerSubQueue, ct))
            yield return hit;
    }

    /// <summary>
    /// Searches the given entities, 8 sub-queues at a time; hits stream out as they are found (not in entity order).
    /// Entities deleted since they were listed are skipped.
    /// </summary>
    public async IAsyncEnumerable<SearchHit> SearchAsync(
        IReadOnlyList<EntityInfo> entities, string text, int capPerSubQueue, [EnumeratorCancellation] CancellationToken ct)
    {
        if (Normalize(text) is not { } needle) yield break;

        var work = entities
            .Where(e => e.Ref.Kind != EntityKind.Topic && !e.RequiresSession)
            .SelectMany(e => ((SubQueueKind[])[SubQueueKind.Active, SubQueueKind.DeadLetter])
                .Where(sub => !(sub == SubQueueKind.Active && e.ForwardTo is not null))
                .Select(sub => (e.Ref, sub)))
            .ToList();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); // stops the workers if the reader quits early
        var hits = Channel.CreateUnbounded<SearchHit>(new() { SingleReader = true });
        var producer = Task.Run(async () =>
        {
            try
            {
                await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = stop.Token },
                    async (item, token) =>
                    {
                        await using var messages = peeker.PeekAllAsync(item.Ref, item.sub, capPerSubQueue, token, PeekPriority.Bulk).GetAsyncEnumerator(token);
                        while (await NextAsync(messages))
                        {
                            if (Match(messages.Current, needle) is { } where)
                                await hits.Writer.WriteAsync(new SearchHit(item.Ref, item.sub, messages.Current, where), token);
                        }
                    });
                hits.Writer.Complete();
            }
            catch (Exception ex)
            {
                hits.Writer.Complete(ex);
            }
        }, CancellationToken.None);

        try
        {
            await foreach (var hit in hits.Reader.ReadAllAsync(ct))
                yield return hit;
        }
        finally
        {
            await stop.CancelAsync();
            try { await producer; } catch { /* already surfaced through the channel */ }
        }
    }

    private static string? Normalize(string? text) =>
        text?.Trim() is { Length: >= MinLength } t ? t : null;

    private static async Task<bool> NextAsync(IAsyncEnumerator<PeekedMessage> messages)
    {
        try
        {
            return await messages.MoveNextAsync();
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
            return false; // deleted while we were searching
        }
    }

    internal static string? Match(PeekedMessage m, string text)
    {
        bool Has(string? value) => value is not null && value.Contains(text, StringComparison.OrdinalIgnoreCase);

        if (Has(m.MessageId)) return "MessageId";
        if (Has(m.CorrelationId)) return "CorrelationId";
        if (Has(m.Subject)) return "Subject";
        if (Has(Encoding.UTF8.GetString(m.Body.ToMemory().Span))) return "Body";
        foreach (var (key, value) in m.ApplicationProperties)
        {
            if (Has(key) || Has(Convert.ToString(value, CultureInfo.InvariantCulture)))
                return $"Property:{key}";
        }
        return null;
    }
}
