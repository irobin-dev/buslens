# BusLens with Podman

Everything in [install.md](install.md) works with Podman instead of Docker. This page lists only what differs.
It applies to Podman 4.x/5.x on Linux, and to Podman Desktop / `podman machine` on macOS and Windows.

## Aspire

Tell Aspire to use Podman, then run your AppHost as usual:

```bash
export ASPIRE_CONTAINER_RUNTIME=podman      # PowerShell: $env:ASPIRE_CONTAINER_RUNTIME = "podman"
aspire run                                  # or dotnet run in the AppHost project
```

Nothing changes in the AppHost: `builder.AddBusLens("buslens", sb)` works the same. Aspire creates a Podman
network for the app, and BusLens reaches the emulator by its alias on that network (for example
`sb.dev.internal:5672` and `:5300`), exactly as with Docker. Aspire's endpoint proxy publishes BusLens on `localhost:5180` as before.

To make it permanent, set `ASPIRE_CONTAINER_RUNTIME=podman` in your shell profile or in the AppHost's
`Properties/launchSettings.json` (`environmentVariables`).

## podman run

Podman's name for the host, as seen from a container, is `host.containers.internal` (not `host.docker.internal`):

```bash
podman run --rm -p 127.0.0.1:5180:8080 \
  -e ConnectionStrings__messaging="Endpoint=sb://host.containers.internal:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  -e ConnectionStrings__management="Endpoint=sb://host.containers.internal:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;" \
  ghcr.io/irobin-dev/buslens:1.0.0
```

- Use the emulator's host ports (`podman ps`) if they are not 5672 and 5300.
- If the emulator runs in Podman on the same network, use `--network <network>` and `sb://<emulator name>:5672` /
  `:5300` instead of the host name.
- Podman's own health checks work with the image: `--health-cmd "dotnet /app/BusLens.dll health"`.

## podman compose

The [Compose sample](../samples/compose/compose.yaml) runs unchanged:

```bash
cd samples/compose
podman compose up -d
podman compose down
```

`podman compose` runs whichever provider is installed (`docker-compose` or `podman-compose`). The `:Z` on the
`Config.json` mount relabels it for SELinux (Fedora, RHEL); without it the emulator can't read its config there.

## Rootless Podman and ports

- Rootless Podman can't publish ports below 1024. BusLens's default 5180 (and 5672, 5300) are fine.
- Keep publishing on `127.0.0.1` (`-p 127.0.0.1:5180:8080`). With rootless networking (pasta or slirp4netns) the
  port is opened by a user process on that address only.
- On macOS and Windows, `podman machine` forwards published ports from the VM to your machine's `localhost`;
  `http://localhost:5180` works as with Docker Desktop.
- `podman machine` needs enough memory for SQL Server (2 GB or more):
  `podman machine set --memory 4096` (with the machine stopped).
- The SQL Server image is linux/amd64 only. On Apple silicon, Podman needs Rosetta to run it: without Rosetta
  the machine falls back to QEMU and SQL Server crashes at startup (`Segmentation fault`, exit 139), so the
  emulator stops with "SQL Health Check failed". Install Rosetta once with
  `softwareupdate --install-rosetta --agree-to-license`, then recreate the machine
  (`podman machine rm`, `podman machine init`, `podman machine start`); `podman machine inspect` shows
  `"Rosetta": true`. Docker Desktop does not need this.

## Building the image with Podman

The .NET SDK uses Docker when it finds it, and Podman otherwise. To choose Podman explicitly:

```bash
dotnet publish src/BusLens -c Release -t:PublishContainer \
  -p:LocalRegistry=Podman -p:ContainerRuntimeIdentifier=linux-arm64     # or linux-x64
```

Build one architecture: Podman can't load the SDK's multi-arch image index, so a multi-arch build into Podman leaves
only per-architecture tags (`buslens:1.0.0-linux-x64`, `buslens:1.0.0-linux-arm64`). Use the result from Aspire with
`AddBusLens("buslens", sb, image: "localhost/buslens")`: Podman stores local images under `localhost/`.
