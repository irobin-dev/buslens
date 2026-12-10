# Limits

BusLens is built for one job: looking at the local Azure Service Bus emulator while you develop. This page lists what it
doesn't do and the numbers it works within.

## Emulator only, by design

BusLens refuses to start unless both connection strings (`ConnectionStrings__messaging` and
`ConnectionStrings__management`) contain `UseDevelopmentEmulator=true`. The Aspire integration also throws unless the
Service Bus resource calls `RunAsEmulator()`. There is no switch to point it at a real namespace, and none is planned.
Use the Azure portal's Service Bus Explorer or similar tools for real namespaces.

BusLens has no authentication. Bind it to `127.0.0.1` (see [Security](../README.md#security)).

## Session-enabled entities

Queues and subscriptions with `RequiresSession = true` show up in the tree with a **sessions** tag, but you can't open
them. They aren't counted or searched either. Browsing a session entity needs a session receiver per session, and
BusLens only peeks with plain receivers.

Their dead-letter queues aren't browsable from BusLens either.

## Counts

- **Counted by peeking.** The emulator's runtime counts (active, dead-letter) are always 0, so BusLens counts by peeking
  sequence numbers. It peeks only what can have changed (see [architecture](architecture.md#busmonitor-and-subqueuetracker-counting)). Topics have no
  count of their own.
- **Capped at 5,000 per queue** (`CountCap`), shown as `5,000+`. Above the cap BusLens stops checking for removals in
  the middle of the queue. A count also shows `+` while it is still being read, for example right after start-up with a
  big queue and little budget.
- **Eventually exact.** A message removed from the middle of a queue (by a consumer using deferral, or by another
  tool) shows up in the count after the next re-check. That happens every 5 seconds (`RescanInterval`), and less often
  for big queues: about 10 messages a second of queue size. Arrivals and messages taken from the front show up on the
  next tick (1 s).
- **Auto-forwarding entities** have an empty active queue (messages move on at once). Only their dead-letter queue is
  counted.

## Search

- Case-insensitive substring match on message ID, correlation ID, subject, the body as UTF-8 text, and application
  property names and values.
- Up to `CountCap` (5,000) messages per sub-queue, oldest first.
- A search needs at least 2 characters.
- Search runs within the shared peek budget (below), so a namespace with many full queues takes a while: about 40
  messages a second once the burst is used. Results appear as they are found.

## Messages

- **Time to live.** The emulator's default message time to live is 1 hour, unless your emulator config sets another
  value. Old test messages expire on their own, and an expired message may go to the dead-letter queue if the entity has
  dead-lettering on expiration turned on.
- **Bodies** are shown as text. JSON is pretty-printed; binary bodies show as whatever UTF-8 makes of them.
- **Resend** sends a copy and then completes the original. If the complete fails, the copy and the original both exist,
  and BusLens says so.
- **Resend, delete and purge receive messages.** Resend and delete find their targets with a peek-lock receiver and then
  abandon the other messages. On an active `_error` queue this raises their delivery count. BusLens replaces a message
  that reached the queue's `MaxDeliveryCount` with an identical copy instead of letting it fall into the dead-letter
  queue. Purge receives and deletes what was there when you clicked; messages that arrive during the purge stay.

## Emulator limits that apply to BusLens

- **Throttling.** The emulator throttles the whole namespace once any client peeks more than about 100 messages a
  second, or about 1,000 at once. Every client then gets `ServiceBusy` for about 10 seconds. BusLens stays well below
  this (40 a second, burst 300) so your app never stalls because of it.
- **Connections.** The emulator allows about 10 concurrent connections across all clients. BusLens uses one AMQP
  connection; your app, its tests and other tools share the rest.
- **Admin calls** (listing entities) take about 250 ms each on the emulator. BusLens re-reads the entity list in the
  background every second, so a new queue appears within a second or two.

Check Microsoft's
[emulator documentation](https://learn.microsoft.com/azure/service-bus-messaging/overview-emulator) for its other
quotas (entity count, message size, and so on).

## Tuning

All settings live in the `BusLens` configuration section. Set them as environment variables (`BusLens__<Name>`) on the
container, or with `.WithEnvironment(...)` on the Aspire resource:

```csharp
builder.AddBusLens("buslens", sb)
       .WithEnvironment("BusLens__PeekBudgetPerSecond", "20");
```

| Setting | Default | What it does |
| --- | --- | --- |
| `PeekBudgetPerSecond` | `40` | Messages BusLens may peek per second, sustained. 100/s trips the emulator's throttling within seconds; 50/s plus a 400 burst tripped it during minutes of back-to-back searches; 40/s alongside app traffic was clean. |
| `PeekBurst` | `300` | Messages BusLens may peek at once after a quiet spell. Keep it well under the ~1,000 the emulator absorbs. |
| `ClickReserve` | `150` | Part of the burst that only clicks may use. Search leaves it, so opening a queue (~75 messages) or **Load more** (~50) stays instant during a big search. |
| `BackgroundReserve` | `250` | Part of the burst that background counting leaves alone, so it never delays a search or a click. |
| `RefreshInterval` | `00:00:01` | How often counts refresh. |
| `CatalogInterval` | `00:00:01` | How often the entity list is re-read, in the background. |
| `RescanInterval` | `00:00:05` | How often a sub-queue is re-checked for removals from the middle. Big queues are re-checked less often (about 10 messages a second). |
| `PageSize` | `50` | Rows per page. Each page costs about this many peeked messages. |
| `CountCap` | `5000` | Highest exact count per sub-queue, and the most messages searched per sub-queue. |

Lower `PeekBudgetPerSecond` if your app does heavy peeking of its own, or if you see `ServiceBusy` errors while BusLens is
open. Raising it past about 50 risks stalling every client on the emulator.

The settings must fit together, or BusLens refuses to start and says which one to change: `PeekBudgetPerSecond` and
`PeekBurst` must be greater than 0, and `ClickReserve` and `BackgroundReserve` must each be less than `PeekBurst`
(otherwise search would never get to read and counts would stop moving). If you lower `PeekBurst`, lower the two reserves
with it, keeping roughly the default proportions (half and about 80% of the burst).
