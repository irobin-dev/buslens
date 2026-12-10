# Step by step: BusLens with a MassTransit app

This guide takes a .NET app that uses MassTransit on Azure Service Bus and runs it on the local **Service Bus emulator**
with **BusLens** beside it, so you can see every queue, topic, subscription and failed message.

- BusLens needs **no changes to your app**. It shows whatever exists in the emulator.
- Your app needs **three small changes** so MassTransit can create its queues and topics on the emulator (steps 4 and 5).

Every step comes from [buslens-samples](https://github.com/irobin-dev/buslens-samples), where it is built and tested on
every commit. Works with MassTransit v8 and v9 (v7 apps show in BusLens too).

## Before you start

You need:

- the .NET 10 SDK and an Aspire 17 app host (or see [Without Aspire](#without-aspire) at the end);
- Docker Desktop or Podman, running;
- in your service project: the `MassTransit.Azure.ServiceBus.Core` package (you probably have it already).

The examples call your Service Bus resource `sb` and your service `orders-service`. Use your own names.

## Step 1: Run the emulator from your app host

In the app host's `Program.cs` (or `AppHost.cs`):

```csharp
var sb = builder.AddAzureServiceBus("sb")
    .RunAsEmulator(e => adminEndpoint = e.GetEndpoint("emulatorhealth"));
```

Declare `EndpointReference? adminEndpoint = null;` above it. Step 2 uses it.

Aspire now starts the emulator (and the SQL Server it needs) in Docker or Podman.

## Step 2: Give your service both connection strings

MassTransit needs two connections to the emulator: one to send and receive messages, and one to **create** queues and
topics (the emulator's management port, 5300). Aspire 17 only provides the first, so add the second yourself:

```csharp
var sbAdmin = builder.AddConnectionString("sb-admin", ReferenceExpression.Create(
    $"Endpoint=sb://{adminEndpoint!.Property(EndpointProperty.Host)}:{adminEndpoint.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"));

builder.AddProject<Projects.OrdersService>("orders-service")
    .WithReference(sb)
    .WithReference(sbAdmin)
    .WaitFor(sb);
```

Your service now gets two connection strings: `sb` and `sb-admin`.

## Step 3: Add BusLens

Still in the app host. BusLens runs from its container image:

```csharp
builder.AddContainer("buslens", "irobin-dev/buslens", "1.0.0")
    .WithImageRegistry("ghcr.io")
    .WithHttpEndpoint(port: 5180, targetPort: 8080, name: "http")
    .WithEnvironment("ConnectionStrings__messaging", EmulatorConnectionString(new EndpointReference(sb.Resource, "emulator")))
    .WithEnvironment("ConnectionStrings__management", EmulatorConnectionString(new EndpointReference(sb.Resource, "emulatorhealth")))
    .WaitFor(sb)
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", u => u.DisplayText = "BusLens");
```

Add this helper once, at the end of the file:

```csharp
static ReferenceExpression EmulatorConnectionString(EndpointReference endpoint) => ReferenceExpression.Create(
    $"Endpoint=sb://{endpoint.Property(EndpointProperty.Host)}:{endpoint.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;");
```

If you use the optional `BusLens.Hosting` package, all of step 3 is one line: `builder.AddBusLens("buslens", sb);`.

## Step 4: Point MassTransit at the emulator with both clients

In your service, where you configure MassTransit, use the `Host` overload that takes both clients:

```csharp
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using MassTransit;

builder.Services.AddMassTransit(x =>
{
    x.AddConsumers(typeof(Program).Assembly);

    x.UsingAzureServiceBus((context, cfg) =>
    {
        var messaging = builder.Configuration.GetConnectionString("sb")!;
        var management = builder.Configuration.GetConnectionString("sb-admin")!;
        var host = ServiceBusConnectionStringProperties.Parse(messaging).Endpoint.Host;

        cfg.Host(new Uri($"sb://{host}/"),
                 new ServiceBusClient(messaging),
                 new ServiceBusAdministrationClient(management));

        cfg.ConfigureEndpoints(context);
    });
});
```

Why: with only one connection string MassTransit can't create its queues and topics on the emulator, and may try to
reach Azure on port 443.

Your usual topology works as it is: `ConfigureEndpoints`, published events (topic, subscription, forwarded queue) and
sent commands all work on the emulator. Tested with MassTransit 8.5.12.

## Step 5: Cap message lifetime at 1 hour (emulator only)

MassTransit creates queues and topics with a 366-day message lifetime. **The emulator rejects anything over 1 hour.**
Add this next to step 4, inside `UsingAzureServiceBus`:

```csharp
if (messaging.Contains("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase))
{
    MassTransit.AzureServiceBusTransport.Defaults.DefaultMessageTimeToLive = TimeSpan.FromHours(1);
    MassTransit.AzureServiceBusTransport.Defaults.BasicMessageTimeToLive = TimeSpan.FromHours(1);
}
```

The `if` keeps your real Azure settings untouched. **Don't skip this step.** Without it everything seems to work
until a message fails: then MassTransit can't create the `_error` queue or the `Fault<T>` topic, logs nothing above
Debug, and the failed message ends up in the dead-letter queue after 12 attempts instead.

## Step 6: Run it and look

```bash
dotnet run --project YourApp.AppHost
```

With Podman instead of Docker: `ASPIRE_CONTAINER_RUNTIME=podman dotnet run --project YourApp.AppHost`.

Open <http://localhost:5180>, or click **BusLens** in the Aspire dashboard. Send a message through your app and watch:

- your queues and topics appear as MassTransit creates them;
- counts change live;
- click a message to see its MassTransit message type and payload.

## Step 7: Check failures end up where you expect

Make one consumer throw on purpose (or send it a message it rejects). Then, in BusLens:

1. A `<your-queue>_error` queue appears, marked as an error queue.
2. Open the failed message: you see the exception, its stack trace and the queue it came from.
3. Fix the consumer, then press **Resend**. The message goes back to its original queue and is processed again.

If you see this, your app and the emulator are set up correctly.

## Without Aspire

If you start the emulator yourself (for example with [compose](../samples/compose/compose.yaml)):

1. Your service gets the two connection strings from configuration, pointing at the emulator's published ports:
   - `ConnectionStrings:sb` = `Endpoint=sb://localhost:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;`
   - `ConnectionStrings:sb-admin` = the same with port `5300`.
2. Do steps 4 and 5 as above.
3. Run BusLens from its image with `docker run` or `podman run`: see [container-image.md](container-image.md).

## Troubleshooting

| What you see | Why | Fix |
| --- | --- | --- |
| No `_error` queue; failed messages land in the dead-letter queue after many attempts | The emulator rejected MassTransit's 366-day lifetime | Step 5 |
| MassTransit tries to connect on port 443, or can't create entities | It has no management client | Steps 2 and 4 |
| Queues created by MassTransit are gone after restarting the emulator | The emulator keeps only the entities declared in Aspire or its `Config.json` | Normal. MassTransit creates them again when it next needs them. Declare the important ones with `sb.AddServiceBusQueue(...)` / `AddServiceBusTopic(...)` to keep them. |
| Messages disappear after an hour | The emulator's 1-hour message lifetime | Normal on the emulator |
| On a brand-new emulator, the very first event isn't consumed | MassTransit had only just created the subscription, and the emulator takes a few seconds before a new subscription receives | Happens once, before the subscription exists. Wait a few seconds after start-up before publishing in tests, or declare the topic and subscription in the app host (`sb.AddServiceBusTopic(...).AddServiceBusSubscription(...)`) so they exist before your app starts. |
| BusLens shows a "Can't reach the Service Bus emulator" banner | BusLens's connection strings point at the wrong place | See [container-image.md](container-image.md#settings) |

## More

- [masstransit.md](masstransit.md): exactly what BusLens recognises in MassTransit messages, per version.
- [buslens-samples](https://github.com/irobin-dev/buslens-samples): a complete working app with all of the above, and
  [its findings](https://github.com/irobin-dev/buslens-samples/blob/main/docs/FINDINGS.md) on running MassTransit on the
  emulator.
- [Animated walkthrough](https://irobin-dev.github.io/buslens-samples/) of that app: queues, topics, subscriptions,
  retries and `_error` queues, step by step.
