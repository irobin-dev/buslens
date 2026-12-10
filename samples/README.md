# Samples

| Sample | What it shows | Run |
| --- | --- | --- |
| [`aspire`](aspire) | A minimal Aspire AppHost: `AddAzureServiceBus("sb").RunAsEmulator()` plus `AddBusLens("buslens", sb)` | `dotnet run --project samples/aspire` (or `aspire run`) |
| [`compose`](compose) | SQL Server + Service Bus emulator + BusLens, for Docker Compose or Podman Compose | `cd samples/compose && docker compose up -d` |

Both open BusLens on <http://localhost:5180>. Until the image for this version is published, build it locally first
(`dotnet publish src/BusLens -c Release -t:PublishContainer`) and retag it, or point the samples at it; see
[docs/install.md](../docs/install.md#building-the-image).
