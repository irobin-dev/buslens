namespace BusLens.Tests.Unit;

public class ResendTargetResolverTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Subs =
        new Dictionary<string, IReadOnlyList<string>>
        {
            ["order-accepted"] = ["notification-sub", "audit-sub"],
        };

    private static PeekedMessage Msg(Dictionary<string, object>? props = null) => new(
        1, "m1", null, null, null, DateTimeOffset.UtcNow, 1, null, TimeSpan.FromHours(1),
        null, null, null, props ?? new Dictionary<string, object>(), BinaryData.FromString("{}"), "Active");

    [Fact]
    public void DeadLetter_Queue_ToSameQueue()
    {
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "orders", null), SubQueueKind.DeadLetter, Msg(), Subs);
        Assert.Equal(new ResendTarget(EntityKind.Queue, "orders", []), t, ResendTargetComparer.Instance);
    }

    [Fact]
    public void DeadLetter_Subscription_ToTopic_WithFanOut()
    {
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Subscription, "notification-sub", "order-accepted"),
            SubQueueKind.DeadLetter, Msg(), Subs);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Topic, t.Kind);
        Assert.Equal("order-accepted", t.EntityName);
        Assert.Equal(["notification-sub", "audit-sub"], t.FanOutSubscriptions);
    }

    [Fact]
    public void Error_UsesInputAddressQueue()
    {
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "orders_error", null), SubQueueKind.Active,
            Msg(new() { ["MT-Fault-InputAddress"] = "sb://localhost/orders" }), Subs);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Queue, t.Kind);
        Assert.Equal("orders", t.EntityName);
        Assert.Empty(t.FanOutSubscriptions);
    }

    [Fact]
    public void Error_FromSubscriptionEndpoint_ToTopic()
    {
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "notification-sub_error", null), SubQueueKind.Active,
            Msg(new() { ["MT-Fault-InputAddress"] = "sb://localhost/order-accepted/Subscriptions/notification-sub" }), Subs);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Topic, t.Kind);
        Assert.Equal("order-accepted", t.EntityName);
        Assert.Equal(["notification-sub", "audit-sub"], t.FanOutSubscriptions);
    }

    [Fact]
    public void Skipped_StripsSuffix_WhenNoHeader()
    {
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "orders_skipped", null), SubQueueKind.Active, Msg(), Subs);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Queue, t.Kind);
        Assert.Equal("orders", t.EntityName);
    }

    private static ResendTarget? FromError(string errorQueue, string? inputAddress, string headerName = "MT-Fault-InputAddress") =>
        ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, errorQueue, null), SubQueueKind.Active,
            Msg(inputAddress is null ? null : new() { [headerName] = inputAddress }), Subs);

    [Theory]
    [InlineData("sb://localhost/submit-order")]                                // v8 / v9
    [InlineData("sb://localhost/submit-order?autodelete=300")]                 // query string options
    [InlineData("sb://localhost:5672/submit-order")]                           // with a port
    [InlineData("sb://localhost/submit-order/")]
    [InlineData("amqps://localhost/submit-order")]
    [InlineData("queue:submit-order")]                                         // short address form
    [InlineData("queue:submit-order?autodelete=300")]
    [InlineData("submit-order")]                                               // bare entity path
    [InlineData("sb://localhost/submit%2Dorder")]                              // escaped
    public void Error_InputAddressForms_ToQueue(string address)
    {
        var t = FromError("submit-order_error", address);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Queue, t.Kind);
        Assert.Equal("submit-order", t.EntityName);
    }

    [Theory]
    [InlineData("sb://localhost/order-accepted/Subscriptions/notification-sub")]
    [InlineData("sb://localhost/order-accepted/subscriptions/notification-sub?autodelete=300")]
    [InlineData("topic:order-accepted")]
    [InlineData("sb://localhost/order-accepted?type=topic")]
    public void Error_InputAddressForms_ToTopic(string address)
    {
        var t = FromError("notification-sub_error", address);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Topic, t.Kind);
        Assert.Equal("order-accepted", t.EntityName);
        Assert.Equal(["notification-sub", "audit-sub"], t.FanOutSubscriptions);
    }

    [Fact]
    public void Error_TopicNameWithSlashes_FromMessageNameFormatter()
    {
        var t = FromError("notification-sub_error", "sb://localhost/Acme.Orders/OrderAccepted/Subscriptions/notification-sub");
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Topic, t.Kind);
        Assert.Equal("Acme.Orders/OrderAccepted", t.EntityName);
        Assert.Empty(t.FanOutSubscriptions);
    }

    [Fact]
    public void Error_HeaderNameIsCaseInsensitive()
    {
        var t = FromError("submit-order_error", "sb://localhost/other-queue", headerName: "mt-fault-inputaddress");
        Assert.Equal("other-queue", t!.EntityName);
    }

    [Theory]
    [InlineData(null)]                    // MassTransit v7 and early v8 do not write MT-Fault-InputAddress
    [InlineData("")]
    [InlineData("not a :: uri at all")]
    [InlineData("sb://localhost/")]
    public void Error_WithoutUsableInputAddress_StripsSuffix(string? address)
    {
        var t = FromError("submit_order_error", address);
        Assert.NotNull(t);
        Assert.Equal(EntityKind.Queue, t.Kind);
        Assert.Equal("submit_order", t.EntityName);
    }

    [Theory]
    [InlineData("Submit-Order_Error", "Submit-Order")]
    [InlineData("SUBMIT-ORDER_SKIPPED", "SUBMIT-ORDER")]
    public void ErrorAndSkipped_SuffixIsCaseInsensitive(string queue, string expected) =>
        Assert.Equal(expected, FromError(queue, null)!.EntityName);

    [Fact]
    public void Skipped_WithDeadLetterReason_StripsSuffix()
    {
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "submit-order_skipped", null), SubQueueKind.Active,
            Msg(new() { ["MT-Reason"] = "dead-letter" }), Subs);
        Assert.Equal(new ResendTarget(EntityKind.Queue, "submit-order", []), t, ResendTargetComparer.Instance);
    }

    [Fact]
    public void NativeDeadLetter_FromMassTransit_BackToSameQueue()
    {
        // ConfigureDeadLetterQueueErrorTransport: no _error queue, the fault is in the queue's own DLQ.
        var t = ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "submit-order", null), SubQueueKind.DeadLetter,
            Msg(new() { ["MT-Reason"] = "fault", ["MT-Fault-ExceptionType"] = "InvalidOperationException" }), Subs);
        Assert.Equal(new ResendTarget(EntityKind.Queue, "submit-order", []), t, ResendTargetComparer.Instance);
    }

    [Fact]
    public void ActiveNormalQueue_NotResendable() =>
        Assert.Null(ResendTargetResolver.Resolve(new EntityRef(EntityKind.Queue, "orders", null), SubQueueKind.Active, Msg(), Subs));

    [Fact]
    public void ActiveSubscription_NotResendable() =>
        Assert.Null(ResendTargetResolver.Resolve(new EntityRef(EntityKind.Subscription, "notification-sub", "order-accepted"),
            SubQueueKind.Active, Msg(), Subs));

    [Fact]
    public void SubscriptionPath_IsTopicSlashSubscriptions()
    {
        Assert.Equal("order-accepted/Subscriptions/notification-sub",
            new EntityRef(EntityKind.Subscription, "notification-sub", "order-accepted").Path);
        Assert.Equal("orders", new EntityRef(EntityKind.Queue, "orders", null).Path);
    }

    private sealed class ResendTargetComparer : IEqualityComparer<ResendTarget?>
    {
        public static readonly ResendTargetComparer Instance = new();
        public bool Equals(ResendTarget? x, ResendTarget? y) =>
            x is not null && y is not null && x.Kind == y.Kind && x.EntityName == y.EntityName &&
            x.FanOutSubscriptions.SequenceEqual(y.FanOutSubscriptions);
        public int GetHashCode(ResendTarget? obj) => 0;
    }
}
