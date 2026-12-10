namespace BusLens.Tests.Unit;

/// <summary>
/// Bodies as MassTransit v7, v8 and v9 put them on Azure Service Bus (see docs/masstransit.md), plus foreign bodies that must never throw.
/// </summary>
public class MassTransitEnvelopeTests
{
    // v8 / v9: System.Text.Json, camelCase, compact, nulls written.
    internal const string V8Body = """
    {"messageId":"0b3f0000-5d1e-0015-7e2a-08de1f6e1c2a","requestId":null,"correlationId":null,"conversationId":"0b3f0000-5d1e-0015-a1c4-08de1f6e1c2b","initiatorId":null,"sourceAddress":"sb://localhost/build-agent_AcmeApi_bus_7yyoyyfcxb1n5akwbdqmcm8xpu?autodelete=300","destinationAddress":"sb://localhost/submit-order","responseAddress":null,"faultAddress":null,"messageType":["urn:message:Acme.Orders:SubmitOrder"],"message":{"orderId":"7f2b1a3c-0000-0000-0000-000000000001","quantity":3},"expirationTime":null,"sentTime":"2026-12-10T10:00:00.1234567Z","headers":{},"host":{"machineName":"build-agent","processName":"Acme.Api","processId":4242,"assembly":"Acme.Api","assemblyVersion":"1.0.0.0","frameworkVersion":"10.0.0","massTransitVersion":"8.5.5.0","operatingSystemVersion":"Unix 15.0.0"}}
    """;

    internal const string V9Body = """
    {"messageId":"0b3f0000-5d1e-0015-7e2a-08de1f6e1c2c","conversationId":"0b3f0000-5d1e-0015-a1c4-08de1f6e1c2d","sourceAddress":"sb://localhost/build-agent_AcmeApi_bus_abc?autodelete=300","destinationAddress":"sb://localhost/submit-order","messageType":["urn:message:Acme.Orders:SubmitOrder","urn:message:Acme.Orders:IOrderCommand"],"message":{"orderId":"7f2b1a3c-0000-0000-0000-000000000009","quantity":1},"sentTime":"2026-12-10T10:00:00Z","headers":{"Tenant":"north"},"host":{"machineName":"build-agent","processName":"Acme.Api","massTransitVersion":"9.1.0.0"}}
    """;

    // v7: Newtonsoft.Json, camelCase, indented, nulls omitted, offsets in dates.
    internal const string V7Body = """
    {
      "messageId": "0b3f0000-5d1e-0015-7e2a-08de1f6e1c2e",
      "conversationId": "0b3f0000-5d1e-0015-a1c4-08de1f6e1c2f",
      "sourceAddress": "sb://localhost/build-agent_AcmeApi_bus_abc?autodelete=300",
      "destinationAddress": "sb://localhost/submit-order",
      "messageType": [
        "urn:message:Acme.Orders:SubmitOrder"
      ],
      "message": {
        "orderId": "7f2b1a3c-0000-0000-0000-000000000007",
        "quantity": 7
      },
      "sentTime": "2026-12-10T10:00:00.0000000+00:00",
      "headers": {},
      "host": {
        "machineName": "build-agent",
        "processName": "Acme.Api",
        "processId": 4242,
        "assembly": "Acme.Api",
        "assemblyVersion": "1.0.0.0",
        "frameworkVersion": "6.0.0",
        "massTransitVersion": "7.3.1.0",
        "operatingSystemVersion": "Unix 15.0.0"
      }
    }
    """;

    // Older or custom-configured serializers may write PascalCase names.
    internal const string PascalBody = """
    {"MessageId":"0b3f0000-5d1e-0015-7e2a-08de1f6e1c30","MessageType":["urn:message:Acme.Orders:SubmitOrder"],"Message":{"OrderId":"7f2b1a3c-0000-0000-0000-000000000003","Quantity":2},"Host":{"MachineName":"build-agent","ProcessName":"Acme.Api"}}
    """;

    // UseXmlSerializer (MassTransit.Newtonsoft in v8+, built in for v7): the JSON envelope converted to XML under <envelope>.
    internal const string XmlBody = """
    <?xml version="1.0" encoding="utf-8"?><envelope><messageId>0b3f0000-5d1e-0015-7e2a-08de1f6e1c31</messageId><sourceAddress>sb://localhost/build-agent_AcmeApi_bus_abc</sourceAddress><destinationAddress>sb://localhost/submit-order</destinationAddress><messageType>urn:message:Acme.Orders:SubmitOrder</messageType><message><orderId>7f2b1a3c-0000-0000-0000-000000000004</orderId><quantity>4</quantity></message><headers /><host><machineName>build-agent</machineName><processName>Acme.Api</processName></host></envelope>
    """;

    // A Fault<SubmitOrder> as published to the MassTransit/Fault--Acme.Orders/SubmitOrder-- topic.
    internal const string FaultEventBody = """
    {"messageId":"0b3f0000-5d1e-0015-7e2a-08de1f6e1c32","messageType":["urn:message:MassTransit:Fault[[Acme.Orders:SubmitOrder]]","urn:message:MassTransit:Fault"],"message":{"faultId":"0b3f0000-5d1e-0015-7e2a-08de1f6e1c33","faultedMessageId":"0b3f0000-5d1e-0015-7e2a-08de1f6e1c2a","timestamp":"2026-12-10T10:00:01Z","exceptions":[{"exceptionType":"System.InvalidOperationException","message":"Out of stock"}],"host":{"machineName":"build-agent"},"message":{"orderId":"7f2b1a3c-0000-0000-0000-000000000001","quantity":3}},"headers":{}}
    """;

    private static MassTransitEnvelopeInfo Parse(string body, string? contentType)
    {
        Assert.True(MassTransitEnvelope.TryParse(BinaryData.FromString(body), contentType, out var info));
        return info!;
    }

    [Theory]
    [InlineData(V8Body, "application/vnd.masstransit+json", "\"quantity\": 3")]
    [InlineData(V9Body, "application/vnd.masstransit+json", "\"quantity\": 1")]
    [InlineData(V7Body, "application/vnd.masstransit+json", "\"quantity\": 7")]
    [InlineData(PascalBody, "application/vnd.masstransit+json", "\"Quantity\": 2")]
    [InlineData(V8Body, null, "\"quantity\": 3")]
    [InlineData(V7Body, "application/json; charset=utf-8", "\"quantity\": 7")]
    public void JsonEnvelope_AnyVersion_ParsesTypeAndInnerMessage(string body, string? contentType, string innerFragment)
    {
        var info = Parse(body, contentType);
        Assert.Equal(EnvelopeSyntax.Json, info.Syntax);
        Assert.Equal("urn:message:Acme.Orders:SubmitOrder", info.MessageTypes[0]);
        Assert.Equal("SubmitOrder", info.ShortType);
        Assert.Contains(innerFragment, info.InnerMessage);
        Assert.Contains("\n", info.Envelope); // pretty-printed
    }

    [Fact]
    public void JsonEnvelope_V9_KeepsEveryMessageType()
    {
        var info = Parse(V9Body, "application/vnd.masstransit+json");
        Assert.Equal(["urn:message:Acme.Orders:SubmitOrder", "urn:message:Acme.Orders:IOrderCommand"], info.MessageTypes);
    }

    [Fact]
    public void JsonEnvelope_FaultEvent_ShowsGenericType()
    {
        var info = Parse(FaultEventBody, "application/vnd.masstransit+json");
        Assert.Equal("Fault<SubmitOrder>", info.ShortType);
        Assert.Contains("Out of stock", info.InnerMessage);
    }

    [Fact]
    public void JsonEnvelope_DeclaredByContentType_WithoutMessageType()
    {
        var info = Parse("""{"messageId":"m1","message":{"a":1}}""", "application/vnd.masstransit+json");
        Assert.Empty(info.MessageTypes);
        Assert.Null(info.ShortType);
        Assert.Contains("\"a\": 1", info.InnerMessage);
    }

    [Fact]
    public void JsonEnvelope_SingleStringMessageType_IsTolerated()
    {
        var info = Parse("""{"messageType":"urn:message:Acme.Orders:SubmitOrder","message":{}}""", null);
        Assert.Equal("SubmitOrder", info.ShortType);
    }

    [Fact]
    public void XmlEnvelope_IsRecognised_AndPrettyPrinted()
    {
        var info = Parse(XmlBody, "application/vnd.masstransit+xml");
        Assert.Equal(EnvelopeSyntax.Xml, info.Syntax);
        Assert.Equal(["urn:message:Acme.Orders:SubmitOrder"], info.MessageTypes);
        Assert.Equal("SubmitOrder", info.ShortType);
        Assert.Contains("<quantity>4</quantity>", info.InnerMessage);
        Assert.StartsWith("<message>", info.InnerMessage);
        Assert.Contains("\n", info.Envelope);
    }

    [Fact]
    public void XmlEnvelope_DetectedByShape_WithoutContentType() =>
        Assert.Equal("SubmitOrder", Parse(XmlBody, null).ShortType);

    [Fact]
    public void RawXml_NotAnEnvelope() =>
        Assert.False(MassTransitEnvelope.TryParse(BinaryData.FromString("<order><id>1</id></order>"), "application/xml", out _));

    [Fact]
    public void Xml_WithDtd_IsRejectedSafely() =>
        Assert.False(MassTransitEnvelope.TryParse(BinaryData.FromString(
            """<?xml version="1.0"?><!DOCTYPE envelope [<!ENTITY x "boom">]><envelope><message>&x;</message></envelope>"""),
            "application/vnd.masstransit+xml", out _));

    [Theory]
    [InlineData("""{"orderId":1}""", "application/json")]                  // raw JSON serializer
    [InlineData("""{"message":"hello"}""", "application/json")]            // a plain message that happens to have "message"
    [InlineData("""[1,2,3]""", null)]
    [InlineData("""42""", null)]
    [InlineData("""{"messageType":["x"],"message":{}""", null)]           // truncated
    [InlineData("""{"message":1,"Message":2,"messageType":[]}""", null)]  // duplicate names that differ by case
    [InlineData("hello", "text/plain")]
    [InlineData("", null)]
    [InlineData("<not xml", "application/vnd.masstransit+xml")]
    public void ForeignBodies_AreNotEnvelopes_AndNeverThrow(string body, string? contentType) =>
        Assert.False(MassTransitEnvelope.TryParse(BinaryData.FromString(body), contentType, out _));

    [Fact]
    public void Binary_IsNotAnEnvelope() =>
        Assert.False(MassTransitEnvelope.TryParse(BinaryData.FromBytes([0x16, 0x00, 0x00, 0x00, 0xFF]), "application/vnd.masstransit+bson", out _));

    [Fact]
    public void DeeplyNestedJson_DoesNotThrow()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 5000)) + string.Concat(Enumerable.Repeat("]", 5000));
        Assert.False(MassTransitEnvelope.TryParse(BinaryData.FromString(deep), null, out _));
        Assert.False(MassTransitEnvelope.TryReadSummary(BinaryData.FromString(deep), null, out _, out _));
    }

    [Theory]
    [InlineData(V8Body, "SubmitOrder", "\"quantity\":3")]
    [InlineData(V7Body, "SubmitOrder", "\"quantity\": 7")]
    [InlineData(PascalBody, "SubmitOrder", "\"Quantity\":2")]
    [InlineData(FaultEventBody, "Fault<SubmitOrder>", "\"faultId\"")]
    public void TryReadSummary_ReadsTypeAndInnerSlice_WithoutBuildingADocument(string body, string type, string innerFragment)
    {
        Assert.True(MassTransitEnvelope.TryReadSummary(BinaryData.FromString(body), null, out var shortType, out var inner));
        Assert.Equal(type, shortType);
        var text = System.Text.Encoding.UTF8.GetString(inner.Span);
        Assert.StartsWith("{", text);
        Assert.EndsWith("}", text);
        Assert.Contains(innerFragment, text);
    }

    [Theory]
    [InlineData("""{"orderId":1}""", "application/json")]
    [InlineData("""{"message":"hello"}""", null)]
    [InlineData("hello", null)]
    [InlineData("", null)]
    [InlineData("""{"messageType":["x"],"message":{""", null)]
    public void TryReadSummary_ForeignBodies_False(string body, string? contentType) =>
        Assert.False(MassTransitEnvelope.TryReadSummary(BinaryData.FromString(body), contentType, out _, out _));

    [Theory]
    [InlineData("urn:message:Acme.Orders:SubmitOrder", "SubmitOrder")]
    [InlineData("urn:message:Acme.Orders:Outer+Inner", "Outer+Inner")]
    [InlineData("urn:message:MassTransit:Fault[[Acme.Orders:SubmitOrder]]", "Fault<SubmitOrder>")]
    [InlineData("urn:message:Acme:Pair[[Acme.Orders:A],[Acme.Orders:B]]", "Pair<A, B>")]
    [InlineData("SubmitOrder", "SubmitOrder")]
    [InlineData("", "")]
    public void ShortTypeName_FromMessageUrn(string urn, string expected) =>
        Assert.Equal(expected, MassTransitEnvelope.ShortTypeName(urn));

    [Fact]
    public void MessageTypeHeader_RawJson_UsesFirstOfSemicolonList()
    {
        var props = new Dictionary<string, object> { ["MT-MessageType"] = "urn:message:Acme.Orders:SubmitOrder;urn:message:Acme.Orders:IOrderCommand" };
        Assert.Equal("SubmitOrder", MassTransitEnvelope.ShortTypeFromHeaders(props));
        Assert.Equal("SubmitOrder", MassTransitEnvelope.ShortTypeFromHeaders(new Dictionary<string, object> { ["mt-messagetype"] = "urn:message:Acme.Orders:SubmitOrder" }));
        Assert.Null(MassTransitEnvelope.ShortTypeFromHeaders(new Dictionary<string, object>()));
    }

    [Theory]
    [InlineData("application/vnd.masstransit+bson", "MassTransit BSON envelope")]
    [InlineData("application/vnd.masstransit+aes", "MassTransit encrypted envelope")]
    [InlineData("application/vnd.masstransit.v2+aes", "MassTransit encrypted envelope")]
    [InlineData("application/vnd.masstransit+msgpack", "MassTransit MessagePack envelope")]
    [InlineData("application/vnd.masstransit+json", null)]
    [InlineData("application/json", null)]
    [InlineData(null, null)]
    public void OpaqueFormat_NamesBinaryMassTransitSerializers(string? contentType, string? expected) =>
        Assert.Equal(expected, MassTransitEnvelope.OpaqueFormat(contentType));

    [Fact]
    public void GetFault_ReadsEveryFaultHeader()
    {
        var ts = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
        var props = new Dictionary<string, object>
        {
            ["MT-Reason"] = "fault",
            ["MT-Fault-ExceptionType"] = "System.InvalidOperationException",
            ["MT-Fault-Message"] = "Out of stock",
            ["MT-Fault-StackTrace"] = "at Acme.Orders.SubmitOrderConsumer.Consume()",
            ["MT-Fault-InputAddress"] = "sb://localhost/submit-order",
            ["MT-Fault-Timestamp"] = ts.ToString("O"),
            ["MT-Fault-ConsumerType"] = "Acme.Orders.SubmitOrderConsumer",
            ["MT-Fault-MessageType"] = "Acme.Orders.SubmitOrder",
            ["MT-Fault-RetryCount"] = 3,
            ["MT-Host-MachineName"] = "build-agent",
            ["MT-Host-ProcessName"] = "Acme.Worker",
        };

        var fault = MassTransitEnvelope.GetFault(props);

        Assert.NotNull(fault);
        Assert.Equal("System.InvalidOperationException", fault.ExceptionType);
        Assert.Equal("Out of stock", fault.Message);
        Assert.Equal("at Acme.Orders.SubmitOrderConsumer.Consume()", fault.StackTrace);
        Assert.Equal("sb://localhost/submit-order", fault.InputAddress);
        Assert.Equal(ts, fault.Timestamp);
        Assert.Equal("Acme.Orders.SubmitOrderConsumer", fault.ConsumerType);
        Assert.Equal("Acme.Orders.SubmitOrder", fault.MessageType);
        Assert.Equal("3", fault.RetryCount);
        Assert.Equal("fault", fault.Reason);
        Assert.Equal("Acme.Worker on build-agent", fault.Host);
        Assert.False(fault.IsSkipped);
    }

    [Fact]
    public void GetFault_HeaderNamesAreCaseInsensitive()
    {
        var fault = MassTransitEnvelope.GetFault(new Dictionary<string, object>
        {
            ["mt-fault-exceptiontype"] = "System.TimeoutException",
            ["MT-FAULT-MESSAGE"] = "Too slow",
            ["Mt-Fault-InputAddress"] = "sb://localhost/submit-order",
        });
        Assert.NotNull(fault);
        Assert.Equal("System.TimeoutException", fault.ExceptionType);
        Assert.Equal("Too slow", fault.Message);
        Assert.Equal("sb://localhost/submit-order", fault.InputAddress);
    }

    [Fact]
    public void GetFault_V7_HasNoInputAddress_AndADateTimeTimestamp()
    {
        var fault = MassTransitEnvelope.GetFault(new Dictionary<string, object>
        {
            ["MT-Fault-ExceptionType"] = "System.InvalidOperationException",
            ["MT-Fault-Message"] = "Out of stock",
            ["MT-Fault-Timestamp"] = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc),
            ["MT-Reason"] = "fault",
        });
        Assert.NotNull(fault);
        Assert.Null(fault.InputAddress);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero), fault.Timestamp);
    }

    [Fact]
    public void GetFault_NativeDeadLetter_ByMassTransit()
    {
        // ConfigureDeadLetterQueueErrorTransport: the message is dead-lettered in place with these properties and no DeadLetterReason.
        var fault = MassTransitEnvelope.GetFault(new Dictionary<string, object>
        {
            ["MT-Reason"] = "fault",
            ["MT-Fault-ExceptionType"] = "InvalidOperationException",
            ["MT-Fault-Message"] = "Out of stock",
            ["MT-Fault-StackTrace"] = "at Acme.Orders.SubmitOrderConsumer.Consume()",
        });
        Assert.NotNull(fault);
        Assert.Equal("InvalidOperationException", fault.ExceptionType);
    }

    [Fact]
    public void GetFault_Skipped_ByReasonOnly()
    {
        var fault = MassTransitEnvelope.GetFault(new Dictionary<string, object> { ["MT-Reason"] = "dead-letter" });
        Assert.NotNull(fault);
        Assert.True(fault.IsSkipped);
        Assert.Null(fault.ExceptionType);
    }

    [Fact]
    public void GetFault_IgnoresUnparseableTimestamp()
    {
        var fault = MassTransitEnvelope.GetFault(new Dictionary<string, object> { ["MT-Fault-Message"] = "x", ["MT-Fault-Timestamp"] = "yesterday-ish" });
        Assert.NotNull(fault);
        Assert.Null(fault.Timestamp);
    }

    [Fact]
    public void GetFault_Null_WhenNoHeaders() =>
        Assert.Null(MassTransitEnvelope.GetFault(new Dictionary<string, object> { ["foo"] = "bar", ["MT-Host-MachineName"] = "build-agent" }));

    [Fact]
    public void HasFaultHeaders_IsCaseInsensitive()
    {
        Assert.True(MassTransitEnvelope.HasFaultHeaders(new Dictionary<string, object> { ["MT-Fault-ExceptionType"] = "E" }));
        Assert.True(MassTransitEnvelope.HasFaultHeaders(new Dictionary<string, object> { ["mt-fault-message"] = "boom" }));
        Assert.False(MassTransitEnvelope.HasFaultHeaders(new Dictionary<string, object> { ["MT-Host-MachineName"] = "build-agent" }));
    }

    [Theory]
    [InlineData("MassTransit/Fault--Acme.Orders/SubmitOrder--", true)]
    [InlineData("masstransit/fault--acme.orders/submitorder--", true)]
    [InlineData("MassTransit.Fault--Acme.Orders.SubmitOrder--", true)]
    [InlineData("MassTransit/Fault", true)]
    [InlineData("Acme.Orders/SubmitOrder", false)]
    [InlineData("order-accepted", false)]
    [InlineData("fault-tolerance", false)]
    public void IsFaultTopic_RecognisesMassTransitFaultTopics(string name, bool expected) =>
        Assert.Equal(expected, MassTransitEnvelope.IsFaultTopic(name));

    [Theory]
    [InlineData("MT-Fault-ExceptionType", true)]
    [InlineData("MT-Fault-Message", true)]
    [InlineData("MT-Fault-StackTrace", true)]
    [InlineData("MT-Fault-InputAddress", true)]
    [InlineData("mt-fault-retrycount", true)]
    [InlineData("MT-Reason", true)]
    [InlineData("MT-Fault-Address", false)] // routing, not fault detail
    [InlineData("mt-fault-address", false)]
    [InlineData("MT-MessageType", false)]
    [InlineData("MT-Host-MachineName", false)]
    [InlineData("tenant", false)]
    public void IsFaultDetailHeader_KeepsRoutingHeaders(string key, bool expected) =>
        Assert.Equal(expected, MassTransitEnvelope.IsFaultDetailHeader(key));

    [Fact]
    public void ResendCopy_DropsFaultDetails_KeepsFaultAddressAndOtherHeaders()
    {
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"), messageId: "m1",
            properties: new Dictionary<string, object>
            {
                ["MT-Fault-ExceptionType"] = "System.InvalidOperationException",
                ["MT-Fault-Message"] = "boom",
                ["MT-Reason"] = "fault",
                ["MT-Fault-Address"] = "queue:order-faults",
                ["MT-MessageType"] = "urn:message:Acme.Orders:SubmitOrder",
                ["tenant"] = "acme",
            });

        var copy = MessageActions.BuildResendCopy(received);

        Assert.Equal("m1", copy.MessageId);
        Assert.Equal(["MT-Fault-Address", "MT-MessageType", "tenant"], copy.ApplicationProperties.Keys.Order(StringComparer.Ordinal));
    }
}
