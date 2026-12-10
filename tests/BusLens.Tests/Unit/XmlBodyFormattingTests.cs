using BusLens.Formatting;

namespace BusLens.Tests.Unit;

/// <summary>XML bodies (MassTransit's XML envelope, raw XML apps) are shown indented; anything else that looks like XML stays as text.</summary>
public class XmlBodyFormattingTests
{
    private static string Text(string body) => string.Concat(JsonFormatter.Format(BinaryData.FromString(body)).Select(t => t.Text));

    [Fact]
    public void Xml_IsIndented()
    {
        var text = Text("<order><id>1</id><lines><line sku=\"A\" /></lines></order>");
        Assert.Contains("\n", text);
        Assert.Contains("  <id>1</id>", text);
        Assert.Contains("<line sku=\"A\" />", text);
    }

    [Fact]
    public void Xml_WithDeclaration_IsIndented() =>
        Assert.Contains("\n  <messageId>", Text(MassTransitEnvelopeTests.XmlBody));

    [Fact]
    public void Xml_WithDtd_IsLeftAsText()
    {
        const string body = """<?xml version="1.0"?><!DOCTYPE a [<!ENTITY x "boom">]><a>&x;</a>""";
        Assert.Equal(body, Text(body));
    }

    [Fact]
    public void BrokenXml_IsLeftAsText() =>
        Assert.Equal("<a><b></a>", Text("<a><b></a>"));
}
