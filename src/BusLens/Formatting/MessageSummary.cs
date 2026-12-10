using BusLens.Bus;

namespace BusLens.Formatting;

/// <summary>How a message reads in a one-line list: its type, a short body preview and whether MassTransit faulted it.</summary>
public sealed record MessageSummary(string Type, string Preview, bool IsFault)
{
    /// <summary>
    /// Runs once per list row, so it never builds a document for JSON: a MassTransit envelope (any version) shows its message type
    /// and a slice of the inner message; raw MassTransit messages take the type from MT-MessageType; anything else shows Subject and body.
    /// </summary>
    public static MessageSummary Of(PeekedMessage m)
    {
        string? type;
        string preview;
        if (MassTransitEnvelope.TryReadSummary(m.Body, m.ContentType, out type, out var inner))
        {
            preview = JsonFormatter.Preview(new BinaryData(inner));
        }
        else if (LooksLikeXmlEnvelope(m.Body.ToMemory().Span) && MassTransitEnvelope.TryParse(m.Body, m.ContentType, out var xml))
        {
            type = xml!.ShortType;
            preview = xml.InnerMessage is { } x ? JsonFormatter.Preview(BinaryData.FromString(x)) : JsonFormatter.Preview(m.Body);
        }
        else
        {
            type = null;
            preview = JsonFormatter.Preview(m.Body, binaryLabel: MassTransitEnvelope.OpaqueFormat(m.ContentType) ?? "binary");
        }

        type ??= MassTransitEnvelope.ShortTypeFromHeaders(m.ApplicationProperties) ?? m.Subject ?? "—";
        var isFault = m.DeadLetterReason is null && MassTransitEnvelope.HasFaultHeaders(m.ApplicationProperties);
        return new MessageSummary(type, preview, isFault);
    }

    /// <summary>Only XML whose start mentions an envelope is worth a full parse on a list row.</summary>
    private static bool LooksLikeXmlEnvelope(ReadOnlySpan<byte> body) =>
        MassTransitEnvelope.FirstSignificantByte(body) == (byte)'<' &&
        body[..Math.Min(body.Length, 512)].IndexOf("envelope"u8) >= 0;
}
