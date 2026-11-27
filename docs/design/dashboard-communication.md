# Design note: how the dashboard and workers communicate

Status: **accepted** (2026-11-27); decisions at the end.

## Starting point

Novis is designed around a **separate worker process from day one**. The common deployment is
one or more worker services that run jobs (Scheduler + Worker roles) and an admin app that runs
only the Dashboard role. Running all roles in one process stays supported, but it is the special
case, not the one the design is built around.

The goal is a dashboard that feels live in that setup, not only when everything runs in one
process.

## What a great dashboard needs

| # | Need | What it means in practice |
|---|------|---------------------------|
| 1 | **Live status** | A run going pending → running → succeeded shows within about a second, without refreshing. |
| 2 | **Fast commands** | Trigger, cancel and pause take effect quickly, and the dashboard shows that they did. |
| 3 | **Fleet view** | Which workers are alive, what each is running, and which jobs no worker can run. |
| 4 | **Live run output** | Progress and log lines while a job runs. In the first version (see Decisions). |
| 5 | **No gaps** | A browser or dashboard that reconnects or restarts catches up without missing anything. |

## Where we are today

All communication goes through the store; the dashboard and workers never connect to each other.
With today's defaults:

| Action | Path | Latency today |
|--------|------|---------------|
| Trigger | Dashboard inserts a pending run; a worker claims it | ≤ 1 s (worker `PollInterval`) |
| Pause / resume | Dashboard sets a flag on the job; the scheduler reads it | ≤ 1 s (scheduler `PollInterval`) |
| Cancel | Dashboard sets a flag on the run; the worker sees it on lease renewal | ≤ 10 s (`LeaseRenewalInterval`) |
| Status in the dashboard | Dashboard re-reads the store | Only when it re-reads; there is no push across processes |
| Run output | – | Not supported |

Commands are fine (cancel is slow). The gap is the other direction: `IJobEventBus` only works
inside one process, so a separate dashboard learns nothing until it asks again.

## The options

### A. The store is the only channel (today)

The dashboard polls the store for whatever it shows.

**Gives us:** nothing between dashboard and workers (no network path, discovery or auth); workers
scale freely; either side can be down; works wherever the database is reachable.
**Costs:** the dashboard can only be as live as its polling, and polling whole job lists and
run tables is expensive. Run output would mean writing logs to the store with no way to stream
them.

### B. The dashboard talks to workers directly (HTTP, gRPC or SignalR)

**Gives us:** the lowest latency; instant commands and log lines streamed straight from the
worker.
**Costs:** every worker must be reachable, discoverable and secured; with ten workers the
dashboard fans out to ten connections; anything sent while the dashboard is down is lost unless it
is also stored; breaks in setups where workers are not addressable (containers behind NAT,
serverless). The store is still the truth, so this is a second system, not a replacement.

### C. The store plus a signal channel

The store stays the truth. A separate channel only says *what changed*, and readers fetch the
details from the store. The channel can be built three ways:

| Channel | Latency | Extra infrastructure | Catch-up after reconnect | Per-database code |
|---|---|---|---|---|
| **C1. Event-log table** in the store (append-only, sequence number) | ~0.5 s (polling) | None | Yes ("events after N") | None |
| **C2. Database notifications** (PostgreSQL `LISTEN/NOTIFY`, SQL Server) | Near-instant | None | No; needs C1 too | Yes |
| **C3. Message broker** (Redis, Azure Service Bus) | Near-instant | Yes | Depends on the broker | None |

C2 and C3 are faster *wake-ups*; neither can stand alone without losing events, and both bring
code or infrastructure the user must own. C1 is the only one that meets every need on its own.

## Recommendation: C1 now, C2/C3 as optional wake-ups later

```mermaid
flowchart LR
    subgraph W["Worker service(s)"]
        S["Scheduler role"]
        WK["Worker role<br/>runs jobs"]
    end

    subgraph DB["Store (database)"]
        ST[("State<br/>jobs, runs, servers")]
        EV[("Event log<br/>append-only, sequence N")]
        H[("History")]
    end

    subgraph A["Admin app"]
        D["Dashboard role<br/>one poller per process"]
    end

    B["Browsers"]

    S -- "state change + event<br/>(one transaction)" --> ST
    S --> EV
    WK -- "state change + event<br/>(one transaction)" --> ST
    WK --> EV
    WK --> H
    D -- "commands: state change + event" --> ST
    D --> EV
    EV -. "events after N<br/>every ~0.5 s" .-> D
    EV -. "commands for my runs<br/>every ~0.5 s" .-> WK
    D -- "SSE, Last-Event-ID = N" --> B
    B -- "clicks: trigger, cancel, pause" --> D
```

1. **Every state change writes an event row in the same transaction.** The scheduler, workers and
   the dashboard's commands all do this. Because it is one transaction, the event log can never
   disagree with the state: there is no event for a change that rolled back, and no change without
   an event.
2. **The dashboard host polls "events after N" every ~0.5 s.** That is one indexed query per
   dashboard *process*, however many browsers are open. It fans the events out to browsers over
   SSE (Design.md layer 2 already plans SSE). The sequence number is the SSE event id, so a
   reconnecting browser sends `Last-Event-ID` and gets exactly what it missed (need 5).
3. **Workers watch the same log for commands aimed at their runs.** Cancel drops from up to 10 s
   to about 0.5 s. Lease renewal stays as the safety net if a worker misses an event.
4. **Run output becomes throttled events.** Progress at most about once a second per run, log lines
   batched, both kept only briefly (minutes to hours, not the 30 days of history). This makes need 4
   possible without any direct connection, and the throttling keeps the table small.
5. **`IJobEventBus` becomes the abstraction over this.** The store-backed bus is the default; the
   in-memory bus stays for single-process hosts and tests. Later, C2 or C3 can be added as a faster
   *wake-up* ("there is something new, read now") without changing the dashboard or the workers.

### A cancel, end to end

```mermaid
sequenceDiagram
    participant B as Browser
    participant D as Dashboard
    participant DB as Store
    participant W as Worker

    B->>D: Cancel run 42
    D->>DB: set cancel flag + event #1001 (one transaction)
    D-->>B: accepted
    W->>DB: events after #1000? (poll)
    DB-->>W: #1001 CancelRequested, run 42
    W->>W: cancel the job's token
    W->>DB: run 42 Cancelled + event #1002 (one transaction)
    D->>DB: events after #1001? (poll)
    DB-->>D: #1002 RunCompleted (Cancelled)
    D-->>B: SSE id 1002: run 42 cancelled
```

The browser sees the result within about a second, and nothing connects the dashboard to the
worker.

## What it gives us, need by need

| Need | Today | With C1 |
|---|---|---|
| 1. Live status | Only when the dashboard re-reads | ~0.5–1 s, pushed to browsers |
| 2. Fast commands | Trigger ≤ 1 s, cancel ≤ 10 s, no confirmation | All ~0.5–1 s, with confirmation from the event that follows |
| 3. Fleet view | Server rows with a 15 s heartbeat | Same, plus live "started/finished" per worker |
| 4. Live run output | Not possible | Throttled progress and log events |
| 5. No gaps | – | SSE `Last-Event-ID` = sequence number |

## What it costs

- **One more table**, written on every state change. A run produces a handful of rows (enqueued,
  started, completed) plus throttled output. The pollers' query is a range scan on the primary key.
- **Retention**: the scheduler's housekeeping deletes old events. A reader that falls further
  behind than the retention window (for example a dashboard that was down for a day) reloads its
  view from the state tables instead of replaying events.
- **About 0.5 s of latency** instead of near zero. For a job dashboard that feels live; C2/C3 can
  shave it off later for those who want it.
- **Sequence gaps**: under concurrent writers, a database can commit a higher sequence number
  before a lower one, so "events after N" may skip a row that appears later. The reader must handle
  that (for example re-read a short window behind its position, or only read up to a few hundred
  milliseconds ago). This is the main implementation risk and needs a test per store.

## Changes to the current code

- `IJobStore` appends state events as part of the existing state changes; a new `IJobEventStore`
  reads them, and stores and reads run output (see Decisions).
- `JobEvent` gets a sequence number, plus kinds for progress and log output.
- A store-backed `IJobEventBus` and a poller in the Dashboard and Worker roles.
- Workers subscribe to cancel events for their runs; lease renewal stays as the fallback.
- Decision 9 (no run output) is reversed: run output becomes throttled, short-lived events, and
  `JobContext` gets `ReportProgress`.
- Design.md's "commands as rows" is met in spirit: a command is a state change plus an event row,
  not a separate command table.

## Decisions (owner, 2026-11-27)

1. **~0.5 s is the target for "live".** C1 (event-log table) is the default; C2/C3 stay later
   options as faster wake-ups.
2. **Live run output is in the first version of the dashboard.** This reverses decision 9 of the
   contracts round ("per-run progress/log output: out of scope").

### Live run output, first version (proposal)

- **Log lines need no new API.** A job logs through its injected `ILogger<T>` as usual. Inside a
  run's scope, Novis captures those entries (a logger provider tied to the run scope), batches them
  and writes them as output events, while they still go to the host's normal logging.
- **Progress is one call:** `JobContext.ReportProgress(double? percent, string? message)`.
  Reports are coalesced to at most about one event per second per run; the last one always wins.
- **Limits** keep the event table small: a minimum log level for capture (default
  `Information`), a cap on lines per batch and per run (excess is dropped with one
  "N lines dropped" marker), and a short retention for output events (proposed 24 hours), separate
  from the 30 days of history.
- **After the run**, the dashboard shows the captured output for as long as it is retained; the
  history record keeps only the outcome and error.

3. **Events get a separate `IJobEventStore`.** Output events are the bulk of the writes, and
   readers (dashboard, workers) shouldn't need the full `IJobStore`.

### What the split means

There are two kinds of events, and they have different needs:

| | State events (enqueued, started, completed, paused, cancel requested…) | Output events (log lines, progress) |
|---|---|---|
| Written by | `IJobStore`, inside the transaction that changes the state | The worker, through `IJobEventStore` |
| Must be atomic with state | Yes; that is what makes the log trustworthy | No; losing a batch on a crash is acceptable |
| Volume | A handful per run | Most of the writes |
| Retention | Short, but long enough for readers to catch up (proposed 1 hour) | Proposed 24 hours, so finished runs can be inspected |

So `IJobEventStore` is the **read side for all events plus the write side for output**:

- `ReadAfterAsync(position, limit)` — events after a position, for the dashboard and worker pollers.
- `AppendOutputAsync(runId, batch)` — log lines and progress from a running job.
- `GetOutputAsync(runId, …)` — the captured output of one run, for the run page.
- `PurgeAsync(…)` — housekeeping, called by the scheduler.

State events are still written by `IJobStore`, because only it can put them in the same
transaction. That ties the two together: an `IJobEventStore` reads the log its `IJobStore` writes,
so an adapter ships both (the EF Core adapter backs both with the same `DbContext`; the in-memory
store shares one log). Output can live in its own table, which keeps the state-event log small and
fast to poll.

The poller merges both into one stream for SSE. Output events are not needed for catch-up of the
dashboard's lists, only for an open run page, so a run page can read output by run id instead of
following the global log.
