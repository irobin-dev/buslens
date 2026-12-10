using System.Globalization;

namespace BusLens.Bus;

public enum EntityKind { Queue, Topic, Subscription }

public enum SubQueueKind { Active, DeadLetter }

public sealed record EntityRef(EntityKind Kind, string Name, string? TopicName)
{
    /// <summary>Service Bus path: the queue or topic name, or "{topic}/Subscriptions/{name}".</summary>
    public string Path => Kind == EntityKind.Subscription ? $"{TopicName}/Subscriptions/{Name}" : Name;

    public override string ToString() => Path;
}

/// <param name="ForwardTo">Entity this one auto-forwards to. Its active queue is always empty and cannot be browsed.</param>
public sealed record EntityInfo(EntityRef Ref, bool RequiresSession, bool IsMassTransitErrorQueue, string? ForwardTo = null)
{
    /// <summary>The admin API may return a bare name or a full sb:// URI; keep just the entity path.</summary>
    public static string? NormalizeForwardTo(string? forwardTo)
    {
        if (string.IsNullOrWhiteSpace(forwardTo)) return null;
        return Uri.TryCreate(forwardTo, UriKind.Absolute, out var uri) && uri.Scheme is "sb" or "amqp" or "amqps" or "http" or "https"
            ? Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'))
            : forwardTo.Trim('/');
    }

    public static bool IsErrorQueueName(string name) =>
        name.EndsWith("_error", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("_skipped", StringComparison.OrdinalIgnoreCase);
}

public sealed record PeekedMessage(
    long SequenceNumber,
    string MessageId,
    string? CorrelationId,
    string? Subject,
    string? ContentType,
    DateTimeOffset EnqueuedTime,
    int DeliveryCount,
    DateTimeOffset? ScheduledEnqueueTime,
    TimeSpan TimeToLive,
    string? DeadLetterReason,
    string? DeadLetterErrorDescription,
    string? DeadLetterSource,
    IReadOnlyDictionary<string, object> ApplicationProperties,
    BinaryData Body,
    string State);

public sealed record MessageCount(int Value, bool Capped)
{
    public string Display => Value.ToString("N0", CultureInfo.InvariantCulture) + (Capped ? "+" : "");
}

public sealed record EntityCounts(MessageCount Active, MessageCount DeadLetter);
