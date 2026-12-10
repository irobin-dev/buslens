# Contributing to BusLens

Thanks for helping. Bug reports, fixes, docs and ideas are all welcome. For anything bigger than a small fix, please
open an issue first so we can agree on the approach before you write the code.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (`global.json` accepts any 10.0 SDK, 10.0.100 or later)
- Docker Desktop, Docker Engine or Podman. The emulator and the integration tests run in containers.
- PowerShell (`pwsh`), only to install Playwright's browser dependencies on Linux.
- Nothing else for Aspire: building `tests/BusLens.TestHost` downloads the matching Aspire CLI (17.0.1) through `dnx`
  the first time, unless an `aspire` CLI is already on your `PATH`.

## Build

```bash
dotnet build BusLens.slnx
```

## Run it locally

`tests/BusLens.TestHost` is an Aspire AppHost that starts the Service Bus emulator and BusLens from source:

```bash
dotnet run --project tests/BusLens.TestHost
```

Open the Aspire dashboard link it prints, then **BusLens** (<http://localhost:5180>). Code changes need a restart of the
AppHost.

To run BusLens against an emulator you already have, set the two connection strings and run the project. The example
assumes the emulator publishes 5672 (AMQP) and 5300 (management) on your machine; use its actual host ports otherwise
(`docker ps` shows them):

```bash
export ConnectionStrings__messaging="Endpoint=sb://localhost:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
export ConnectionStrings__management="Endpoint=sb://localhost:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
dotnet run --project src/BusLens
```

## Tests

The tests use xUnit v3 on Microsoft.Testing.Platform. `global.json` selects that runner, so `dotnet test` works.

| Kind | Folder | Needs |
| --- | --- | --- |
| Unit | `tests/BusLens.Tests/Unit` | nothing |
| Integration | `tests/BusLens.Tests/Bus`, `Hosting` | Docker or Podman (starts an emulator) |
| UI | `tests/BusLens.Tests/Ui` | Docker or Podman, and Playwright Chromium |

```bash
# Unit tests only: fast, no containers
dotnet test --project tests/BusLens.Tests --filter-class "BusLens.Tests.Unit.*"

# Everything (starts a fresh emulator once for the whole run)
dotnet test --project tests/BusLens.Tests

# One test
dotnet test --project tests/BusLens.Tests --filter-method "*StartsFull_GrantsUpToTheBurst_ThenNothing"
```

You can also run the built test executable directly, which is handy for quick reruns:

```bash
dotnet build tests/BusLens.Tests
dotnet tests/BusLens.Tests/bin/Debug/net10.0/BusLens.Tests.dll -class "BusLens.Tests.Unit.*"
```

**Playwright.** The UI tests install Chromium on first use. On Linux, also install its system dependencies once:

```bash
pwsh tests/BusLens.Tests/bin/Debug/net10.0/playwright.ps1 install --with-deps chromium
```

**Container image test.** `Hosting/ContainerImageTests` is skipped unless the image exists locally. Build it with:

```bash
dotnet publish src/BusLens -c Release -t:PublishContainer
```

When a UI test fails, BusLens's own log is in `buslens.log` next to the test assembly
(`tests/BusLens.Tests/bin/<Configuration>/net10.0/`).

## Guidelines

- **Performance first.** BusLens should feel instant, and it must never make the emulator throttle the app under test.
  Every message read goes through `MessagePeeker` and the shared `PeekBudget`. If a change reads more messages, say how
  many per click or per tick in the PR. Don't regress the counting in `SubQueueTracker`/`BusMonitor` or the paging in
  `MessagePeeker`; see [docs/architecture.md](docs/architecture.md).
- **Microsoft packages only.** Runtime dependencies are limited to `Microsoft.*`, `Azure.*`, `Aspire.*`, `System.*`
  and the OpenTelemetry packages already in use. Tests may also use xUnit and Playwright. No community UI kits, no npm,
  no JavaScript build step. BusLens must not reference MassTransit; recognise its conventions from the message instead.
- **Works for everyone.** Don't assume MassTransit, or a particular MassTransit version. Plain SDK and NServiceBus
  messages must keep working.
- **Emulator only.** Keep `EmulatorGuard` in place. BusLens never connects to a real namespace or any other service.
- **Tests.** Add or update tests with your change. Unit tests for logic; an integration or UI test when behaviour
  depends on the emulator or the browser.
- Package versions live in `Directory.Packages.props` and shared build settings in `Directory.Build.props`.

## Commits and pull requests

- Use [Conventional Commits](https://www.conventionalcommits.org/): `feat: …`, `fix: …`, `perf: …`, `docs: …`,
  `test: …`, `ci: …`, `chore: …`, with an optional scope such as `fix(search): …`.
- Keep a PR to one topic, and fill in the PR template.
- CI must pass: build, unit tests, integration and UI tests, packaging and a container smoke test.
- Add a line under **Unreleased** in [CHANGELOG.md](CHANGELOG.md) for anything users will notice.
- A maintainer reviews and merges. Expect questions about performance for anything that reads messages.

## Releases (maintainers)

1. Move the **Unreleased** notes in `CHANGELOG.md` under a new version heading.
2. Tag the commit: `git tag v1.2.3 && git push origin v1.2.3`.
3. The `release` workflow packs `BusLens.Hosting` with that version, publishes `ghcr.io/irobin-dev/buslens:1.2.3` and
   `:latest` for `linux/amd64` and `linux/arm64`, checks the image is in the registry, and only then pushes the package
   to NuGet.org (when the `NUGET_API_KEY` secret is set; a NuGet version can't be replaced, and the package's
   `AddBusLens` pulls that image). It warns if the image can't be pulled anonymously, then creates a GitHub release.

One-time repository setup (GitHub defaults that the install path and docs rely on):

- **Make the image public.** A package that Actions pushes to GHCR for the first time is private, so `AddBusLens` and
  `docker run ghcr.io/irobin-dev/buslens` fail with `denied`/`unauthorized` for everyone else. After the first release:
  your profile > **Packages** > `buslens` > **Package settings** > **Change visibility** > **Public**. Then check from
  a logged-out shell: `docker logout ghcr.io && docker pull ghcr.io/irobin-dev/buslens:1.2.3`.
- **Turn on private vulnerability reporting.** `SECURITY.md`, `CODE_OF_CONDUCT.md` and the issue template link to
  `/security/advisories/new`, which only accepts reports once it is on: repository **Settings** > **Code security** >
  **Private vulnerability reporting** > **Enable**.
- **Add the `NUGET_API_KEY` secret** (repository **Settings** > **Secrets and variables** > **Actions**), scoped to push
  `BusLens.Hosting`. Without it the workflow skips the NuGet.org push.

## Code of conduct

This project follows the [Contributor Covenant](CODE_OF_CONDUCT.md). By taking part you agree to uphold it.
