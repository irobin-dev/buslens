# BusLens.Hosting

Aspire integration for **BusLens**, a fast, local-only web UI for the
[Azure Service Bus emulator](https://learn.microsoft.com/azure/service-bus-messaging/overview-emulator):
browse queues, topics, subscriptions and dead-letter queues; peek, search, resend and purge messages.
It works with any Service Bus client or framework, and also understands MassTransit's conventions
(`_error` / `_skipped` queues, fault details) without depending on MassTransit.

## Use

```bash
dotnet add package BusLens.Hosting
```

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();
sb.AddServiceBusQueue("orders");

builder.AddBusLens("buslens", sb);   // http://localhost:5180

builder.Build().Run();
```

`AddBusLens` runs the `ghcr.io/irobin-dev/buslens` container, tagged with this package's version, next to the
emulator. It waits for the emulator, connects to it over the Aspire container network, and has a health check, so
it shows up in the dashboard like any other resource. It works with Docker Desktop and with Podman
(`ASPIRE_CONTAINER_RUNTIME=podman`).

## Options

```csharp
builder.AddBusLens("buslens", sb, port: 5181);       // another fixed host port
builder.AddBusLens("buslens", sb, port: null);       // a random port
builder.AddBusLens("buslens", sb, tag: "1.0.0");     // pin the image tag

// It returns a normal container resource, so Aspire's own methods work too:
builder.AddBusLens("buslens", sb)
    .WithImageRegistry("my-mirror.example.com")      // pull through a mirror
    .WithEnvironment("BusLens__PeekBudgetPerSecond", "20");

// A locally built image (dotnet publish src/BusLens -t:PublishContainer gives buslens:1.0.0):
builder.AddBusLens("buslens", sb, image: "buslens");
```

Working on BusLens itself? Run it from source instead: `builder.AddBusLens<Projects.BusLens>("buslens", sb)`.

## Local only

BusLens has no authentication and can resend and purge messages, so it is built to stay on your machine:

- `AddBusLens` throws unless the Service Bus resource calls `RunAsEmulator()`.
- BusLens refuses any connection string without `UseDevelopmentEmulator=true`.
- Aspire publishes its port on `localhost` only, and BusLens answers only to local host names.

## More

- Install guide (NuGet, `docker run`, Docker Compose, every setting): <https://github.com/irobin-dev/buslens/blob/main/docs/install.md>
- Podman: <https://github.com/irobin-dev/buslens/blob/main/docs/podman.md>
- Source and issues: <https://github.com/irobin-dev/buslens> (MIT)
