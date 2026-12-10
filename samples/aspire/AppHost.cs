var builder = DistributedApplication.CreateBuilder(args);

// The Azure Service Bus emulator (a container, plus the SQL Server container it needs), with a few entities.
var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();
sb.AddServiceBusQueue("orders");
var events = sb.AddServiceBusTopic("events");
events.AddServiceBusSubscription("audit");

// BusLens, from ghcr.io/irobin-dev/buslens (tag = the BusLens.Hosting version), on http://localhost:5180.
// Pin or mirror the image with .WithImageTag("1.0.0") / .WithImageRegistry("..."); pass port: null for a random port.
builder.AddBusLens("buslens", sb);

// Your own services reference the bus as usual, e.g.:
// builder.AddProject<Projects.MyService>("my-service").WithReference(sb).WaitFor(sb);

builder.Build().Run();
