using BusLens.Formatting;

namespace BusLens.Tests.Unit;

public class JsonFormatterTests
{
    [Fact]
    public void Format_ValidJson_ProducesPropertyNamesAndStrings()
    {
        var tokens = JsonFormatter.Format(BinaryData.FromString("""{"name":"x","n":1,"ok":true,"z":null}"""));

        Assert.Contains(tokens, t => t.Kind == JsonTokenKind.PropertyName && t.Text == "\"name\"");
        Assert.Contains(tokens, t => t.Kind == JsonTokenKind.String && t.Text == "\"x\"");
        Assert.Contains(tokens, t => t.Kind == JsonTokenKind.Number && t.Text == "1");
        Assert.Contains(tokens, t => t.Kind == JsonTokenKind.Literal && t.Text == "true");
        Assert.Contains(tokens, t => t.Kind == JsonTokenKind.Literal && t.Text == "null");
        // Concatenation reproduces indented JSON.
        var text = string.Concat(tokens.Select(t => t.Text));
        Assert.Contains("\n", text);
        Assert.Contains("\"name\": \"x\"", text);
    }

    [Fact]
    public void Format_PlainText_SingleTextToken()
    {
        var tokens = JsonFormatter.Format(BinaryData.FromString("hello world"));
        var t = Assert.Single(tokens);
        Assert.Equal(new JsonToken(JsonTokenKind.Text, "hello world"), t);
    }

    [Fact]
    public void Format_Binary_ShowsByteCount()
    {
        var t = Assert.Single(JsonFormatter.Format(BinaryData.FromBytes([0xFF, 0xFE, 0x00])));
        Assert.Equal(JsonTokenKind.Text, t.Kind);
        Assert.Equal("⟨binary, 3 bytes⟩", t.Text);
    }

    [Fact]
    public void Format_Empty_SingleEmptyText()
    {
        var t = Assert.Single(JsonFormatter.Format(BinaryData.FromBytes([])));
        Assert.Equal(new JsonToken(JsonTokenKind.Text, ""), t);
    }

    [Fact]
    public void Format_EscapedStringsStayReadable()
    {
        var text = string.Concat(JsonFormatter.Format(BinaryData.FromString("""{"q":"a<b & 'c' é"}""")).Select(t => t.Text));
        Assert.Contains("a<b & 'c' é", text);
    }

    [Fact]
    public void Preview_CollapsesWhitespace_AndTruncatesWithEllipsis()
    {
        var body = BinaryData.FromString("{\n   \"a\":   1,\n\n \"b\": \"" + new string('x', 300) + "\"\n}");
        var p = JsonFormatter.Preview(body, 40);
        Assert.Equal(40, p.Length);
        Assert.EndsWith("…", p);
        Assert.StartsWith("{ \"a\": 1, \"b\": \"x", p);
        Assert.DoesNotContain("\n", p);
    }
}
