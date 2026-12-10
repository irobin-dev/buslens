using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace BusLens.Bus;

/// <summary>Why MassTransit (any version) moved a message: the MT-Fault-* and MT-Reason headers it writes to application properties.</summary>
public sealed record FaultInfo(
    string? ExceptionType,
    string? Message,
    string? StackTrace,
    string? InputAddress,
    DateTimeOffset? Timestamp,
    string? ConsumerType = null,
    string? MessageType = null,
    string? RetryCount = null,
    string? Reason = null,
    string? Host = null)
{
    /// <summary>MassTransit's dead-letter transport (the _skipped queue, or the DLQ) marks messages no consumer accepted with MT-Reason "dead-letter".</summary>
    public bool IsSkipped => ExceptionType is null &&
        (string.Equals(Reason, "dead-letter", StringComparison.OrdinalIgnoreCase) || string.Equals(Reason, "skipped", StringComparison.OrdinalIgnoreCase));
}

public enum EnvelopeSyntax { Json, Xml }

/// <param name="MessageTypes">The envelope's message type URNs, most specific first.</param>
/// <param name="ShortType">The first type without namespace, e.g. "SubmitOrder" or "Fault&lt;SubmitOrder&gt;".</param>
/// <param name="InnerMessage">The "message" part, pretty-printed in <paramref name="Syntax"/>.</param>
/// <param name="Envelope">The whole envelope, pretty-printed in <paramref name="Syntax"/>.</param>
public sealed record MassTransitEnvelopeInfo(
    IReadOnlyList<string> MessageTypes, string? ShortType, string? InnerMessage, string Envelope, EnvelopeSyntax Syntax);

/// <summary>
/// Recognises what MassTransit v7, v8 and v9 put on Azure Service Bus messages: the JSON envelope (Newtonsoft or System.Text.Json,
/// camelCase or PascalCase), the XML envelope, the binary serializers, and the fault headers. Never throws on foreign bodies,
/// and nothing here is required: plain Service Bus messages simply are not envelopes. See docs/masstransit.md.
/// </summary>
public static class MassTransitEnvelope
{
    public const string ContentType = "application/vnd.masstransit+json";
    public const string XmlContentType = "application/vnd.masstransit+xml";

    internal static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonNodeOptions CaseInsensitive = new() { PropertyNameCaseInsensitive = true };

    private static readonly XmlReaderSettings SafeXml = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>Full parse for the detail pane: types, inner message and envelope, pretty-printed.</summary>
    public static bool TryParse(BinaryData body, string? contentType, out MassTransitEnvelopeInfo? info)
    {
        info = null;
        var bytes = body.ToMemory();
        return FirstSignificantByte(bytes.Span) switch
        {
            (byte)'{' => TryParseJson(bytes, IsMediaType(contentType, ContentType), out info),
            (byte)'<' => TryParseXml(body, IsMediaType(contentType, XmlContentType), out info),
            _ => false,
        };
    }

    /// <summary>
    /// Cheap check for list rows: reads only the top level of a JSON envelope, without building a document.
    /// <paramref name="innerMessage"/> is a slice of the body, not a copy. XML envelopes are not handled here.
    /// </summary>
    public static bool TryReadSummary(BinaryData body, string? contentType, out string? shortType, out ReadOnlyMemory<byte> innerMessage)
    {
        shortType = null;
        innerMessage = default;
        var bytes = body.ToMemory();
        if (FirstSignificantByte(bytes.Span) != (byte)'{') return false;

        string? firstType = null;
        bool hasTypes = false, hasMessage = false;
        int start = 0, end = 0;
        try
        {
            var reader = new Utf8JsonReader(bytes.Span, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (NameIs(ref reader, "messageType"u8))
                {
                    if (hasTypes) return false;
                    hasTypes = true;
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.String) firstType = reader.GetString();
                    else if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            if (firstType is null && reader.TokenType == JsonTokenType.String) firstType = reader.GetString();
                            else reader.Skip();
                        }
                    }
                    else reader.Skip();
                }
                else if (NameIs(ref reader, "message"u8))
                {
                    if (hasMessage) return false;
                    hasMessage = true;
                    reader.Read();
                    start = (int)reader.TokenStartIndex;
                    reader.Skip();
                    end = (int)reader.BytesConsumed;
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }
        }
        catch (JsonException) { return false; }

        if (!hasMessage || !(hasTypes || IsMediaType(contentType, ContentType))) return false;
        shortType = firstType is null ? null : ShortTypeName(firstType);
        innerMessage = bytes[start..end];
        return true;
    }

    private static bool NameIs(ref Utf8JsonReader reader, ReadOnlySpan<byte> name) =>
        reader.ValueIsEscaped
            ? string.Equals(reader.GetString(), Encoding.UTF8.GetString(name), StringComparison.OrdinalIgnoreCase)
            : Ascii.EqualsIgnoreCase(reader.ValueSpan, name);

    private static bool TryParseJson(ReadOnlyMemory<byte> bytes, bool declared, out MassTransitEnvelopeInfo? info)
    {
        info = null;
        try
        {
            if (JsonNode.Parse(bytes.Span, CaseInsensitive) is not JsonObject obj) return false;

            var hasMessage = obj.TryGetPropertyValue("message", out var message);
            var hasTypes = obj.TryGetPropertyValue("messageType", out var typesNode) && typesNode is JsonArray or JsonValue;
            if (!(hasMessage && (hasTypes || declared))) return false;

            List<string> types = typesNode switch
            {
                JsonArray array => array.Select(t => t?.GetValueKind() == JsonValueKind.String ? t.GetValue<string>() : null).OfType<string>().ToList(),
                JsonValue v when v.GetValueKind() == JsonValueKind.String => [v.GetValue<string>()],
                _ => [],
            };

            info = new MassTransitEnvelopeInfo(
                types,
                types.Count > 0 ? ShortTypeName(types[0]) : null,
                message?.ToJsonString(Indented),
                obj.ToJsonString(Indented),
                EnvelopeSyntax.Json);
            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            // Malformed, too deep, or names that collide when case is ignored: not an envelope.
            return false;
        }
    }

    private static bool TryParseXml(BinaryData body, bool declared, out MassTransitEnvelopeInfo? info)
    {
        info = null;
        try
        {
            using var reader = XmlReader.Create(body.ToStream(), SafeXml);
            var root = XDocument.Load(reader).Root;
            if (root is null || !(declared || root.Name.LocalName.Equals("envelope", StringComparison.OrdinalIgnoreCase))) return false;

            var message = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("message", StringComparison.OrdinalIgnoreCase));
            if (message is null) return false;

            var types = root.Elements()
                .Where(e => e.Name.LocalName.Equals("messageType", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value.Trim())
                .Where(t => t.Length > 0)
                .ToList();
            if (types.Count == 0 && !declared) return false;

            info = new MassTransitEnvelopeInfo(
                types,
                types.Count > 0 ? ShortTypeName(types[0]) : null,
                message.ToString(),
                root.ToString(),
                EnvelopeSyntax.Xml);
            return true;
        }
        catch (XmlException) { return false; }
    }

    /// <summary>Skips a UTF-8 BOM and whitespace.</summary>
    internal static byte FirstSignificantByte(ReadOnlySpan<byte> span)
    {
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        foreach (var b in span)
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) return b;
        return 0;
    }

    /// <summary>"application/vnd.masstransit+json; charset=utf-8" matches "application/vnd.masstransit+json".</summary>
    private static bool IsMediaType(string? contentType, string mediaType)
    {
        if (contentType is null) return false;
        var span = contentType.AsSpan();
        var semi = span.IndexOf(';');
        if (semi >= 0) span = span[..semi];
        return span.Trim().Equals(mediaType, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Names MassTransit's binary serializers, whose bodies BusLens can only show as bytes. Null for anything else.</summary>
    public static string? OpaqueFormat(string? contentType) =>
        IsMediaType(contentType, "application/vnd.masstransit+bson") ? "MassTransit BSON envelope"
        : IsMediaType(contentType, "application/vnd.masstransit+aes") || IsMediaType(contentType, "application/vnd.masstransit.v2+aes") ? "MassTransit encrypted envelope"
        : IsMediaType(contentType, "application/vnd.masstransit+msgpack") ? "MassTransit MessagePack envelope"
        : null;

    /// <summary>
    /// "urn:message:Acme.Orders:SubmitOrder" → "SubmitOrder"; "urn:message:MassTransit:Fault[[Acme.Orders:SubmitOrder]]" → "Fault&lt;SubmitOrder&gt;".
    /// </summary>
    public static string ShortTypeName(string urn)
    {
        if (urn.IndexOf('[') < 0)
        {
            var last = urn.LastIndexOf(':');
            return last >= 0 ? urn[(last + 1)..] : urn;
        }

        var generic = urn.Replace("[[", "<").Replace("]]", ">").Replace("],[", ", ");
        var sb = new StringBuilder(generic.Length);
        var tokenStart = 0;
        for (var i = 0; i <= generic.Length; i++)
        {
            if (i < generic.Length && generic[i] is not ('<' or '>' or ',' or ' ')) continue;
            var token = generic.AsSpan(tokenStart, i - tokenStart);
            var colon = token.LastIndexOf(':');
            sb.Append(colon >= 0 ? token[(colon + 1)..] : token);
            if (i < generic.Length) sb.Append(generic[i]);
            tokenStart = i + 1;
        }
        return sb.ToString();
    }

    /// <summary>Raw JSON/XML serializers put the type in the MT-MessageType header as a ';'-separated list of URNs.</summary>
    public static string? ShortTypeFromHeaders(IReadOnlyDictionary<string, object> applicationProperties)
    {
        if (Header(applicationProperties, "MT-MessageType") is not string { Length: > 0 } types) return null;
        var semi = types.IndexOf(';');
        return ShortTypeName(semi >= 0 ? types[..semi] : types);
    }

    /// <summary>Topics MassTransit publishes Fault&lt;T&gt; events to, e.g. "MassTransit/Fault--Acme.Orders/SubmitOrder--".</summary>
    public static bool IsFaultTopic(string name) =>
        IsFaultPrefix(name, "MassTransit/Fault") || IsFaultPrefix(name, "MassTransit.Fault") ||
        name.StartsWith("Fault--", StringComparison.OrdinalIgnoreCase);

    private static bool IsFaultPrefix(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (name.Length == prefix.Length || name[prefix.Length] == '-');

    /// <summary>Reads a header by name, ignoring case. Exact-case lookup first, so the common case costs one hash lookup.</summary>
    public static object? Header(IReadOnlyDictionary<string, object> applicationProperties, string key)
    {
        if (applicationProperties.TryGetValue(key, out var value)) return value;
        foreach (var (k, v) in applicationProperties)
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    /// <summary>
    /// True for the headers MassTransit adds when it moves a message aside: MT-Fault-* exception details and MT-Reason.
    /// MT-Fault-Address is not one of them: it is a routing header (where faults should go) that a normal message can carry.
    /// Resend and clone drop these so the copy looks like the original send.
    /// </summary>
    public static bool IsFaultDetailHeader(string key) =>
        key.Equals("MT-Reason", StringComparison.OrdinalIgnoreCase) ||
        (key.StartsWith("MT-Fault-", StringComparison.OrdinalIgnoreCase) && !key.Equals("MT-Fault-Address", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the message carries MassTransit's exception headers. One pass, no allocations: safe per list row.</summary>
    public static bool HasFaultHeaders(IReadOnlyDictionary<string, object> applicationProperties)
    {
        foreach (var key in applicationProperties.Keys)
            if (key.Equals("MT-Fault-ExceptionType", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("MT-Fault-Message", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static FaultInfo? GetFault(IReadOnlyDictionary<string, object> applicationProperties)
    {
        string? exceptionType = null, message = null, stack = null, input = null, consumer = null, messageType = null, retry = null,
            reason = null, machine = null, process = null;
        DateTimeOffset? timestamp = null;

        foreach (var (key, value) in applicationProperties)
        {
            if (!key.StartsWith("MT-", StringComparison.OrdinalIgnoreCase) || value is null) continue;
            var name = key.AsSpan(3);
            if (name.Equals("Fault-ExceptionType", StringComparison.OrdinalIgnoreCase)) exceptionType = Text(value);
            else if (name.Equals("Fault-Message", StringComparison.OrdinalIgnoreCase)) message = Text(value);
            else if (name.Equals("Fault-StackTrace", StringComparison.OrdinalIgnoreCase)) stack = Text(value);
            else if (name.Equals("Fault-InputAddress", StringComparison.OrdinalIgnoreCase)) input = Text(value);
            else if (name.Equals("Fault-ConsumerType", StringComparison.OrdinalIgnoreCase)) consumer = Text(value);
            else if (name.Equals("Fault-MessageType", StringComparison.OrdinalIgnoreCase)) messageType = Text(value);
            else if (name.Equals("Fault-RetryCount", StringComparison.OrdinalIgnoreCase)) retry = Text(value);
            else if (name.Equals("Fault-Timestamp", StringComparison.OrdinalIgnoreCase)) timestamp = Time(value);
            else if (name.Equals("Reason", StringComparison.OrdinalIgnoreCase)) reason = Text(value);
            else if (name.Equals("Host-MachineName", StringComparison.OrdinalIgnoreCase)) machine = Text(value);
            else if (name.Equals("Host-ProcessName", StringComparison.OrdinalIgnoreCase)) process = Text(value);
        }

        if (exceptionType is null && message is null && stack is null && input is null && timestamp is null && consumer is null && reason is null)
            return null;

        var host = (process, machine) switch
        {
            ({ } p, { } m) => $"{p} on {m}",
            (null, { } m) => m,
            ({ } p, null) => p,
            _ => null,
        };
        return new FaultInfo(exceptionType, message, stack, input, timestamp, consumer, messageType, retry, reason, host);

        static string? Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } s ? s : null;

        static DateTimeOffset? Time(object value) => value switch
        {
            DateTimeOffset d => d,
            DateTime d => new DateTimeOffset(DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind)),
            string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var p) => p,
            _ => null,
        };
    }
}
