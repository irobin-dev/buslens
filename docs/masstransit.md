# MassTransit support

> **Setting up a MassTransit app with the emulator and BusLens?** Follow the
> [step-by-step guide](masstransit-guide.md). This page is the reference for what BusLens recognises.

BusLens works with any app that uses the Azure Service Bus emulator. MassTransit is optional, and BusLens does not
reference any MassTransit package. When BusLens sees MassTransit's conventions, from any version (v7, v8 or v9), it adds
extras: message type names, the inner message, fault details, and resend to the original queue.

## What BusLens recognises

| What | v7 | v8 | v9 | What BusLens does |
|---|---|---|---|---|
| JSON envelope `application/vnd.masstransit+json` | Newtonsoft, camelCase, indented, nulls omitted | System.Text.Json, camelCase, compact | Same as v8 | Shows the type (e.g. `SubmitOrder`, `Fault<SubmitOrder>`), the inner `message` and the whole envelope. Property names are matched without regard to case, so PascalCase envelopes work too. |
| Envelope with no or a different content type | ✓ | ✓ | ✓ | Detected by its shape: a JSON object with `messageType` and `message` |
| Raw JSON `application/json` (`UseRawJsonSerializer`) | ✓ | ✓ | ✓ | Shown as plain, formatted JSON. The type comes from the `MT-MessageType` header when present. |
| XML envelope `application/vnd.masstransit+xml` | Built in | `MassTransit.Newtonsoft` | `MassTransit.Newtonsoft` | Recognised (`<envelope>` with `<messageType>` and `<message>`) and indented. DTDs are refused. |
| Raw XML `application/xml` | ✓ | ✓ | ✓ | Indented as XML |
| BSON `+bson`, encrypted `+aes` and `.v2+aes`, MessagePack `+msgpack` | ✓ | ✓ | ✓ | Binary, so the body shows as "MassTransit BSON envelope, N bytes" (or encrypted, or MessagePack) |
| `MT-Fault-ExceptionType`, `-Message`, `-StackTrace`, `-Timestamp`, `-ConsumerType`, `-MessageType`, `-RetryCount` | ✓ | ✓ | ✓ | Shown on the red fault card. Header names are matched without regard to case. |
| `MT-Fault-InputAddress` | Not written | Added during v8 (not in 8.0.0) | ✓ | Resend goes to this address. Without it, the `_error`/`_skipped` suffix is removed from the queue name instead. |
| `MT-Reason` (`fault`, `dead-letter`) | ✓ | ✓ | ✓ | `dead-letter` marks skipped messages: no consumer took this message type |
| `MT-Host-MachineName`, `MT-Host-ProcessName` | ✓ | ✓ | ✓ | Shown as the host on the fault card |
| `<queue>_error` and `<queue>_skipped` queues | ✓ | ✓ | ✓ | Get a red tag and a per-message Resend |
| Native dead-lettering (`ConfigureDeadLetterQueueErrorTransport` / `ConfigureDeadLetterQueueDeadLetterTransport`) | n/a | ✓ | ✓ | The fault card reads the `MT-Fault-*` properties on the DLQ message. MassTransit sets no `DeadLetterReason`, so the list shows a "fault" badge. Resend goes back to the same queue, or to the subscription's topic. |
| Fault topics `MassTransit/Fault--Acme.Orders/SubmitOrder--` | ✓ | ✓ | ✓ | Dimmed in the tree (also matches `MassTransit.Fault--…` and, with no namespace, `Fault--…`) |

### Input addresses BusLens understands

`MT-Fault-InputAddress`, with or without query options such as `?autodelete=300`:

- `sb://host/submit-order` → queue `submit-order`
- `sb://host/order-accepted/Subscriptions/notification-sub` → topic `order-accepted`, which fans out to its subscriptions
- `sb://host/Acme.Orders/OrderAccepted/Subscriptions/sub` → topic `Acme.Orders/OrderAccepted` (topic names can contain `/`)
- `sb://host/order-accepted?type=topic`, `topic:order-accepted` → topic
- `queue:submit-order`, or a bare `submit-order` → queue

If the address is missing or unreadable, `submit-order_error` resends to `submit-order`.

### Message type names

MassTransit writes message types as URNs. BusLens shows the short name:

- `urn:message:Acme.Orders:SubmitOrder` → `SubmitOrder`
- `urn:message:MassTransit:Fault[[Acme.Orders:SubmitOrder]]` → `Fault<SubmitOrder>`

### Non-MassTransit apps

A message that is not a MassTransit envelope is shown as it is: its `Subject` is the type in the list, and the body is
formatted as JSON or XML when it parses, shown as text otherwise, or shown as a byte count. Dead-lettered messages show the
broker's `DeadLetterReason` and `DeadLetterErrorDescription`. Resend from a dead-letter queue goes back to the queue, or to
the subscription's topic.

## Performance

The message list reads only the top level of each JSON body, with `Utf8JsonReader`, to find `messageType` and the
`message` slice. It never builds a document per row. The full parse and pretty-printing happen only for the one message
open in the detail pane.

## Sources

- Header names. v9 (develop): [MessageHeaders.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/MassTransit.Abstractions/MessageHeaders.cs).
  v8: [8.0.0](https://github.com/MassTransit/MassTransit/blob/v8.0.0/src/MassTransit.Abstractions/MessageHeaders.cs) has no `MT-Fault-InputAddress`, [8.5.5](https://github.com/MassTransit/MassTransit/blob/v8.5.5/src/MassTransit.Abstractions/MessageHeaders.cs) has it.
  v7: [7.3.1](https://github.com/MassTransit/MassTransit/blob/v7.3.1/src/MassTransit/MessageHeaders.cs).
- Serializers and content types: [MassTransit serialization docs](https://masstransit.io/documentation/configuration/serialization);
  v7 envelope naming: [JsonMessageSerializer.cs (7.3.1)](https://github.com/MassTransit/MassTransit/blob/v7.3.1/src/MassTransit/Serialization/JsonMessageSerializer.cs) (`CamelCaseNamingStrategy`) and
  [XmlMessageSerializer.cs (7.3.1)](https://github.com/MassTransit/MassTransit/blob/v7.3.1/src/MassTransit/Serialization/XmlMessageSerializer.cs) (root `envelope`);
  v8+: [SystemTextJsonMessageSerializer.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/MassTransit/Serialization/SystemTextJsonMessageSerializer.cs) (`JsonNamingPolicy.CamelCase`).
- Raw serializers' `MT-MessageType` header: [RawMessageSerializer.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/MassTransit/Serialization/RawMessageSerializer.cs).
- Azure Service Bus transport: the [error transport](https://github.com/MassTransit/MassTransit/blob/develop/src/Transports/MassTransit.Azure.ServiceBus.Core/AzureServiceBusTransport/ServiceBusQueueErrorTransport.cs),
  the [dead-letter transport](https://github.com/MassTransit/MassTransit/blob/develop/src/Transports/MassTransit.Azure.ServiceBus.Core/AzureServiceBusTransport/ServiceBusQueueDeadLetterTransport.cs) (`MT-Reason`),
  [native dead-lettering](https://github.com/MassTransit/MassTransit/blob/develop/src/Transports/MassTransit.Azure.ServiceBus.Core/AzureServiceBusTransport/Contexts/ServiceBusMessageLockContext.cs) (properties only, no reason),
  [ExceptionUtil.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/MassTransit.Abstractions/Util/ExceptionUtil.cs),
  [ServiceBusEndpointAddress.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/Transports/MassTransit.Azure.ServiceBus.Core/ServiceBusEndpointAddress.cs) (address forms, `autodelete`, `type=topic`),
  [ServiceBusMessageNameFormatter.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/Transports/MassTransit.Azure.ServiceBus.Core/AzureServiceBusTransport/ServiceBusMessageNameFormatter.cs) with
  [DefaultMessageNameFormatter.cs](https://github.com/MassTransit/MassTransit/blob/develop/src/MassTransit/Transports/DefaultMessageNameFormatter.cs) (topic names such as `MassTransit/Fault--Ns/Type--`).
