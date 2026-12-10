# Security policy

## Supported versions

| Version | Supported |
| --- | --- |
| 1.x (latest release) | Yes |
| Older | No. Please upgrade. |

Fixes go into the latest release only.

## Reporting a vulnerability

Please **don't** open a public issue for a security problem.

Report it privately through GitHub instead: open the repository's **Security** tab and choose **Report a
vulnerability** ([private vulnerability reporting](https://github.com/irobin-dev/buslens/security/advisories/new)).
Include the version, how you run BusLens (NuGet package or container image, Docker or Podman), steps to reproduce, and
the impact you see.

You can expect an acknowledgement within a week. Once a fix is ready we publish it in a new release and credit you in
the advisory, unless you'd rather stay anonymous.

## Scope

BusLens is a **local development tool** for the Azure Service Bus emulator. By design:

- It has **no authentication or authorization**. Anyone who can reach its HTTP port can read, send, resend, delete and
  purge messages on the emulator. Run it bound to `127.0.0.1`, as the examples do, and don't
  expose it on a shared network.
- It only connects to the emulator: it refuses connection strings without `UseDevelopmentEmulator=true`.
- The emulator's well-known development key (`SAS_KEY_VALUE`) is not a secret.

In scope, for example:

- A way to make BusLens connect to something other than the emulator, or to bypass `EmulatorGuard`.
- Cross-site scripting or HTML injection through message content (bodies, properties, entity names).
- Ways a web page you visit could make BusLens act on your emulator (cross-site request forgery, DNS rebinding and
  similar).
- Vulnerabilities in the published container image or NuGet package, including their dependencies.

Out of scope:

- The lack of authentication when BusLens is deliberately exposed on a network.
- Problems in the Service Bus emulator itself. Report those to Microsoft.
