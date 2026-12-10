using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace BusLens.Formatting;

public enum JsonTokenKind { Punctuation, PropertyName, String, Number, Literal, Whitespace, Text }

public sealed record JsonToken(JsonTokenKind Kind, string Text);

/// <summary>
/// Pretty-prints message bodies into coloured tokens. XML is indented and shown as text; anything else is shown as text,
/// or as a byte count (with <c>binaryLabel</c>, e.g. "MassTransit BSON envelope") when it is not UTF-8 text.
/// </summary>
public static class JsonFormatter
{
    public const int MaxBytes = 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static IReadOnlyList<JsonToken> Format(BinaryData body, string binaryLabel = "binary")
    {
        var bytes = body.ToMemory();
        if (bytes.IsEmpty) return [new(JsonTokenKind.Text, "")];

        if (bytes.Length > MaxBytes)
        {
            // Too large to pretty-print in the browser: show the first 1 MB as text (lenient decode, the cut may split a character).
            if (TryDecode(bytes[..1024]) is null) return [new(JsonTokenKind.Text, $"⟨{binaryLabel}, {bytes.Length:N0} bytes⟩")];
            var head = Encoding.UTF8.GetString(bytes.Span[..MaxBytes]);
            return [new(JsonTokenKind.Text, head + $"\n… truncated, showing 1 MB of {bytes.Length:N0} bytes")];
        }

        if (TryIndent(bytes.Span) is { } indented)
            return Tokenise(indented);

        if (TryIndentXml(body) is { } xml)
            return [new(JsonTokenKind.Text, xml)];

        return [new(JsonTokenKind.Text, TryDecode(bytes) ?? $"⟨{binaryLabel}, {bytes.Length:N0} bytes⟩")];
    }

    public static string Preview(BinaryData body, int maxLength = 140, string binaryLabel = "binary")
    {
        var bytes = body.ToMemory();
        if (bytes.IsEmpty) return "";
        var text = TryDecode(bytes.Length > MaxBytes ? bytes[..MaxBytes] : bytes);
        if (text is null) return $"⟨{binaryLabel}, {bytes.Length:N0} bytes⟩";

        var sb = new StringBuilder(Math.Min(text.Length, maxLength + 1));
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) { pendingSpace = sb.Length > 0; continue; }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            sb.Append(c);
            if (sb.Length > maxLength) break;
        }

        return sb.Length > maxLength ? sb.ToString(0, maxLength - 1) + "…" : sb.ToString();
    }

    private static string? TryDecode(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            var text = StrictUtf8.GetString(bytes.Span);
            // NUL and other C0 controls (except tab/CR/LF) mean binary, not text.
            return text.Any(c => c < 0x20 && c is not '\t' and not '\r' and not '\n') ? null : text;
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static readonly XmlReaderSettings SafeXml = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>MassTransit's XML envelope and raw XML apps: indent it. No DTDs (no entity expansion); anything malformed stays as is.</summary>
    private static string? TryIndentXml(BinaryData body)
    {
        var span = body.ToMemory().Span;
        var i = span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        while (i < span.Length && span[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        if (i >= span.Length || span[i] != (byte)'<') return null;
        try
        {
            using var reader = XmlReader.Create(body.ToStream(), SafeXml);
            var doc = XDocument.Load(reader);
            return doc.Declaration is { } declaration ? declaration + "\n" + doc : doc.ToString();
        }
        catch (XmlException) { return null; }
    }

    private static byte[]? TryIndent(ReadOnlySpan<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var buffer = new System.Buffers.ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
                   {
                       Indented = true,
                       Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                   }))
            {
                doc.WriteTo(writer);
            }
            return buffer.WrittenSpan.ToArray();
        }
        catch (JsonException) { return null; }
    }

    private static List<JsonToken> Tokenise(byte[] indented)
    {
        var tokens = new List<JsonToken>();
        var reader = new Utf8JsonReader(indented);
        var pos = 0;

        while (reader.Read())
        {
            var start = (int)reader.TokenStartIndex;
            EmitGap(indented, pos, start, tokens);

            var (kind, length) = reader.TokenType switch
            {
                JsonTokenType.PropertyName => (JsonTokenKind.PropertyName, reader.ValueSpan.Length + 2),
                JsonTokenType.String => (JsonTokenKind.String, reader.ValueSpan.Length + 2),
                JsonTokenType.Number => (JsonTokenKind.Number, reader.ValueSpan.Length),
                JsonTokenType.True or JsonTokenType.False or JsonTokenType.Null => (JsonTokenKind.Literal, reader.ValueSpan.Length),
                _ => (JsonTokenKind.Punctuation, 1), // { } [ ]
            };

            tokens.Add(new(kind, Encoding.UTF8.GetString(indented, start, length)));
            pos = start + length;
        }

        EmitGap(indented, pos, indented.Length, tokens);
        return tokens;
    }

    /// <summary>Between tokens there is only whitespace, ':' and ','.</summary>
    private static void EmitGap(byte[] text, int from, int to, List<JsonToken> tokens)
    {
        var i = from;
        while (i < to)
        {
            if (text[i] is (byte)':' or (byte)',')
            {
                tokens.Add(new(JsonTokenKind.Punctuation, ((char)text[i]).ToString()));
                i++;
                continue;
            }
            var ws = i;
            while (i < to && text[i] is not (byte)':' and not (byte)',') i++;
            tokens.Add(new(JsonTokenKind.Whitespace, Encoding.UTF8.GetString(text, ws, i - ws)));
        }
    }
}
