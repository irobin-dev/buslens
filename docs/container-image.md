# The BusLens container image

**The image is BusLens.** Everything else (the Aspire package, the compose file) is a way to start it. With Docker or
Podman you can run BusLens next to the Service Bus emulator for any app in any language, with nothing else to install.

```text
ghcr.io/irobin-dev/buslens:1.0.0
```

| | |
| --- | --- |
| Registry | GitHub Container Registry, public: no login needed |
| Tags | `1.0.0` (pin this) and `latest` |
| Platforms | `linux/amd64` and `linux/arm64` (Apple silicon runs it natively) |
| Port | `8080` inside the container |
| User | `app` (non-root) |
| Health | `GET /health` returns `Healthy` |
| Needs | A running Service Bus emulator, and the two settings below |
| Works with | Docker Desktop, Docker Engine, Podman (rootless included) |

A complete example app that runs BusLens this way is in
[buslens-samples](https://github.com/irobin-dev/buslens-samples).

## Settings

BusLens needs two connection strings, both pointing at the emulator:

| Environment variable | Points at | Emulator port inside its container |
| --- | --- | --- |
| `ConnectionStrings__messaging` | the AMQP endpoint (browsing, sending, resending) | `5672` |
| `ConnectionStrings__management` | the management endpoint (listing queues, topics and subscriptions) | `5300` |

Both use the emulator's fixed key and must say `UseDevelopmentEmulator=true`:

```text
Endpoint=sb://<host>:<port>;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;
```

`<host>` is how the BusLens container reaches the emulator:

| Where the emulator runs | `<host>` | `<port>` |
| --- | --- | --- |
| On your machine, published ports (Docker Desktop) | `host.docker.internal` | the published ports (often `5672` and `5300`) |
| On your machine, published ports (Podman) | `host.containers.internal` | the published ports |
| On your machine, published ports (Docker Engine on Linux) | `host.docker.internal`, with `--add-host=host.docker.internal:host-gateway` | the published ports |
| In a container on the same network as BusLens | the emulator's container or service name | `5672` and `5300` |

Optional tuning settings (`BusLens__PageSize`, `BusLens__PeekBudgetPerSecond` and others) are listed in
[install.md](install.md#settings).

If a setting is missing or wrong, BusLens exits at once with code 2 and prints what to set.

## Docker

```bash
docker run --rm --name buslens -p 127.0.0.1:5180:8080 \
  -e "ConnectionStrings__messaging=Endpoint=sb://host.docker.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e "ConnectionStrings__management=Endpoint=sb://host.docker.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

Open <http://localhost:5180>.

## Podman

The same image and the same command, with Podman's name for your machine:

```bash
podman run --rm --name buslens -p 127.0.0.1:5180:8080 \
  -e "ConnectionStrings__messaging=Endpoint=sb://host.containers.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e "ConnectionStrings__management=Endpoint=sb://host.containers.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

BusLens itself needs nothing special on Podman. The emulator does: it needs SQL Server, whose image is
`linux/amd64` only, so on Apple silicon the Podman machine needs Rosetta. See [podman.md](podman.md).

## On the same network as the emulator

When the emulator runs in a container, put BusLens on its network and use the emulator's name and container ports:

```bash
docker network create sb
# start the emulator (and its SQL Server) on the "sb" network, named "emulator", then:
docker run --rm --network sb -p 127.0.0.1:5180:8080 \
  -e "ConnectionStrings__messaging=Endpoint=sb://emulator:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e "ConnectionStrings__management=Endpoint=sb://emulator:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

Replace `docker` with `podman` for Podman.

## Compose: the emulator and BusLens together

[samples/compose/compose.yaml](../samples/compose/compose.yaml) starts the emulator, its SQL Server and BusLens:

```bash
docker compose -f samples/compose/compose.yaml up -d     # or: podman compose -f samples/compose/compose.yaml up -d
```

The BusLens part of it is all you need to add to a compose file of your own:

```yaml
services:
  buslens:
    image: ghcr.io/irobin-dev/buslens:1.0.0
    ports:
      - "127.0.0.1:5180:8080"
    environment:
      ConnectionStrings__messaging: "Endpoint=sb://emulator:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
      ConnectionStrings__management: "Endpoint=sb://emulator:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
    depends_on:
      - emulator
```

## Aspire, with the image only

In an Aspire app host, `AddContainer` runs the image next to the emulator Aspire starts. Aspire works out the
container-to-container addresses, on Docker and on Podman (`ASPIRE_CONTAINER_RUNTIME=podman`). No package is needed:

```csharp
var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();

var messaging = new EndpointReference(sb.Resource, "emulator");        // AMQP
var management = new EndpointReference(sb.Resource, "emulatorhealth"); // management, port 5300

builder.AddContainer("buslens", "irobin-dev/buslens", "1.0.0")
    .WithImageRegistry("ghcr.io")
    .WithHttpEndpoint(port: 5180, targetPort: 8080, name: "http")
    .WithEnvironment("ConnectionStrings__messaging", EmulatorConnectionString(messaging))
    .WithEnvironment("ConnectionStrings__management", EmulatorConnectionString(management))
    .WaitFor(sb)
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", u => u.DisplayText = "BusLens");

static ReferenceExpression EmulatorConnectionString(EndpointReference endpoint) => ReferenceExpression.Create(
    $"Endpoint=sb://{endpoint.Property(EndpointProperty.Host)}:{endpoint.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;");
```

This is exactly what [buslens-samples](https://github.com/irobin-dev/buslens-samples) does
(`src/BusLensSample.AppHost/AppHost.cs`).

The `BusLens.Hosting` package wraps the same lines into `builder.AddBusLens("buslens", sb)`, and also checks that the
Service Bus resource runs as the emulator. See [install.md](install.md#aspire-nuget).

## Keep it local

BusLens has no login and can resend, delete and purge messages. Publish its port on `127.0.0.1` only, as every
example here does. Never `-p 5180:8080` (that is every network interface) and never put it on a shared network.
BusLens also refuses any connection string without `UseDevelopmentEmulator=true`, so it can't be pointed at a real
Azure namespace.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| Exits with code 2 straight away | A connection string is missing, isn't the emulator, or a tuning setting is out of range. The message names it. |
| Page loads, but no queues and a "Can't reach the Service Bus emulator" banner | `<host>` or `<port>` is wrong for where the emulator runs. Use the table under [Settings](#settings). |
| `host.docker.internal` doesn't resolve on Linux | Add `--add-host=host.docker.internal:host-gateway`, or put BusLens on the emulator's network. |
| Queues appear, but counts or search are slow while your app is busy | Expected under heavy load: BusLens stays under the emulator's throttle so your app keeps priority. See [limits.md](limits.md). |
| Emulator (not BusLens) stops with "SQL Health Check failed" on Podman | SQL Server needs Rosetta on Apple silicon. See [podman.md](podman.md). |
