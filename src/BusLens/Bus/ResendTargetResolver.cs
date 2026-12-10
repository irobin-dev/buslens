namespace BusLens.Bus;

/// <summary>Where a resent message goes. Topic targets list every subscription that will receive a copy.</summary>
public sealed record ResendTarget(EntityKind Kind, string EntityName, IReadOnlyList<string> FanOutSubscriptions);

public static class ResendTargetResolver
{
    /// <summary>
    /// Dead-letter queues resend to their own entity (works for any app, and for MassTransit set up to dead-letter natively).
    /// MassTransit _error/_skipped queues resend to MT-Fault-InputAddress when it is present and readable (newer v8 and v9),
    /// otherwise to the queue name without its suffix (v7, older v8, and _skipped).
    /// </summary>
    public static ResendTarget? Resolve(
        EntityRef source,
        SubQueueKind subQueue,
        PeekedMessage message,
        IReadOnlyDictionary<string, IReadOnlyList<string>> knownSubscriptionsByTopic)
    {
        if (subQueue == SubQueueKind.DeadLetter)
        {
            return source.Kind switch
            {
                EntityKind.Queue => Queue(source.Name),
                EntityKind.Subscription => Topic(source.TopicName!, knownSubscriptionsByTopic),
                _ => null,
            };
        }

        if (source.Kind != EntityKind.Queue || !EntityInfo.IsErrorQueueName(source.Name))
            return null;

        var original = StripSuffix(source.Name);
        var input = MassTransitEnvelope.Header(message.ApplicationProperties, "MT-Fault-InputAddress") as string;
        if (TryParseAddress(input, out var kind, out var path))
        {
            if (kind == EntityKind.Topic) return Topic(path, knownSubscriptionsByTopic);
            // "sb://host/scope/queue": keep the queue the error queue was named after.
            return path.EndsWith("/" + original, StringComparison.OrdinalIgnoreCase) ? Queue(original) : Queue(path);
        }

        return Queue(original);
    }

    /// <summary>
    /// Reads a MassTransit endpoint address: "sb://host/queue", "sb://host/topic/Subscriptions/sub", "sb://host/topic?type=topic",
    /// "queue:name", "topic:name" or a bare entity path, each with or without query options such as "?autodelete=300".
    /// </summary>
    public static bool TryParseAddress(string? address, out EntityKind kind, out string path)
    {
        kind = EntityKind.Queue;
        path = "";
        if (string.IsNullOrWhiteSpace(address)) return false;
        address = address.Trim();

        string raw, query;
        var topic = false;
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            switch (uri.Scheme.ToLowerInvariant())
            {
                case "sb" or "amqp" or "amqps" or "http" or "https" or "queue":
                    break;
                case "topic":
                    topic = true;
                    break;
                default:
                    return false;
            }
            raw = uri.AbsolutePath;
            query = uri.Query;
        }
        else
        {
            if (address.Contains(' ') || address.Contains("://", StringComparison.Ordinal)) return false;
            var q = address.IndexOf('?');
            raw = q >= 0 ? address[..q] : address;
            query = q >= 0 ? address[q..] : "";
        }

        raw = Uri.UnescapeDataString(raw.Trim('/'));
        if (raw.Length == 0) return false;

        if (query.Contains("type=topic", StringComparison.OrdinalIgnoreCase)) topic = true;

        var sub = raw.LastIndexOf("/Subscriptions/", StringComparison.OrdinalIgnoreCase);
        if (sub > 0)
        {
            kind = EntityKind.Topic;
            path = raw[..sub];
            return true;
        }

        kind = topic ? EntityKind.Topic : EntityKind.Queue;
        path = raw;
        return true;
    }

    private static string StripSuffix(string name) =>
        name.EndsWith("_error", StringComparison.OrdinalIgnoreCase) ? name[..^"_error".Length]
        : name.EndsWith("_skipped", StringComparison.OrdinalIgnoreCase) ? name[..^"_skipped".Length]
        : name;

    private static ResendTarget Queue(string name) => new(EntityKind.Queue, name, []);

    private static ResendTarget Topic(string topic, IReadOnlyDictionary<string, IReadOnlyList<string>> subs)
    {
        var match = subs.FirstOrDefault(kv => kv.Key.Equals(topic, StringComparison.OrdinalIgnoreCase));
        return new(EntityKind.Topic, topic, match.Value ?? []);
    }
}
