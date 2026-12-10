# Installing BusLens

BusLens is a local web UI for the Azure Service Bus **emulator**, shipped as one container image,
`ghcr.io/irobin-dev/buslens`. Every way to run it starts that image:

| You have | Use | Opens on |
| --- | --- | --- |
| An emulator you started yourself | the [container image](container-image.md) with Docker or Podman | the port you publish |
| Nothing yet | the [Compose sample](#docker-compose) (emulator + SQL + BusLens) | <http://localhost:5180> |
| An Aspire AppHost | the image through [`AddContainer`](container-image.md#aspire-with-the-image-only), or the [`BusLens.Hosting`](#aspire-nuget) package that does it in one line | <http://localhost:5180> |

The complete image reference is [container-image.md](container-image.md).

All of them work with Docker Desktop and with Podman (see [podman.md](podman.md)), on linux/amd64 and linux/arm64
(Apple silicon included).

> **Local only.** BusLens has no authentication and can resend and purge messages. It refuses connection strings
> without `UseDevelopmentEmulator=true`, answers only to local host names, and every example here publishes its
> port on `127.0.0.1`. Keep it that way: never publish it on `0.0.0.0` or expose it on a network.

## Aspire (NuGet)

The package is optional: it writes the `AddContainer` lines from
[container-image.md](container-image.md#aspire-with-the-image-only) for you.

```bash
dotnet add package BusLens.Hosting
```

Until the package is on NuGet.org, download `BusLens.Hosting.<version>.nupkg` from the
[GitHub release](https://github.com/irobin-dev/buslens/releases) into a folder and add it as a source:
`dotnet nuget add source ./packages --name buslens-local`.

In your AppHost:

```csharp
var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();
sb.AddServiceBusQueue("orders");

builder.AddBusLens("buslens", sb);
```

That runs `ghcr.io/irobin-dev/buslens:<package version>` next to the emulator, waits for the emulator, passes it
both connection strings, and adds a health check. Open it from the Aspire dashboard or at <http://localhost:5180>.
A complete AppHost is in [`samples/aspire`](../samples/aspire).

| Call | Effect |
| --- | --- |
| `AddBusLens("buslens", sb)` | container image, host port 5180 |
| `AddBusLens("buslens", sb, port: 5181)` | another fixed host port |
| `AddBusLens("buslens", sb, port: null)` | a random host port (handy for tests and parallel AppHosts) |
| `AddBusLens("buslens", sb, tag: "1.0.0")` | pin the image tag (default: the package version) |
| `AddBusLens("buslens", sb, image: "buslens")` | use a locally built image as-is (see [Building the image](#building-the-image)) |
| `.WithImageRegistry("mirror.example.com")` | pull `irobin-dev/buslens` through a registry mirror |
| `.WithEnvironment("BusLens__PageSize", "100")` | any [setting](#settings) |
| `AddBusLens<Projects.BusLens>("buslens", sb)` | run from source (when the BusLens project is in your solution) |

Both overloads throw if the Service Bus resource is not `RunAsEmulator()`.

How it connects: Aspire resolves the emulator's address for the resource that uses it. The BusLens container gets
the emulator's alias on the Aspire container network and its container ports (for example
`Endpoint=sb://sb.dev.internal:5672;...` and `:5300` for management); the from-source project gets `localhost`
and the emulator's mapped ports. Nothing is published beyond `localhost`.

## docker run

Start BusLens against an emulator that is already running. It needs two connection strings: the emulator's AMQP
endpoint (container port **5672**) and its management endpoint (container port **5300**).

If the emulator publishes 5672 and 5300 on your machine (as Microsoft's compose file does):

```bash
docker run --rm -p 127.0.0.1:5180:8080 \
  -e ConnectionStrings__messaging="Endpoint=sb://host.docker.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e ConnectionStrings__management="Endpoint=sb://host.docker.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

Then open <http://localhost:5180>.

- Use the emulator's **host** ports if they differ (an emulator started by Aspire uses random ones; see
  `docker ps`).
- On Linux with Docker Engine, add `--add-host=host.docker.internal:host-gateway`.
- On Podman, use `host.containers.internal` (see [podman.md](podman.md)).
- If BusLens and the emulator share a Docker network, skip the host: use `--network <that network>`,
  `sb://<emulator container name>:5672` and `:5300`.
- Always `-p 127.0.0.1:<port>:8080`, never `-p <port>:8080` (that publishes it on every interface).

The image runs as the non-root `app` user, listens on `0.0.0.0:8080` inside the container (that is what makes
`-p` work), and serves `/health` (`Healthy` when it is up). It has no shell tools, so for a container health check
use BusLens itself:

```bash
docker run ... --health-cmd "dotnet /app/BusLens.dll health" --health-interval 10s ghcr.io/irobin-dev/buslens:1.0.0
```

If something is missing or wrong, BusLens exits at once with code 2 and prints what to set, for example:

```text
BusLens can't start:
  - ConnectionStrings__messaging is not set (the emulator's AMQP endpoint, container port 5672).
  - ConnectionStrings__management is not set (the emulator's management endpoint, container port 5300).
...
```

## Docker Compose

[`samples/compose/compose.yaml`](../samples/compose/compose.yaml) runs everything: SQL Server, the Service Bus
emulator with [`Config.json`](../samples/compose/Config.json) (an `orders` queue, an `orders_error` queue and an
`events` topic with two subscriptions), and BusLens. It follows Microsoft's
[emulator installer](https://github.com/Azure/azure-service-bus-emulator-installer) setup.

```bash
cd samples/compose
docker compose up -d          # or: podman compose up -d
# open http://localhost:5180
docker compose down
```

Read the top of `compose.yaml` first: `ACCEPT_EULA: "Y"` means **you** accept the Service Bus emulator and
SQL Server licenses. Every port is published on `127.0.0.1` only. Your own apps on the same machine connect to
the emulator with `Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;`.

Variables: `BUSLENS_PORT` (default 5180), `BUSLENS_TAG` (default 1.0.0), `MSSQL_SA_PASSWORD` (the local SQL
container's password; it is never published). Edit `Config.json` and restart the emulator to change entities.
The SQL Server image is linux/amd64 only; Docker Desktop and Podman run it under emulation on Apple silicon.

## Settings

Connection strings (required):

| Environment variable | `appsettings.json` | Value |
| --- | --- | --- |
| `ConnectionStrings__messaging` | `ConnectionStrings:messaging` | emulator AMQP endpoint (container port 5672) |
| `ConnectionStrings__management` | `ConnectionStrings:management` | emulator management endpoint (container port 5300) |

Both have the form
`Endpoint=sb://HOST:PORT;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;`
and must contain `UseDevelopmentEmulator=true`.

Tuning (optional), in the `BusLens` section: environment variables `BusLens__<Name>`, or
`"BusLens": { "<Name>": ... }` in `appsettings.json`. Time spans use `hh:mm:ss`.

| Setting | Environment variable | Default | What it does |
| --- | --- | --- | --- |
| `RefreshInterval` | `BusLens__RefreshInterval` | `00:00:01` | How often counts refresh. Each tick reads only what can have changed. |
| `CatalogInterval` | `BusLens__CatalogInterval` | `00:00:01` | How often the list of queues, topics and subscriptions is re-read in the background. |
| `PageSize` | `BusLens__PageSize` | `50` | Messages per page in a queue or subscription. |
| `CountCap` | `BusLens__CountCap` | `5000` | Most messages BusLens reads from one queue or sub-queue to count or search it. Above it the count shows as `5000+`. |
| `PeekBudgetPerSecond` | `BusLens__PeekBudgetPerSecond` | `40` | Messages BusLens may peek per second, sustained. Keeps it under the emulator's throttle so it never slows your app down. Lower it if your app sees throttling. |
| `PeekBurst` | `BusLens__PeekBurst` | `300` | Messages it may peek at once after a quiet spell. |
| `ClickReserve` | `BusLens__ClickReserve` | `150` | Part of the burst kept for clicks (opening a queue, "Load more"), so they stay instant while a search runs. |
| `BackgroundReserve` | `BusLens__BackgroundReserve` | `250` | Part of the burst background counting leaves alone; it runs on the refill. |
| `RescanInterval` | `BusLens__RescanInterval` | `00:00:05` | How often a sub-queue is re-checked for messages removed from its middle. |

`ClickReserve` and `BackgroundReserve` must each be less than `PeekBurst`, and every number and interval must be greater
than 0 (the reserves may be 0). BusLens checks this at startup and exits with a message naming the setting to change. See
[limits.md](limits.md#tuning).

Hosting (optional):

| Environment variable | Default | What it does |
| --- | --- | --- |
| `AllowedHosts` | `localhost;*.localhost;127.0.0.1;[::1]` | Host names BusLens answers to (others get 400). Add a name if you reach it some other way, e.g. `localhost;my-devbox`. |
| `ASPNETCORE_HTTP_PORTS` | `8080` (image) | Port inside the container. Leave it unless you also change the `-p` mapping. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset | Send traces, metrics and logs over OTLP (Aspire sets this for you). |

## Building the image

The image is built by the .NET SDK, without a Dockerfile:

```bash
dotnet publish src/BusLens -c Release -t:PublishContainer
```

This builds `buslens:1.0.0` and `buslens:latest` for linux/amd64 and linux/arm64 into the local Docker. Loading a
multi-arch image needs Docker's containerd image store (the default in current Docker Desktop). If yours does not
have it, or for Podman, build for your machine only:

```bash
dotnet publish src/BusLens -c Release -t:PublishContainer -p:ContainerRuntimeIdentifier=linux-arm64   # or linux-x64
```

Use it from Aspire with `AddBusLens("buslens", sb, image: "buslens")`, or with `docker run ... buslens:1.0.0`.

The release pushes the multi-arch image to GitHub Container Registry:

```bash
dotnet publish src/BusLens -c Release -t:PublishContainer \
  -p:ContainerRegistry=ghcr.io -p:ContainerRepository=irobin-dev/buslens
```

(after `docker login ghcr.io`), and packs the integration with `dotnet pack src/BusLens.Hosting -c Release`.
