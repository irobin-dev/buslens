using BusLens.Formatting;

namespace BusLens.Tests.Unit;

/// <summary>The one-line list summary, for every kind of body BusLens meets: MassTransit of any version, raw JSON, XML and plain apps.</summary>
public class MessageSummaryTests
{
    private static PeekedMessage Msg(string body, string? contentType = null, string? subject = null,
        Dictionary<string, object>? props = null, string? deadLetterReason = null) => Msg(BinaryData.FromString(body), contentType, subject, props, deadLetterReason);

    private static PeekedMessage Msg(BinaryData body, string? contentType = null, string? subject = null,
        Dictionary<string, object>? props = null, string? deadLetterReason = null) => new(
        1, "m1", null, subject, contentType, DateTimeOffset.UtcNow, 1, null, TimeSpan.FromHours(1),
        deadLetterReason, null, null, props ?? new Dictionary<string, object>(), body, "Active");

    [Theory]
    [InlineData(MassTransitEnvelopeTests.V7Body)]
    [InlineData(MassTransitEnvelopeTests.V8Body)]
    [InlineData(MassTransitEnvelopeTests.V9Body)]
    [InlineData(MassTransitEnvelopeTests.PascalBody)]
    public void Envelope_AnyVersion_ShowsTypeAndInnerMessage(string body)
    {
        var s = MessageSummary.Of(Msg(body, "application/vnd.masstransit+json", subject: "ignored"));
        Assert.Equal("SubmitOrder", s.Type);
        Assert.StartsWith("{", s.Preview);
        Assert.Contains("rderId", s.Preview);
        Assert.DoesNotContain("messageType", s.Preview, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\n", s.Preview);
        Assert.False(s.IsFault);
    }

    [Fact]
    public void XmlEnvelope_ShowsTypeAndInnerMessage()
    {
        var s = MessageSummary.Of(Msg(MassTransitEnvelopeTests.XmlBody, "application/vnd.masstransit+xml"));
        Assert.Equal("SubmitOrder", s.Type);
        Assert.StartsWith("<message>", s.Preview);
        Assert.Contains("<quantity>4</quantity>", s.Preview);
    }

    [Fact]
    public void RawJson_FromMassTransit_TakesTypeFromHeader()
    {
        var s = MessageSummary.Of(Msg("""{"orderId":"7f2b1a3c","quantity":3}""", "application/json",
            props: new() { ["MT-MessageType"] = "urn:message:Acme.Orders:SubmitOrder", ["MessageId"] = "0b3f0000" }));
        Assert.Equal("SubmitOrder", s.Type);
        Assert.Equal("""{"orderId":"7f2b1a3c","quantity":3}""", s.Preview);
    }

    [Fact]
    public void PlainMessage_UsesSubject()
    {
        var s = MessageSummary.Of(Msg("""{"orderId":1}""", "application/json", subject: "OrderPlaced"));
        Assert.Equal("OrderPlaced", s.Type);
        Assert.Equal("""{"orderId":1}""", s.Preview);
        Assert.False(s.IsFault);
    }

    [Fact]
    public void PlainText_WithoutSubject_ShowsDash()
    {
        var s = MessageSummary.Of(Msg("hello   world"));
        Assert.Equal("—", s.Type);
        Assert.Equal("hello world", s.Preview);
    }

    [Fact]
    public void JsonWithMessageProperty_IsNotMistakenForAnEnvelope()
    {
        var s = MessageSummary.Of(Msg("""{"message":"hi","level":"info"}""", "application/json", subject: "Log"));
        Assert.Equal("Log", s.Type);
        Assert.Contains("level", s.Preview);
    }

    [Theory]
    [InlineData("application/vnd.masstransit+bson", "⟨MassTransit BSON envelope, 5 bytes⟩")]
    [InlineData("application/vnd.masstransit+aes", "⟨MassTransit encrypted envelope, 5 bytes⟩")]
    [InlineData("application/vnd.masstransit+msgpack", "⟨MassTransit MessagePack envelope, 5 bytes⟩")]
    [InlineData("application/octet-stream", "⟨binary, 5 bytes⟩")]
    public void BinaryBodies_AreNamedSafely(string contentType, string preview)
    {
        var s = MessageSummary.Of(Msg(BinaryData.FromBytes([0x16, 0x00, 0x00, 0x00, 0xFF]), contentType));
        Assert.Equal(preview, s.Preview);
    }

    [Fact]
    public void ErrorQueueMessage_IsFault_WhateverTheHeaderCasing()
    {
        Assert.True(MessageSummary.Of(Msg("{}", props: new() { ["MT-Fault-ExceptionType"] = "E" })).IsFault);
        Assert.True(MessageSummary.Of(Msg("{}", props: new() { ["mt-fault-exceptiontype"] = "E" })).IsFault);
    }

    [Fact]
    public void NativeDeadLetter_ByMassTransit_IsFault()
    {
        // MassTransit dead-letters with properties only: no DeadLetterReason.
        var s = MessageSummary.Of(Msg(MassTransitEnvelopeTests.V8Body, "application/vnd.masstransit+json",
            props: new() { ["MT-Reason"] = "fault", ["MT-Fault-ExceptionType"] = "InvalidOperationException", ["MT-Fault-Message"] = "Out of stock" }));
        Assert.True(s.IsFault);
    }

    [Fact]
    public void BrokerDeadLetter_ShowsItsReasonInstead()
    {
        var s = MessageSummary.Of(Msg("{}", props: new() { ["MT-Fault-ExceptionType"] = "E" }, deadLetterReason: "MaxDeliveryCountExceeded"));
        Assert.False(s.IsFault);
    }
}
