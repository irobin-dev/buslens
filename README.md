# BusLens

[![CI](https://github.com/irobin-dev/buslens/actions/workflows/ci.yml/badge.svg)](https://github.com/irobin-dev/buslens/actions/workflows/ci.yml)
[![Image](https://img.shields.io/badge/image-ghcr.io%2Firobin--dev%2Fbuslens-2496ED?logo=docker&logoColor=white)](https://github.com/irobin-dev/buslens/pkgs/container/buslens)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**A fast, local browser for the Azure Service Bus emulator.**

See every queue, topic, subscription and dead-letter queue on your emulator with live message counts. Peek, search,
resend and purge from a browser tab, without slowing down the app you are testing.

BusLens works with any app that talks to the emulator: MassTransit of any version, NServiceBus, or the plain
`Azure.Messaging.ServiceBus` SDK. Messages it doesn't recognise are shown as plain messages, and nothing is
MassTransit-only except the extra envelope and fault views.

- **One container image:** `ghcr.io/irobin-dev/buslens:1.0.0`, for Intel and ARM, on Docker or Podman. That's all
  you need, for any app in any language.
- **Aspire too:** run the same image from your AppHost, or use the optional `BusLens.Hosting` package to do it in one line.
- **Local only:** it refuses to connect to anything but the emulator.

**Using MassTransit?** Follow the [step-by-step guide](docs/masstransit-guide.md): three small changes to your app,
none of them for BusLens.

**See it working:** [buslens-samples](https://github.com/irobin-dev/buslens-samples) is a complete Aspire app
(MassTransit v8 and v9, the plain Azure SDK, RabbitMQ) that sends real traffic through the emulator and runs BusLens
from its image. New to queues, topics and subscriptions? Its
[animated walkthrough](https://irobin-dev.github.io/buslens-samples/) shows one order travelling through the system,
retries and error queues included, and which BusLens screen to watch for each step.

## Quick start

BusLens is a container image. Run it with Docker or Podman next to the
[Service Bus emulator](https://learn.microsoft.com/azure/service-bus-messaging/test-locally-with-service-bus-emulator).
The full reference (every setting, networks, compose, Aspire, troubleshooting) is
**[docs/container-image.md](docs/container-image.md)**.

### Docker

With the emulator's AMQP port published on `5672` and its management port on `5300`:

```bash
docker run --rm -p 127.0.0.1:5180:8080 \
  -e "ConnectionStrings__messaging=Endpoint=sb://host.docker.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e "ConnectionStrings__management=Endpoint=sb://host.docker.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

Open <http://localhost:5180>.

### Podman

The same image; Podman calls your machine `host.containers.internal`:

```bash
podman run --rm -p 127.0.0.1:5180:8080 \
  -e "ConnectionStrings__messaging=Endpoint=sb://host.containers.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e "ConnectionStrings__management=Endpoint=sb://host.containers.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

Podman details, including the emulator on Apple silicon: [docs/podman.md](docs/podman.md).

### No emulator yet? Compose starts both

[samples/compose/compose.yaml](samples/compose/compose.yaml) runs the emulator, its SQL Server and BusLens:

```bash
docker compose -f samples/compose/compose.yaml up     # or: podman compose -f samples/compose/compose.yaml up
```

### Aspire

Run the image from your AppHost with `AddContainer`. Aspire passes the emulator's addresses and starts BusLens once the
emulator is ready; the dozen lines are in
[docs/container-image.md](docs/container-image.md#aspire-with-the-image-only), and
[buslens-samples](https://github.com/irobin-dev/buslens-samples) uses exactly them.

Or let the optional `BusLens.Hosting` package write those lines for you:

```csharp
var sb = builder.AddAzureServiceBus("messaging").RunAsEmulator();
builder.AddBusLens("buslens", sb);   // runs ghcr.io/irobin-dev/buslens, same version as the package
```

The package is attached to each [GitHub release](https://github.com/irobin-dev/buslens/releases); see
[docs/install.md](docs/install.md#aspire-nuget) for options.

### The two settings

| Variable | Points at |
| --- | --- |
| `ConnectionStrings__messaging` | the emulator's AMQP endpoint (`5672` inside its container) |
| `ConnectionStrings__management` | the emulator's management endpoint (`5300` inside its container) |

Both must contain `UseDevelopmentEmulator=true`. Inside the container BusLens listens on `8080`; always publish it on
`127.0.0.1`.

## Features

- **Everything in one tree:** queues, topics and their subscriptions, each with its dead-letter queue. MassTransit
  `_error` and `_skipped` queues are marked as such.
- **Live counts:** active and dead-letter counts refresh every second. Pause them with the Live switch.
- **Fast browsing:** the newest messages come first, 50 per page, with **Load more** for older ones. Opening a queue with
  thousands of messages reads about one page, not the whole queue.
- **Message detail:** body (pretty-printed JSON with a copy button), system properties and application properties.
  Dead-letter reason and description are shown on the row.
- **Search everything:** case-insensitive text search over message ID, correlation ID, subject, body and application
  properties in every queue and subscription, active and dead-letter. Results stream in as they are found.
- **Resend:** move dead-lettered messages back where they came from. A queue's DLQ goes to the queue. A subscription's
  DLQ goes to its topic, and BusLens warns you which subscriptions will get a copy. A MassTransit `_error` or `_skipped`
  message goes to the queue in its `MT-Fault-InputAddress` header, or to the queue named without the suffix. Resends
  keep the message ID, body and properties, minus MassTransit's fault details (the `MT-Fault-*` exception headers and
  `MT-Reason`).
- **Delete and purge:** delete chosen dead-lettered or `_error` messages, or purge a whole queue, subscription or DLQ.
  Every destructive action asks first.
- **Send and clone:** send a new message to a queue or topic, or clone an existing one as a starting point.
- **MassTransit aware, not MassTransit bound:** messages in MassTransit's JSON or XML envelope get an Envelope tab and
  show the message type in the list; `MT-Fault-*` headers are shown as a readable fault panel. The envelope is detected
  from the content type or the body's shape, not from a MassTransit version (v7, v8 and v9 all work). See [docs/masstransit.md](docs/masstransit.md).
- **Shareable links:** the address bar always holds the current entity, message or search, so a link opens the same view.
- **Keyboard friendly:** Enter opens the focused row, Esc clears the search and closes dialogs, and Left/Right fold
  topics.
- **Dark mode:** one click on the light/dark switch in the header.
- **Read-only by default:** browsing and searching only peek. They don't lock or receive messages, and delivery counts
  don't change.

## Why it is fast, and why your app stays fast

The emulator throttles the **whole namespace** when any client peeks more than about 100 messages a second, or about
1,000 in one burst. Every client then gets `ServiceBusy` for about 10 seconds, including the app you are testing. A
naive browser that re-reads every queue each second trips this within seconds.

BusLens avoids this:

- **One peek budget.** A token bucket holds everything BusLens reads to 40 messages a second, with a burst of 300.
  Counting, browsing and search all share it.
- **Clicks come first.** Part of the burst is kept for what you are waiting on. Search leaves 150 tokens, so opening a
  queue or loading more stays instant during a big search. Background counting leaves 250, so it never delays a click
  or a search.
- **Incremental counts.** The emulator's own message counts are always 0, so BusLens counts by peeking, but only what
  can have changed. An idle queue costs one message per second. It checks the first message for removals at the front,
  reads only new arrivals at the end, and slowly re-checks the middle.
- **Paging without reading everything.** To show the newest page, BusLens finds the end of the queue with single-message
  probes, then reads backwards in growing windows.
- **Nothing for nobody.** Closing or reloading a tab cancels its search at once.
- **One connection.** The emulator allows about 10 connections, so BusLens uses a single AMQP connection and reuses its
  peek links.

The limits can be tuned. See [docs/limits.md](docs/limits.md#tuning), and [docs/architecture.md](docs/architecture.md)
for how it works.

## Limits

- Session-enabled queues and subscriptions are listed but can't be browsed, counted or searched.
- Counts stop at 5,000 per queue and show as `5,000+`.
- The emulator expires messages after 1 hour by default, so old test messages disappear on their own.

Details and the rest: [docs/limits.md](docs/limits.md).

## Security

BusLens is a **local development tool**.

- It has **no authentication**. Anyone who can reach its port can read, resend, delete and purge messages.
- It **refuses to start** unless both connection strings contain `UseDevelopmentEmulator=true`. It can't be pointed at
  a real Azure Service Bus namespace.
- It answers only to local host names (`localhost`, `*.localhost`, `127.0.0.1`, `[::1]`) and returns HTTP 400 for any
  other `Host` header, so a web page can't reach it through DNS rebinding. Set `AllowedHosts` to change the list.
- Bind it to your machine only: `-p 127.0.0.1:5180:8080`, as in the examples above. Don't expose it on a network.

Report vulnerabilities as described in [SECURITY.md](SECURITY.md).

## Requirements

- **Container image:** any recent Docker Desktop, Docker Engine or Podman. Nothing else.
- **Aspire:** an Aspire 17 AppHost on .NET 10, with or without the optional `BusLens.Hosting` package.
- The Azure Service Bus emulator. BusLens is tested with `mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1`.

## Contributing

Contributions are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) covers building, running locally and the tests. Changes are
listed in [CHANGELOG.md](CHANGELOG.md).

## License and trademarks

[MIT](LICENSE) © 2026 irobin-dev.

BusLens is an independent project. It is not affiliated with, endorsed by or sponsored by Microsoft. "Azure" and "Azure
Service Bus" are trademarks of Microsoft Corporation. BusLens is not related to the Service Bus Explorer tool.
