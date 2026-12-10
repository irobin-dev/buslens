## What and why

<!-- What does this change, and why? Link the issue: "Fixes #123". -->

## How it was tested

<!-- Commands you ran and what they showed. UI changes: say what you checked in the browser. -->

## Checklist

- [ ] Commits follow [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `perf:`, `docs:` ...).
- [ ] Tests added or updated, and `dotnet test --project tests/BusLens.Tests` passes locally.
- [ ] Performance: no extra message reads per click or per tick, or the PR explains how many and why (see `docs/architecture.md`).
- [ ] No new dependencies, or only Microsoft packages (`Microsoft.*`, `Azure.*`, `Aspire.*`, `System.*`). No npm.
- [ ] Works for apps that don't use MassTransit, and for any MassTransit version.
- [ ] Docs and `CHANGELOG.md` (Unreleased) updated if users will notice the change.
