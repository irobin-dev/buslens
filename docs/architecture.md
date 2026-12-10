# Architecture

A short tour for contributors. BusLens is one Blazor Server app (`src/BusLens`) and one Aspire hosting package
(`src/BusLens.Hosting`). All the Service Bus code lives in `src/BusLens/Bus`. The UI (`src/BusLens/Components`) only
calls into it.

```text
 browser tab ──SignalR── Blazor circuit ─┬─ Explorer page ── MessageList ─┐
 (one per tab)                           │                  SearchResults ─┤
                                         │                  MessageDetail  │
                                         │                                 ▼
                                         │   BusMonitor ──► MessagePeeker ──► PeekBudget
                                         │   (singleton,    (all peeks)       (token bucket)
                                         │    1 s ticks)        │
                                         │                      ▼
                                         └─ MessageActions ─► BusConnection ──AMQP──► emulator
                                            (resend/delete/    (1 connection,       (+ HTTP management
                                             purge/send)        cached peek links)    via EntityCatalog)
```

## The one rule

**Nothing may push the emulator into throttling.** The emulator throttles the whole namespace (the app under test
included, about 10 s of `ServiceBusy`) once any client peeks more than about 100 messages a second or about 1,000 at
once. Every design choice below follows from that. Keep it in mind when you add a feature that reads messages: route
the reads through `MessagePeeker`, which draws from `PeekBudget`.

## Pieces

### `EmulatorGuard`

Throws unless a connection string contains `UseDevelopmentEmulator=true`. `Program.cs` and `BusConnection` both call it,
so the app can't start against a real namespace.

### `BusConnection`

One `ServiceBusClient` (one AMQP connection; the emulator allows about 10) and one `ServiceBusAdministrationClient` for
the management endpoint. Retries are short (2 retries, 10 s try timeout), so a stopped emulator shows up in seconds.

Peek receivers are cached per sub-queue (`GetPeekReceiver`), because opening an AMQP link costs 100–200 ms on the
emulator. Peeks are stateless, so sharing a receiver is safe. Receivers for actions are created per action and disposed.

### `EntityCatalog`

Lists queues, topics and subscriptions over the management API, with the calls running in parallel. It records
`RequiresSession`, `ForwardTo`, and whether a queue is a MassTransit `_error`/`_skipped` queue (by name suffix).

### `PeekBudget`

A token bucket shared by everything that peeks: 40 tokens a second, burst 300 by default (`ExplorerOptions`).

- `TakeAsync(want, keep)` waits until more than `keep` tokens are available and grants up to `want`. Interactive reads
  pass `keep = 0`. Search passes `keep = ClickReserve` (150), so a click is never stuck behind a search.
- `TryTake(want, keep)` never waits. Background counting uses it with `keep = BackgroundReserve` (250).
- `TakeProbe()` always grants one token, even into debt. Single-message probes keep counts truthful when interactive
  work has used the budget; they cost at most one message per non-empty sub-queue per tick.
- `Return(unused)`: a peek usually finds fewer messages than it asked for. The unused tokens go back at once and wake
  any waiter.

### `MessagePeeker`

All reads. Everything peeks, so nothing is locked or received and delivery counts don't change.

- `PeekPageAsync` shows the newest page without reading the whole sub-queue. It peeks the first message (the floor). It
  finds the end by **galloping** forward with single-message probes (+1, +2, +4, …) and then **bisecting** between the
  last hit and the first miss. Then it reads **backwards in doubling windows** (`pageSize`, `2×`, `4×`, …) until a
  window holds a full page. Windows grow because sequence numbers have gaps where messages were removed. **Load more**
  passes the last sequence number seen and repeats the window step below it.
- `PeekAllAsync` reads oldest first in batches of 250. Search uses it with `PeekPriority.Bulk`.
- `TryPeekSequencesAsync` returns sequence numbers only and never waits (`null` = no budget now). The counter uses it.
- It handles entities deleted while being read (drops the cached link) and auto-forwarding entities (which the broker
  refuses to browse; they're treated as empty).

### `BusMonitor` and `SubQueueTracker` (counting)

`BusMonitor` is a hosted service and the single source of truth for the tree. Every `RefreshInterval` (1 s) it builds a
`BusSnapshot` (connection state, entities, counts) and raises `Changed` only when something differs. All browser tabs
share that one snapshot, so ten open tabs cost the same as one.

- The entity list is read synchronously only when unknown (start-up, after a disconnect, manual refresh). Otherwise it is
  re-read in the background every `CatalogInterval`, so a slow admin call never delays counts. A changed list triggers
  an extra tick at once.
- Counts come from one `SubQueueTracker` per sub-queue (active and dead-letter), up to 8 in parallel. The order rotates
  each tick, so a short budget is shared fairly.

<a id="counting"></a>
`SubQueueTracker` keeps the sorted sequence numbers it has seen and per tick reads only what can have changed:

1. **Head probe.** Peek one message from the start. Anything known that is older than it was consumed or moved
   (consumers take from the front). An empty result means the sub-queue is empty.
2. **Tail read.** Peek everything after the newest known sequence number, to find arrivals, in batches of 250 within the
   budget. Out of budget, one single-message probe still tells "nothing new" from "more to read".
3. **Rescan.** A slow, resumable re-check of the whole range for removals from the middle (deferral, other tools). It
   runs every `RescanInterval` (5 s), and less often for big sub-queues (about 10 messages a second of queue size).
   After BusLens changes messages itself it calls `RescanNow()`.

An unchanged sub-queue costs one message per tick. Over `CountCap` the count is shown as `5,000+` and the rescan stops.

### `MessageSearch`

Case-insensitive substring search over message ID, correlation ID, subject, body (UTF-8) and application properties.
It searches 8 sub-queues at a time. The entities already on screen go first, for a fast first hit, while the full list is
read. Hits stream through a `Channel`, so the UI shows them as they arrive. Search reads at `PeekPriority.Bulk`, so it
leaves the click reserve alone.

### `MessageActions`

The only code that changes messages.

- **Resend / delete** receive with peek-lock, act on the target sequence numbers, and abandon everything else at the
  end. On a queue, a held message that reached `MaxDeliveryCount` is replaced by an identical copy instead of being
  abandoned into the DLQ.
- **Where a resend goes** is decided by `ResendTargetResolver`: a queue's DLQ goes to the queue, a subscription's DLQ goes
  to its topic (with a fan-out warning), and a MassTransit `_error`/`_skipped` message goes to its
  `MT-Fault-InputAddress`, or to the queue named without the suffix. `MT-Fault-*` headers are stripped from the copy.
- **Purge** uses receive-and-delete and stops at the first message enqueued after the click, so a busy producer can't
  keep it running forever.

### `MassTransitEnvelope`

Detects MassTransit's JSON envelope by shape: a `message` property plus either a `messageType` array or the
`application/vnd.masstransit+json` content type. It reads `MT-Fault-*` headers into a fault panel. It never throws on
foreign bodies, and nothing depends on a MassTransit version or package. BusLens doesn't reference MassTransit.

### Blazor circuits and `CircuitLifetime`

Each browser tab is a Blazor Server circuit. Blazor keeps a disconnected circuit alive for minutes in case the tab comes
back. `CircuitLifetime` is a scoped `CircuitHandler` whose `Token` is cancelled as soon as the tab's connection drops.
Long work (search) links that token, so a closed or reloaded tab stops using the shared peek budget at once.

### `BusLens.Hosting`

`AddBusLens(...)` (container image) and `AddBusLens<TProject>(...)` (project, for this repository) add the resource.
They pass emulator connection strings for the AMQP (`emulator`) and management (`emulatorhealth`) endpoints as
`ConnectionStrings__messaging` / `ConnectionStrings__management`, wait for the emulator, and add an HTTP health check on
`/health`.

## Where to start

- Changing how much BusLens reads: `ExplorerOptions`, `PeekBudget`, and their tests in `tests/BusLens.Tests/Unit`.
- A new view of message data: `Components/Explorer`. Read through `MessagePeeker`, never a raw receiver.
- A new action: `MessageActions`, then call `BusMonitor.RefreshNowAsync()` so counts catch up.
