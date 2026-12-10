# Changelog

All notable changes to this project are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.0] - 2026-12-11

Initial public release.

### Added

- Blazor Server web UI for the Azure Service Bus emulator: queues, topics, subscriptions and dead-letter queues in one
  tree, with live active and dead-letter counts.
- Newest-first message browsing with paging, message detail (body, system and application properties) and shareable
  links to any entity, message or search.
- Case-insensitive search across every queue and subscription (active and dead-letter), streaming results.
- Resend from dead-letter queues and MassTransit `_error`/`_skipped` queues to the original entity; delete, purge, send
  and clone.
- MassTransit envelope and fault display, detected from the message itself, for any MassTransit version. Apps that
  don't use MassTransit show plain messages.
- A shared peek budget, incremental counting and windowed paging that keep BusLens below the emulator's throttling
  limits, so the app under test never stalls.
- Light and dark themes, keyboard navigation and a short animated guide.
- Refuses to connect to anything but the emulator (`UseDevelopmentEmulator=true`), and refuses tuning settings that
  would stall search or counting, with a message naming the setting to fix.
- `BusLens.Hosting` NuGet package: `AddBusLens(...)` for Aspire 17 AppHosts.
- Container image `ghcr.io/irobin-dev/buslens` for `linux/amd64` and `linux/arm64`, for Docker Desktop and Podman.

[Unreleased]: https://github.com/irobin-dev/buslens/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/irobin-dev/buslens/releases/tag/v1.0.0
