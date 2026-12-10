// A small Aspire app host for BusLens's tests, and a handy local harness:
//   dotnet run --project tests/BusLens.TestHost
// starts a Service Bus emulator with the entities of a typical order-processing app and BusLens on port 5180.
//
// Configuration (command line or environment):
//   BusLens:Port            host port for BusLens (default 5180; 0 = random, as the tests use)
//   Emulator:Lifetime       Session (default: a fresh emulator per run) or Persistent (keeps it between runs)
var builder = DistributedApplication.CreateBuilder(args);

var lifetime = string.Equals(builder.Configuration["Emulator:Lifetime"], "Persistent", StringComparison.OrdinalIgnoreCase)
    ? ContainerLifetime.Persistent
    : ContainerLifetime.Session;

var sb = builder.AddAzureServiceBus("sb")
    .RunAsEmulator(e => e.WithLifetime(lifetime));

// A queue with the _error/_skipped companions a MassTransit receive endpoint gets (any version), a published
// event with two subscribers, and a fault event. Plain Service Bus apps look the same minus the companions.
// Aspire resource names cannot contain '_', so those queues get an explicit entity name.
sb.AddServiceBusQueue("orders");
sb.AddServiceBusQueue("orders-error", "orders_error");
sb.AddServiceBusQueue("orders-skipped", "orders_skipped");

var accepted = sb.AddServiceBusTopic("order-accepted");
accepted.AddServiceBusSubscription("notification-sub");
accepted.AddServiceBusSubscription("audit-sub");

sb.AddServiceBusTopic("order-faulted")
    .AddServiceBusSubscription("alerting-sub");

// Aspire has no connection string for the emulator's management endpoint (container port 5300), which
// ServiceBusAdministrationClient needs; tests read it as "sb-admin".
var health = new EndpointReference(sb.Resource, "emulatorhealth");
builder.AddConnectionString("sb-admin", ReferenceExpression.Create(
    $"Endpoint=sb://{health.Property(EndpointProperty.Host)}:{health.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"));

var port = int.TryParse(builder.Configuration["BusLens:Port"], out var p) ? p : BusLensExtensions.DefaultPort;
builder.AddBusLens<Projects.BusLens>("buslens", sb, port);

builder.Build().Run();
