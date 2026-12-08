# Implementation notes

Where the code differs from, or fills in, [Design.md](../Design.md). Design.md stays the owner's
document; record decisions and open questions here.

## Core contracts sketch (branch `core-contracts`)

Contracts only: interfaces, records, enums, and the attribute. No scheduler, worker, stores, or
source generator yet. Everything is in `src/Novis`.

### Layout

| Namespace | Contents | Audience |
| --- | --- | --- |
| `Novis` | `IJob`, `JobContext`, `JobAttribute`, `RecurringJobAttribute`, policies, `JobDefinition`, `JobState`, `JobRun`, `JobRunRecord`, `JobServer`, `NovisRoles`, `IJobMonitor`, `IJobManager`, `IJobEventBus`, `NovisDiagnostics` | Job authors, hosts, dashboard |
| `Novis.Storage` | `IJobStore`, `IJobHistoryStore`, and their request/result types | Store implementers (EF Core, in-memory) |

Models that both the store and the monitor return (`JobDefinition`, `JobState`, `JobRun`,
`JobRunRecord`) live in `Novis` so the query API doesn't leak `Novis.Storage`.

### Build setup

- `Novis.slnx` (the SDK's default solution format) and `Directory.Build.props`: nullable, latest
  C#, warnings as errors, `AnalysisLevel=latest`, code style enforced in build.
- Projects under `src/` also get `IsAotCompatible` and `GenerateDocumentationFile` (so every public
  member must be documented).
- `Novis` targets `net10.0;net11.0`, matching RioCharts. No package dependencies.
- `global.json` only opts `dotnet test` into Microsoft.Testing.Platform (required by xUnit v3 on the
  .NET 10+ SDK); it does not pin an SDK, so the newest installed one is used (11.0.100 here).

### Decisions

**Job authoring**
- `IJob.ExecuteAsync(JobContext, CancellationToken)`. The token covers shutdown, timeout, manual
  cancel, and lost lease. Jobs get dependencies by constructor injection from the run's scope, so
  `JobContext` has no `IServiceProvider`.
- `JobContext` is a sealed class (not a record) with `required init` members: room to grow, and
  constructible in unit tests.
- `[Job(Name, Queue, Description, Overlap, MaxAttempts, TimeoutSeconds)]`, and `[RecurringJob(cron, ...)]` which adds `TimeZone` and `Misfire`.
  Timeout is `int` seconds because attribute arguments can't be `TimeSpan`. Retry backoff shape
  (delay, multiplier, cap) is configuration-only; the attribute only sets the attempt count.
- Cron is six-field with seconds, as in the Design.md example. `Name` defaults to the class name
  (the generator should report duplicates).

**Model**
- `JobDefinition` is the merged attribute + configuration result, and is what workers publish.
  `JobType` is informational only, never used to load a type (keeps the dashboard assembly-free and
  AOT-safe).
- `JobState` holds mutable schedule state (`IsPaused`, `NextRunAt`, `LastScheduledAt`) apart from
  the definition, so republishing definitions never clobbers it.
- A *run* is one occurrence (`Guid` id, ideally v7); retries are further *attempts* of the same
  run. Active runs (`JobRun`) live in `IJobStore`; each finished attempt is a `JobRunRecord` in
  `IJobHistoryStore`, keyed by `(RunId, Attempt)`.
- Plain `Guid`/`string` ids rather than strongly-typed id structs, to keep the surface small.

**Scheduling and claiming**
- Stores never read a clock; callers pass `now` (one `TimeProvider` across roles, deterministic
  tests).
- Duplicate-occurrence safety across schedulers: `TryAdvanceAsync` is a compare-and-swap on
  `JobState.NextRunAt`; only the winner's run is enqueued.
- `NextRunAt == null` means "not computed yet": new jobs, changed cron/time zone (reset by
  `UpsertDefinitionsAsync`), and resumed jobs. `GetDueAsync` returns those too, so only the
  scheduler ever computes cron occurrences, and the store needs no cron parser.
- No self-overlap (`OverlapPolicy.Skip`, the default) is enforced by the store at enqueue time: at
  most one active (pending or running) run per such job. An EF adapter can back this with a filtered
  unique index. Consequence: a due occurrence while a run is active is *skipped*, not queued
  (`ScheduleAdvanceResult.SkippedOverlap`), and a manual trigger returns `AlreadyActive`.
- Workers claim with `ClaimAsync(RunClaimRequest)`; each claim issues a new `LeaseId` that acts as a
  fencing token for `RenewLeaseAsync`, `CompleteAsync` and `RetryAsync`. A worker claims only runs
  of jobs it has (`RunClaimRequest.JobNames`), so rolling deployments are safe.
- Heartbeats return `LeaseStatus`, which doubles as the cancellation channel
  (`CancellationRequested`), so cancelling a run needs no separate command row or polling.
- Crash recovery: `GetExpiredLeasesAsync` lists runs whose lease lapsed; the recoverer records an
  `Abandoned` attempt and calls `RetryAsync`/`CompleteAsync` with the stale lease id, which fences
  out the old worker if it comes back.
- Completion order: write history (idempotent upsert) first, then `CompleteAsync`/`RetryAsync`. A
  crash in between leaves the run to lease expiry; the duplicate history write is harmless. This
  works even if the two stores are different databases.
- Cancelling a pending run only sets the flag; a worker still claims it and records `Cancelled`
  without executing, so there is one code path for recording cancellations.

**Commands as rows.** Design.md says cross-role commands are rows. In this sketch every
`IJobManager` command maps to a direct state change instead (trigger = insert run, pause/resume =
`JobState` flag, cancel = run flag) and no generic command table exists. A command table would
still be needed for commands a store write can't express (for example "reload configuration on all
workers").

**Monitor/manager.** `IJobMonitor` returns `JobSummary(Definition, State, LastRun)`, using
`IJobHistoryStore.GetLatestAsync` for the last result. History paging is keyset-style with an
opaque continuation token. `JobError.Details` stores the full exception text; whether it is exposed
is the HTTP/dashboard layer's choice (Design.md: configurable error-detail exposure).

**Events.** `IJobEventBus` has `PublishAsync` and `SubscribeAsync` returning `IAsyncEnumerable`
(maps directly to SSE). Events are best-effort hints; the store is the truth. `JobEvent` is one
flat record with a `Kind` enum rather than a type hierarchy, so it serializes cross-process and with
source-generated JSON without polymorphism configuration.

**Cron.** Cron expressions are parsed with [Cronos](https://github.com/HangfireIO/Cronos)
(`CronFormat.IncludeSeconds`, evaluated in the job's `TimeZoneInfo`), decided by the owner. The
package reference is added with the scheduler, since the contracts only carry the expression as a
string. Cronos becomes a dependency of the `Novis` package. The source generator can't easily
load a NuGet package at compile time, so compile-time cron validation either embeds Cronos's
source in the generator or does a lighter syntax check, with full parsing at startup.

**Telemetry.** Only the names are fixed so far: `NovisDiagnostics.ActivitySourceName` and
`MeterName`, both `"Novis"`.

### Decisions on the first round of open questions (owner accepted 2026-11-26)

1. **Cron library:** Cronos (above).
2. **Jobs without a schedule:** `[Job]` declares a job that only runs when triggered;
   `RecurringJobAttribute` derives from `JobAttribute` and adds `Cron`, `TimeZone` and `Misfire`.
   `JobDefinition.Cron` is nullable; such jobs are never returned by `GetDueAsync`. Jobs with
   arguments (`IJob<TArgs>`) are out of scope for now: they would make Novis a background queue,
   and argument serialization under AOT is the hard part. They can be added later without breaking
   changes.
3. **Queueing behind an active run:** not now. `OverlapPolicy` stays `Skip`/`Allow`.
4. **Misfire:** only `RunOnce` and `Skip`; no backfill. A scheduler option sets the misfire
   threshold (proposed default 1 minute): an occurrence the scheduler reaches later than that is
   handled by the job's `MisfirePolicy`; anything earlier simply runs late.
5. **Resume:** skips missed occurrences (`NextRunAt` reset), regardless of `MisfirePolicy`.
6. **Removed jobs:** each process registers a `JobServer` (id, roles, queues, job names, heartbeat)
   through `IJobStore.UpsertServerAsync`. A stored job that no live server lists is *orphaned*:
   the scheduler leaves it out of `GetDueAsync` (see the scheduler section), so its `NextRunAt`
   stays put and its `MisfirePolicy` applies if a worker comes back.
   `JobSummary.IsOrphaned` shows it, and `IJobManager.RemoveJobAsync` (`IJobStore.DeleteDefinitionAsync`)
   removes it; history is kept. Stale servers are removed by `RemoveStaleServersAsync`. The server id
   doubles as the claim's worker id. `NovisRoles` (`[Flags]`) is now a public enum.
7. **Configuration overrides:** section `Novis:Jobs:<name>` with the same keys as the attributes.
   `JobDefinition` does not record where values came from.
8. **History purging:** the Scheduler role purges on a timer; default retention 30 days. Duplicate
   purges from several schedulers are harmless.
9. **Per-run progress/log output:** out of scope for now; logging goes through `ILogger` with a
   run scope, plus OpenTelemetry.
10. **Store granularity:** one `IJobStore` (now 19 methods with the server registry), because
    advancing the schedule must update state and insert a run atomically. If it grows further,
    split off the read-only methods the dashboard uses.
11. **Task vs ValueTask:** `Task` for stores and APIs; `ValueTask` only for `IJobEventBus.PublishAsync`.
12. **Name:** still a working name; owner's call, nothing depends on it until packages ship.

### Open questions

1. ~~**Version skew between workers.**~~ Decided: workers claim only runs of their own jobs
   (`RunClaimRequest.JobNames`, the same list as `JobServer.JobNames`). A run of a job no live
   worker has waits on its queue. An EF adapter filters with `JobName IN (...)`; the list is
   small (one entry per job class).
2. ~~**Manual trigger of an orphaned job.**~~ Decided: refused. `IJobManager.TriggerAsync` checks the
   live servers first and returns `EnqueueResult.NoWorker`, so the dashboard can say why nothing
   ran. The check is not atomic with the enqueue; a server leaving in between only means the run
   waits on its queue, as any run of an orphaned job would.
3. **Option names and defaults** (misfire threshold, retention, lease duration, heartbeat interval,
   server staleness) are decided when the options classes are written with the scheduler.

## In-memory store (branch `in-memory-store`)

`InMemoryJobStore` and `InMemoryJobHistoryStore` in `Novis.Storage.InMemory`, inside the `Novis`
package (Design.md lists no separate package for it). Both are public so tests and single-process
hosts can use them directly; DI registration comes with the hosting code.

- **One lock per store** (`System.Threading.Lock`) around every operation. That makes each method
  trivially atomic, which is the point of the reference implementation; throughput is not a goal.
- **Stored values are immutable records**, so returning them from under the lock is safe. Server
  `Queues`/`JobNames` are copied on upsert, because callers pass their own lists.
- **Runs are normalized to pending** on enqueue (status, worker, lease and start time cleared), so
  a caller can't insert a run that looks claimed.
- **`TryAdvanceAsync`** returns `Conflict` for a missing or paused job as well as for a changed
  `NextRunAt`, and throws if the run belongs to another job. `LastScheduledAt` moves even when the
  run is skipped for overlap: the occurrence was handled.
- **Resuming** resets `NextRunAt` only when the job was actually paused, so a stray "resume" on a
  running job doesn't push its schedule.
- **An expired lease can still be renewed** until someone recovers the run (`RetryAsync` or
  `CompleteAsync` with the stale lease id); no one else holds it, and refusing would only make a
  slow worker abandon work it could finish. EF adapters should do the same.
- **`DeleteDefinitionAsync`** removes pending runs but leaves running ones; their worker finishes
  and calls `CompleteAsync` as usual.
- **History paging** orders by `CompletedAt`, then `RunId`, then `Attempt`, all descending. The
  continuation token is the last record's sort key (`ticks.runId.attempt`), so pages stay stable
  while new records arrive. A malformed token throws `ArgumentException`.
- **Ordering of list results** (definitions, states, servers by name; active runs by enqueue time)
  is deterministic, which tests and the dashboard both rely on.

Tests: `tests/Novis.Tests` (xUnit v3), 28 tests for both stores on net10.0 and net11.0, including
concurrent schedulers racing for one occurrence and 20 workers claiming 200 runs with no duplicates.
CI runs `dotnet test` after the build.

## Scheduler (branch `scheduler`)

The Scheduler role: `JobScheduler` (one poll, deterministic under a `TimeProvider`) and
`JobSchedulerService` (a `BackgroundService` that polls it), both internal. The only new public type
is `NovisSchedulerOptions`. DI registration (`AddNovis`) comes with the worker and hosting code, so
the scheduler can't be wired up from outside yet.

**Dependencies.** `Novis` now references Cronos 0.13.0, `Microsoft.Extensions.Hosting.Abstractions`
and `Microsoft.Extensions.Options` (10.0.x for both target frameworks). Tests use
`Microsoft.Extensions.TimeProvider.Testing`.

**Each poll:**
1. **Due occurrences.** Reads definitions and live servers, keeps jobs that have a cron, a live
   worker (`Worker` role, heartbeat within `ServerTimeout`) and a valid schedule, and asks
   `GetDueAsync` for those only. For each due job it computes the next occurrence after *now* and
   calls `TryAdvanceAsync` with a run for the due occurrence:
   - `NextRunAt` null (new, changed, resumed): only the next occurrence is stored, no run.
   - Late by at most `MisfireThreshold`: one run for the stored occurrence. Occurrences between it
     and now are coalesced, so a job gets at most one run per poll.
   - Later than that: `RunOnce` creates one run for the stored (first missed) occurrence; `Skip`
     creates none. Either way the schedule continues after now.
   - Run ids are `Guid.CreateVersion7(now)`; `DueAt = ScheduledFor = occurrence`.
2. **Expired leases.** Each run whose lease expired is recorded as an `Abandoned` attempt (error type
   `Novis.LeaseExpired`), then retried with the job's backoff if attempts remain, or completed if
   not, or if cancellation was requested, or if the job was deleted.
3. **Housekeeping**, every `HousekeepingInterval` (first poll included): removes servers silent for
   `ServerTimeout` and purges history older than `HistoryRetention`.

The poll returns `true` when a batch was full, and the service then polls again without waiting.
A failed poll is logged and retried after `PollInterval`.

**Defaults** (open question 3 from the contracts round, for the scheduler's part): poll 1 s, batch
100, misfire threshold 1 min, server timeout 1 min, history retention 30 days, housekeeping 5 min.
Options are validated when the scheduler is created (`OptionsValidationException`).

**Contract change: `GetDueAsync` takes the job names to consider.** Orphaned jobs and jobs with
an invalid schedule stay due indefinitely. Returned by the store, they could fill every batch and
starve every other job, and make the loop spin. The scheduler now passes the jobs it can actually
schedule, the same way workers pass theirs to `ClaimAsync`.

**Retry backoff** (`RetryBackoff`, shared with the worker later): attempt *n* waits
`InitialDelay × BackoffMultiplier^(n−1)`, capped at `MaxDelay` (no cap when `MaxDelay` is zero),
without overflowing.

**Telemetry.** Counters on the `Novis` meter: `novis.scheduler.runs.enqueued`,
`novis.scheduler.occurrences.skipped` (tag `novis.reason`: `overlap` or `misfire`),
`novis.scheduler.leases.recovered` (tag `novis.retried`), all tagged with `novis.job.name`. The
meter is static rather than from `IMeterFactory`; revisit with DI registration. No activities yet:
a span per poll is noise, and the interesting spans (job runs) belong to the worker.

**Logging** uses source-generated `[LoggerMessage]` methods (AOT-friendly), event ids 1000–1021.
An invalid or occurrence-less schedule is logged once per job and schedule, not every poll.

**Not yet:**
- The scheduler doesn't publish `IJobEventBus` events. There's no in-memory bus yet, and the
  dashboard is the only consumer.
- Definitions and servers are read on every poll (two extra store reads per second per
  scheduler). Fine in memory; the EF adapter may want a short cache.
- A failing store is retried every `PollInterval` with an error log each time; no backoff.

Tests: `tests/Novis.Tests/Scheduling`, 25 tests covering first computation, due runs, coalescing,
both misfire policies, overlap, orphaned and stale or non-worker servers, manual-only jobs, time
zones across daylight saving (Europe/Stockholm), invalid cron and time zone, two schedulers racing,
full batches, lease recovery with backoff, last attempt, cancellation and deleted jobs,
housekeeping intervals, option validation, and the backoff formula.

## Worker and hosting (branch `worker`)

The Worker role, server registration, and `AddNovis`, so a host can now run all three roles:

```csharp
builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddJob<SendDigestJob>());
```

**Public surface added:** `AddNovis`, `NovisBuilder` (`AddJob<TJob>()`, `UseInMemoryStore()`,
`Services`), `NovisOptions` (`ServerId`, `Roles`, `HeartbeatInterval`), and `NovisWorkerOptions`
(`Queues`, `MaxConcurrency`, `PollInterval`, `LeaseDuration`, `LeaseRenewalInterval`). Everything else
is internal.

**Roles from configuration.** All three hosted services (server heartbeat, scheduler, worker) are
always registered and return at once when their role is off, so `NovisOptions.Roles` can come from
configuration. The scheduler resolves `JobScheduler` only when its role is on, so a process without
the role never validates scheduler options.

**Job registration.** `AddJob<TJob>()` reads the class's `[Job]` or
`[RecurringJob]` attribute and builds the definition: the name defaults to the class name, and
`MaxAttempts > 1` gets a default backoff of 10 s × 2ⁿ capped at 10 min, since the attribute can't
express it. Jobs are created with `ActivatorUtilities.CreateFactory` (constructor injection, no DI
registration needed). `TJob` is annotated `[DynamicallyAccessedMembers(PublicConstructors)]`, so
this stays trim- and AOT-safe. Duplicate names fail when the catalog is built. Configuration
overrides (`Novis:Jobs:<name>`) came later, on branch `schedule-overrides`. The source generator
(branch `source-generator`) calls `AddJob<TJob>()` for every job class, so this stays the one runtime path.

**Server registration.** Every process with any role upserts its `JobServer` (roles; queues and job
names only for workers) every `HeartbeatInterval` (15 s), and removes it on shutdown.

**Worker loop.** It publishes the catalog's definitions first (retrying if the store is down), then
claims runs: it waits for one free slot (`MaxConcurrency`, default 10), takes every other free slot
too, and claims that many runs of its own jobs from its queues. When it claims fewer runs than it
has free slots, it waits `PollInterval` before claiming again.

**Executing an attempt** (`RunExecutor`):
- A fresh DI scope per run. The job's token combines the run's timeout, manual cancellation, a lost
  lease, and the end of the shutdown grace period.
- The lease is renewed every `LeaseRenewalInterval` (10 s; must be below `LeaseDuration`, 30 s).
- `CancellationRequested` from a renewal cancels the job but keeps renewing until it stops, so the
  run isn't recovered as abandoned while it winds down. `Lost` cancels the job and discards its
  result: no history record and no complete or retry, because someone else owns the run.
- Outcomes: no exception → `Succeeded`. Cancelled on request → `Cancelled`, not retried. Timeout →
  `TimedOut`, retried per policy. Other exception → `Failed`, retried per policy; the error keeps
  the exception type, message and full text.
- History is written first, then complete or retry, without a cancellation token so the result
  lands even during shutdown. If that fails, the lease expires and the scheduler recovers the run.
- A run claimed with `CancellationRequested` is recorded as `Cancelled` with no `StartedAt`, without
  executing. A run whose job isn't registered (catalog and claim disagree) is recorded as `Failed`
  with `Novis.JobNotRegistered`.

**Shutdown.** The worker stops claiming and lets running attempts finish until the host's shutdown
timeout (30 s by default) ends; then their token is signalled. An attempt cut off that way is recorded as
`Cancelled` and requeued at once as a new attempt **regardless of `MaxAttempts`**: shutdown isn't
the job's fault. Consequence: a run's attempt number can exceed `MaxAttempts` across shutdowns.
`IJob`'s docs describe this.

**At-least-once.** If a worker loses its lease after the job has finished but before recording,
the scheduler may already have retried the run, so the job can run twice. The worker's history
record for that attempt overwrites the scheduler's `Abandoned` one. Jobs should be idempotent.

**Telemetry.** An activity `novis.job.run` per attempt (tags `novis.job.name`, `novis.run.id`,
`novis.run.attempt`, `novis.run.outcome`; error status unless succeeded), the counter
`novis.worker.attempts.completed` and the histogram `novis.worker.attempt.duration` (seconds), both
tagged with job name and outcome. Log event ids 2001–2201.

**Not yet:**
- ~~`IJobMonitor`/`IJobManager` implementations.~~ Done on branch `schedule-overrides`, below.
- ~~Configuration overrides of job definitions.~~ Done on branch `schedule-overrides`, below.
- ~~Event bus publishing.~~ Done on branch `event-store`, below.
- A clear startup error when no store is configured (today it's a DI resolution error).
- Worker options are validated when the worker is constructed, even if the Worker role is off.

Tests: registration and catalog (5), `RunExecutor` under a fake clock (9: success with scope
disposal, failure and retry, last attempt, cancelled before start, lease renewal and cancellation
via heartbeat, timeout, lost lease, shutdown requeue, unregistered job), and real-time host tests
(3: a recurring job scheduled, executed and recorded end to end; shutdown waiting for a running
attempt; a process without the Worker role running nothing).

## Event store (branch `event-store`)

Implements [docs/design/dashboard-communication.md](design/dashboard-communication.md), option C1:
an event log in the store, written in the same transaction (lock) as every state change, read by
one poller per process.

**What was built:**
- **State events.** `InMemoryJobStore` appends a `JobEvent` under its own lock for every state
  change; `IJobStore`'s docs list which method writes which kind. No event is written for lease
  renewals, heartbeats, schedule advances without a run, skipped overlaps, or no-op calls
  (unchanged definitions, pausing a paused job, a repeated cancel request).
- **`IJobEventStore`** (read side plus output): `ReadAfterAsync`, `GetLastPositionAsync`,
  `AppendOutputAsync`, `GetOutputAsync`, `PurgeAsync`. The in-memory implementation is
  `InMemoryJobStore.Events`, so the two always share one log.
- **Poller and bus.** `JobEventBus` is a hosted `IJobEventBus` that reads the log every
  `NovisOptions.EventPollInterval` (0.5 s) in processes with the Worker or Dashboard role, and fans
  out to subscribers.
- **Cancel via events.** The worker follows the bus for `RunCancellationRequested` and cancels
  matching runs at once (`RunExecutor.TryCancel`), including during the shutdown grace period.
  Lease renewal still delivers the request if the event is missed.
- **Live output:** log capture and `JobContext.ReportProgress`, with limits (below).
- **Retention:** `NovisSchedulerOptions.EventRetention` (1 h) and `OutputRetention` (24 h), purged
  by the scheduler's housekeeping.

**Deviations from the note and new decisions:**
1. **Output is its own record, not `JobEvent` kinds.** `JobRunOutput` (sequence, run, attempt,
   time, kind `Log`/`Progress`, level, category, message, percent) lives in its own collection with
   its own sequence. The bus streams state events only. A run page polls
   `GetOutputAsync(runId, afterSequence)`; merging that into SSE is the dashboard's job. This keeps
   the global log small, which is what the note's split was for.
2. **`IJobEventBus` is subscribe-only:** `SubscribeAsync(long? afterPosition)`. `PublishAsync` is
   gone, because every event is written by the store with its state change. There's no separate
   in-memory bus either: the in-memory store has its own log, so the same poller serves
   single-process hosts.
3. **`IJobEventStore.GetLastPositionAsync`** was added so a poller and "from now" subscribers know
   where to start.
4. **Store contract changes:** `CompleteAsync` and `RetryAsync` take the attempt's `JobRunOutcome`,
   so the store can write `RunCompleted` or the new `RunRetrying` event in the same lock.
   `JobEvent` is now an init-property record with `Position`, `Attempt` and `WorkerId`.
5. **Event timestamps come from the store.** `InMemoryJobStore(TimeProvider)` timestamps events;
   decisions still use caller-supplied times. Purging compares these timestamps.
6. **Gaps** (the note's main risk). `EventLogReader` follows the log in position order. When the
   next position is missing, it holds back for 2 s (`JobEventBus.GapTimeout`), then treats the
   position as rolled back or purged and moves on. Catch-up reads for a subscriber stop at the
   poller's position, where gaps are already resolved. Tests use a fake log that commits positions
   out of order (`EventLogReaderTests`). Each future adapter needs its own test that concurrent
   writers never make a reader skip a committed event; the in-memory store can't produce gaps.
7. **Slow subscribers** are never waited on: each has a 10,000-event buffer, and on overflow its
   stream ends with `InvalidOperationException`, so it subscribes again from its last position. The
   worker's cancel watcher does that automatically.
8. **How log capture works.** `RunOutputLoggerProvider` (alias `NovisRunOutput`) is added by
   `AddNovis`. The run's collector flows with the job's async execution (`AsyncLocal`), so entries
   from any logger used while the job runs are captured, including libraries and the job's
   constructor, and still reach the host's other providers. The host's logging filters apply: with
   a global minimum of `Warning`, only warnings and above are captured. Novis's own log entries are
   written outside that flow, so they're never run output.
9. **Limits**, all in `NovisWorkerOptions`:
   - `OutputMinimumLevel`, default `Information`.
   - `MaxOutputLinesPerFlush` (100 per `OutputFlushInterval` of 1 s). This is the note's "per
     batch" cap: excess lines are dropped and one marker line per flush counts them.
   - `MaxOutputLinesPerRun` (1,000 per attempt). Excess lines are dropped and counted in one marker
     at the end of the attempt.
   - Progress is coalesced to one entry per flush, and the latest wins.
   - Output writes are best effort: a failed write is logged and lost, and never affects the run.
   - `CaptureOutput = false` turns capture off; `ReportProgress` is then a no-op.
10. **`ReportProgress(percent, message)`** validates 0–100 (or `null` for unknown), and does nothing
    on a `JobContext` built outside a worker, so jobs stay unit-testable.

**Not yet:**
- An explicit signal that a reader has fallen behind the retention. Today it waits once at the
  first missing position, skips it, and should reload its view; the dashboard will need to detect
  this (for example, when the first event read is far beyond its position).
- SSE endpoints and the dashboard itself (`IJobMonitor`/`IJobManager` are implemented on branch `schedule-overrides`).
- Faster wake-ups (C2/C3).

Tests (20 new, 90 in all, each on net10.0 and net11.0):
- **Event log:** one event per state change and none for no-ops, dense positions, paging, output
  per run, purge by separate cutoffs.
- **Gap handling:** hold at a gap, a gap filled later, timeout skip, consecutive gaps.
- **Bus:** subscribe from now, catch up from a position then continue live.
- **Executor:** output capture from `Information` up, capture off, per-flush and per-run limits
  with markers, progress coalescing, `TryCancel`.
- **Host:** cancellation delivered through the event log with lease renewal set to 1 minute, and
  output plus events end to end.
- **Scheduler:** housekeeping purges events and output.

## Schedule overrides from the dashboard (branch `schedule-overrides`)

Lets the dashboard edit a recurring job's schedule ("Edit schedule" on the job page). To make that
possible, this branch also implements `IJobManager`, `IJobMonitor`, and configuration overrides,
which until now existed only as interfaces or plans.

**Precedence: dashboard override > configuration (`Novis:Jobs:<name>`) > attribute.**
- **Attribute and configuration** merge into the `JobDefinition` the worker publishes, as before.
  Configuration is applied when the job catalog is built (`JobConfiguration`). It covers the
  attribute's keys: `Cron`, `TimeZone`, `Queue`, `Description`, `Overlap`, `Misfire`, `MaxAttempts`,
  `TimeoutSeconds`. Values are read key by key, without the reflection-based binder, so it stays
  AOT-safe. Invalid values (cron, time zone, enum names, numbers) fail at startup with the
  configuration path in the message. `MaxAttempts` from configuration keeps the job's backoff, or
  gets the default backoff if it had none. Configuration may give a `[Job]` a cron, which makes it
  recurring.
- **The dashboard override** is a `JobScheduleOverride` (`Cron?`, `TimeZoneId?`, `SetAt`) on
  `JobState`, never on the definition, so workers republishing definitions on every start can't
  clear it. Either part may be `null`, meaning "the job's own"; a time-zone-only change works.
  Because `null` means "not overridden", forcing UTC over another zone takes `"UTC"`.
- **`JobSchedule.Effective(definition, state)`** combines them. It's used by the scheduler, by the
  store when deciding whether a republished definition changed the schedule, and by `JobSummary`.

**Taking effect.**
- `IJobStore.SetScheduleOverrideAsync` sets or clears the override, resets `NextRunAt` to `null`,
  and writes the new `ScheduleChanged` event in the same lock. The scheduler then computes the next
  occurrence from the new schedule, so it applies from the next occurrence and a run in progress is
  unaffected. Resetting when there is no override is a no-op: no event, and still `Ok`.
- `UpsertDefinitionsAsync` now compares effective schedules. A code or configuration change
  hidden by the override (for example a new cron while the override sets a cron) no longer resets
  `NextRunAt`; one it doesn't cover (a new cron under a time-zone-only override) does.
- **The scheduler now reads states too** (one more store read per poll), because the effective
  schedule depends on them. It recomputes from the due state itself, which is fresher. A side
  effect: an override can fix a cron that is broken in code, and the job gets scheduled.

**API.**
- `IJobManager.SetScheduleAsync(job, cron?, timeZoneId?)` and `ResetScheduleAsync(job)` return a
  `ScheduleChangeResult` (`ScheduleStatus` and a message for the user):
  - `Ok`;
  - `JobNotFound`;
  - `NotRecurring`: a `[Job]` with no schedule in code or configuration. Refused for now, so a
    dashboard can't silently turn a manual job into a scheduled one;
  - `InvalidCron`: Cronos with seconds;
  - `UnknownTimeZone`;
  - `NothingToSet`: both blank; use reset instead.

  Input is trimmed, and a new override replaces any previous one.
- `IJobMonitor.PreviewSchedule(cron, timeZoneId, count)` validates and returns the next 1–100
  occurrences from now, through the same `CronSchedules` code the scheduler uses, so previews follow
  daylight saving exactly as runs will. It is synchronous because it needs no store. It serves both
  the edit dialog (before saving) and a job's upcoming runs (pass `JobSummary.Schedule`).
- `JobSummary` gained `Schedule` (effective), `ConfiguredSchedule` (code and configuration), and
  `IsScheduleOverridden` (the "edited" tag).

**`IJobManager`/`IJobMonitor` implementations** (`Novis.Management`, registered by `AddNovis`):
- Commands are single store writes.
- `TriggerAsync` refuses with `NoWorker` unless a live worker (heartbeat within the scheduler's
  `ServerTimeout`) lists the job.
- `GetJobsAsync` joins definitions, states, the latest history record, and orphan status.
- `GetServersAsync` returns live servers only.

**Follow-ups:**
- **Who changed it.** `JobScheduleOverride` has no actor yet, because there's no dashboard sign-in.
  When there is, add an `Actor` (or `SetBy`) property next to `SetAt`; it's an init-only record
  property, so adding one isn't a breaking change.
- `CronSchedules` caches parsed schedules without a bound. That's fine for the handful of schedules
  per process, but a dashboard previewing many typed-in expressions adds entries.
- Pause/resume are unchanged, and resume still skips missed occurrences.

Tests (12 new, 102 in all, each on net10.0 and net11.0):
- **Schedule overrides:**
  - precedence: attribute, then configuration, then the dashboard;
  - a time-zone-only override;
  - republishing never clobbers the override, and resets `NextRunAt` only when the effective
    schedule changes;
  - set and reset clear `NextRunAt` and write `ScheduleChanged`, and a no-op reset writes nothing;
  - the scheduler follows the override, including over a broken cron in code;
  - every validation error, changing nothing;
  - the preview across the Europe/Stockholm daylight saving change, and preview input errors and
    limits.
- **Manager and monitor:** trigger with and without a live worker, pause, resume, cancel and remove.
- **Configuration:** overrides of every key, and errors for invalid values.

## Dashboard, first version (branch `dashboard`)

**Package name: `Novis.Dashboard.Server`, not `Novis.Dashboard` as in Design.md** (renamed on branch
`rename-dashboard-server`, before anything was published). The name says which host the package is
for. The planned WASM shell can then be `Novis.Dashboard.WebAssembly`, and the shared pages
`Novis.Dashboard.Components`, matching ASP.NET Core's `Components.WebAssembly` /
`Components.WebAssembly.Server`. The namespace follows the package name, as the EF provider packages
do. The pages and `IJobDashboardClient` stay in this package until the WASM work needs them shared;
moving them then will change their namespace once more.

`Novis.Dashboard.Server`, a Razor class library with a Blazor Server dashboard: the overview and job
pages from the approved design, pause and resume, Run now, Cancel run, and Remove job, all live.
**The schedule editor is left for the next PR**, to keep this one reviewable; its back end
(`SetScheduleAsync`, `PreviewSchedule`) is already merged.

**Hosting.**
- `AddNovisDashboard(options)` registers the services and turns on the process's Dashboard role, so
  the event poller runs. The host still calls `AddNovis` with the same store as the workers.
- `MapNovisDashboard("/novis")` serves the dashboard as **its own Blazor app in a branch of the
  pipeline** (`app.Map`), with its own HTML document, router, `<base href>`, circuit
  (`/novis/_blazor`), and stylesheet. A host that has Blazor pages of its own isn't affected, the
  base path is configurable, and the dashboard's CSS can't leak into the host.
- **The host's endpoint is cleared at the start of the branch.** In a `WebApplication` the host's
  `UseRouting` runs before `app.Map`, so a host route (a catch-all, a Razor components page, a
  method-mismatch 405) can already be the request's endpoint for `/novis/_blazor/negotiate`. The
  branch's own `UseRouting` keeps an endpoint that is already set, so the dashboard's hub was never
  reached (#25). The branch sets the endpoint to null and clears the route values first.
  `HostingTests` cover a host with its own Razor components, antiforgery and status-code re-execute.
  Embedding the pages in the host's own routing instead is #24.
- **Blazor's framework script.** `_framework/blazor.web.js` comes from the host's static web
  assets, which the SDK only includes for projects it sees as Blazor apps. The package ships
  `buildTransitive/Novis.Dashboard.Server.props`, which sets `RequiresAspNetWebAssets=true` for the
  installing app. A project reference must import that file (the sample does). If the host has no
  static-assets manifest, the pages still render but can't go live, and a startup warning says
  why: the dashboard skips `MapStaticAssets` instead of crashing the host.
- **Styles** are one stylesheet embedded in the assembly and served by the dashboard at
  `novis-dashboard.css`, with an ETag, a long cache lifetime, and a content-hash query string.
  Nothing comes from a CDN. Fonts are Inter and JetBrains Mono **when installed**, otherwise the
  system stacks; no font files ship, for size. All classes are prefixed `nv-`.
- **Tokens** follow the design: ground, surfaces, ink, the indigo accent, and the four status
  colors. A dark token set exists behind `data-theme="dark"` but isn't switched on or reviewed. One
  change from the design: the log timestamp grey became `#8291A8`, because the design's `#64748B` on
  the dark log panel is 3.9:1, below 4.5:1.

**Access** (`NovisDashboardOptions`):
- The `Authorize` callback wins over the `AuthorizationPolicy` name.
- Otherwise anonymous users are allowed **only in Development** (`AllowAnonymous` overrides that),
  and any signed-in user may see the dashboard.
- The check runs as middleware in the dashboard's branch, so it also guards the live connection.
  Refusals send a challenge or forbid when the host has an authentication scheme, else 401 or 403.
- Hosts that add authentication themselves call `MapNovisDashboard` after it.

**Error details.** `ShowErrorDetails` (default: Development only) controls stack traces. The
in-process client removes `JobError.Details` before anything reaches a component, so an HTTP client
can apply the same rule on the server later. Exception type and message are always shown.

**Components and data.**
- **`IJobDashboardClient`** (public) is everything the components read and do. The in-process
  implementation wraps `IJobMonitor`, `IJobManager`, `IJobEventBus` and `IJobEventStore`; the HTTP
  implementation for the WASM shell will slot in here.
- **`DashboardData`** builds view models (job status, run strips, failure streaks, 24-hour counts).
  Page components hold no query logic, and it can be tested on its own.
- **Live updates** (`LivePage`):
  - Once interactive, a page follows the event bus and reloads at most once a second after a
    relevant event.
  - It also reloads every 2 s while a run is active, because progress and output aren't events,
    and every 15 s otherwise, because heartbeats aren't either.
  - It re-renders every second, so relative times and elapsed times move.
  - The pill starts as "Connecting" (also what a prerendered page shows, so a circuit that never
    connects doesn't claim to be live), turns to "Live" once the page subscribes, and to
    "Reconnecting" when the subscription fails.
  - Prerendering doesn't start these loops.
- **Run output** on the job page is read incrementally by run id (`GetOutputAsync` after the last
  sequence), keeps the last 500 lines, and ignores output from earlier attempts. The log panel stays
  scrolled to the newest line with `flex-direction: column-reverse`, so no JavaScript is needed.
- **Status of a job**, in order:
  - "Paused" (or "Paused · running");
  - "No worker";
  - "Running";
  - then from the last run: "Failing" (failed, timed out, or abandoned), "Succeeded",
    "Cancelled", or "Not run yet".

  "Needs attention" lists jobs that failed at least twice in a row and orphaned jobs; the latter
  can be removed after a confirmation step.
- **Schedules in plain words** (`CronText`): every N seconds, minutes or hours; hourly at :MM;
  daily, weekdays, weekends, a weekday, or a day of the month at a time. Anything else reads
  "Custom schedule", and the expression is always shown under it.
- **Times** are shown in `DisplayTimeZone` (default: the server's local zone), because a Blazor
  Server page doesn't know the browser's zone without JavaScript. The job page names the zone.

**Departures from the design:**
- **Runs** isn't in the nav (there's no runs page yet). Jobs and Workers link to the overview's
  sections, and the top-bar search filters the jobs table (`?q=`).
- **Edit schedule** isn't shown yet (next PR). The schedule card says "edited" with when, or
  "From code: [RecurringJob]". It can't tell configuration from code yet.
- **The recent-runs strip** has no "skipped" bars: occurrences skipped for overlap aren't recorded
  anywhere. The trigger column shows "Schedule" or "Run now"; "Overlap skip" needs the same record.
- **The figures** count attempts in the last 24 hours (a retried run counts each attempt), from up
  to 10,000 history records.
- **"Last 24 hours"** is fixed; the design's period button isn't there yet.
- **`Tone` and `RunBar` are public** because Razor components (always public) take them as
  parameters. They're hidden from IntelliSense and aren't supported API.
- **Blazor Server isn't AOT-compatible**, so `Novis.Dashboard.Server` sets `IsAotCompatible=false`. The
  core `Novis` package stays AOT-compatible.

**Sample.** `samples/Novis.Samples.Dashboard` runs all roles in one process on the in-memory store,
because there's no shared store yet. Its README shows the intended two-process split (a worker
service with `Scheduler | Worker`, an admin app with `Dashboard`), which becomes configuration
once the EF Core adapter exists.

**Follow-ups:**
- The schedule editor (side panel, presets, cron input, time zone picker, preview, reset).
- A runs page.
- A period picker.
- The browser's time zone.
- Recording skipped occurrences.
- Reviewing the dark theme.
- The HTTP endpoints, typed client, and WASM shell (layers 2 and 3).

Tests: `tests/Novis.Dashboard.Server.Tests`, 50 tests, each on net10.0 and net11.0.
- **bUnit, overview:** figures and the 24-hour window, the jobs table (plain-words schedule,
  "edited" tag, next run, strip, status), the pause switch and its ARIA state, filter tabs and
  search, "Needs attention" with Remove, and running progress.
- **bUnit, job page:** the paused banner and resume, Run now messages, the live run card (attempt,
  progress, output, attempt filtering, Cancel), the last error with details, the side column, and
  an unknown job.
- **Unit:** `CronText`, formatting, the access rules, error-detail redaction, and the Dashboard role.
- **Integration:** a real Kestrel host with the dashboard under a custom base path, the
  stylesheet, nothing outside the base path, 401 for anonymous users in Production (including the
  live connection), and the callback.

## Schedule editor (branch `schedule-editor`)

The Edit schedule panel from the approved design (page 3). The job page's **Edit schedule** button
and the schedule card's **Edit** link open it; only recurring jobs have them, as the back end refuses
to give a schedule to a job without one.

**The panel.**
- **Tabs** Simple and Cron expression. It opens on Simple with the matching preset selected when the
  schedule is one a preset makes, otherwise on Cron expression with the expression as it is.
- **Presets** are radio buttons in cards (`SchedulePresets`), each showing its cron:
  - every N minutes, from intervals that divide the hour (1, 2, 3, 4, 5, 6, 10, 12, 15, 20 or 30), so
    runs stay evenly spaced;
  - every hour, at a minute past the hour;
  - every day, weekdays, or one day a week, at a time of day.

  The selected card shows inputs for its values, each preset keeps its own, and the cron is rebuilt
  as they change. Matching is strict (seconds `0`, no day of month or month, the preset's own
  forms such as `1-5` or `MON-FRI`), so a preset never misreads an expression.
- **One expression.** Both tabs edit the same expression: switching to Cron shows what the preset
  built, and switching back selects the preset it matches. When none matches, no preset is selected,
  a note says so, and saving keeps the expression.
- **Cron input:** monospace, with field labels (second to weekday) and below it, live, the plain-words
  reading or the back end's validation message.
- **Time zone** is a text input with suggestions (`<datalist>`), not a `<select>`. Windows lists one
  IANA id per Windows zone (W. Europe Standard Time is only Europe/Berlin), so a fixed list would
  leave out zones the scheduler accepts, such as Europe/Stockholm. The suggestions come from
  `IJobDashboardClient.GetTimeZoneIdsAsync`, plus the job's own zone. An unknown zone is reported
  when the input changes, not on every keystroke.
- **Preview:** the next 5 runs from `PreviewScheduleAsync`, in the schedule's own time zone (named
  under the list), with weekdays. It updates as anything changes, and a slower answer never
  overwrites a newer one (for the HTTP client to come).
- **Info box:** what an override means, and **Reset to code schedule** when the job is edited.
  "Code" includes configuration (`Novis:Jobs:<name>`): it shows `ConfiguredSchedule`.

**Saving.**
- Save checks the inputs again first; errors stay next to their inputs (`aria-invalid`,
  `aria-describedby`), and the back end's refusals show the same way. An unexpected one, such as an
  unknown job, shows as an alert in the panel.
- Saving the current schedule unchanged writes nothing.
- Saving exactly the code schedule **resets** instead of storing an override equal to it, so the job
  stops showing "edited" and follows the code again.
- Otherwise it stores both the cron and the zone (never `null` for "keep the job's own"), so the
  schedule saved is exactly the one previewed.
- After a save or reset the panel closes and the page says what happened. The `ScheduleChanged`
  event updates every open page: the job page and the overview's "edited" tag.

**Accessibility, without script of our own.**
- `role="dialog"`, `aria-modal`, labelled by its heading and described by the job name.
- **Focus** moves to the active tab on open, and back to the button or link that opened it on
  close, with Blazor's `ElementReference.FocusAsync`. That's the interop Blazor already ships.
- The page behind is **`inert`**: the job page's `<main>`, and the top bar through a scoped
  `DialogState` the layout watches. Two focus guards around the panel wrap Tab and Shift+Tab.
- **Escape**, Cancel, the close button and a click on the backdrop close it.
- **Tabs** follow the tab pattern: `tablist`/`tab`/`tabpanel`, a roving `tabindex`, and arrow keys,
  Home and End.

**Departures from the design:**
- **Daylight-saving note.** It now says what Cronos does: a time the clocks skip runs when they
  jump (02:30 runs at 03:00, not 03:30), and a daily run in the repeated hour runs once. Interval
  schedules run in both copies of the hour. Zones without daylight saving say so instead.
- **Presets have inputs.** The design's presets were fixed (every 15 minutes, daily at 06:00).
  Each takes its interval, minute, time or weekday.
- **No "Overlap skip" or other new trigger.** Unchanged from the first dashboard PR.

**Sample.** `send-sales-report` (weekdays at 06:00, Europe/Stockholm) opens on the Weekdays preset.

Tests: `EditScheduleTests` (bUnit, on the job page) and `SchedulePresetTests`, 41 more, each on net10.0
and net11.0.
- Opening on the matching preset, with its values.
- Opening on Cron for other expressions.
- Switching tabs and arrow keys.
- A custom expression shown on Simple.
- Invalid cron and unknown time zone, reported on their inputs and not saved.
- Zone suggestions and the daylight-saving note.
- The preview following presets and zones.
- Saving, including back to the code schedule, unchanged, and a refusal.
- Reset, and when it's offered.
- Cancel, Escape, the focus guards, and focus returning to the opener.
- No editor for jobs without a schedule.
- Preset matching and building.

## EF Core store (branch `ef-core-store`)

`IJobStore`, `IJobEventStore` and `IJobHistoryStore` on Entity Framework Core 10, for SQL Server,
PostgreSQL and SQLite, so a worker service and an admin app (Dashboard role only) run as separate
processes against one database.

**Packages.** Design.md lists one package, `Novis.EntityFrameworkCore`. There are four:

| Package | Contents | Depends on |
|---|---|---|
| `Novis.EntityFrameworkCore` | The stores, the model, `MigrateNovisDatabaseAsync`, `GetNovisMigrationScript` | EF Core Relational |
| `Novis.EntityFrameworkCore.SqlServer` | `UseSqlServerStore`, migrations, claim SQL | EF Core SQL Server |
| `Novis.EntityFrameworkCore.PostgreSql` | `UsePostgreSqlStore`, migrations, claim SQL | Npgsql EF Core |
| `Novis.EntityFrameworkCore.Sqlite` | `UseSqliteStore`, migrations | EF Core SQLite |

EF Core migrations are provider-specific, and their model snapshots call the provider's own APIs,
so each provider's migrations must live in an assembly that references that provider. One package
would force SqlClient, Npgsql and native SQLite on every host. The provider packages see the core
package's internals (`InternalsVisibleTo`), so the model and the context stay internal; ship the
four with matching versions. `tools/Novis.EntityFrameworkCore.Design` is the `dotnet ef` startup
project, and `dotnet-ef` is a local tool (`dotnet-tools.json`). How to add a migration is in
[the package README](../src/Novis.EntityFrameworkCore/README.md).

**Decisions:**
1. **Novis's own `DbContext`, not the host's model.** Tables in schema `novis` (prefix `Novis` on
   SQLite), its own migrations and its own history table `novis.__NovisMigrationsHistory`. A
   `modelBuilder.AddNovis()` for the host's context was not built: Novis needs its own short
   transactions and raw SQL for claiming, and it would tie Novis upgrades to the host's migrations
   (every Novis update would need a host migration). It can be added later without changing the
   tables.
2. **Schema creation and upgrades: shipped migrations, per provider.** Three ways to apply them:
   `MigrateNovisDatabaseAsync()` at deployment (recommended), `MigrateOnStartup = true` (runs before
   Novis's own hosted services; the sample uses it), or `GetNovisMigrationScript()` for a DBA (an
   idempotent script on SQL Server and PostgreSQL; EF Core can't write idempotent scripts for
   SQLite). EF Core takes a migration lock, so processes starting together are safe (tested with
   three hosts on SQLite). `EnsureCreated` isn't offered: it can't upgrade. Tests create their
   databases through the migrations, and a test fails while the model and the migrations differ.
3. **Tables.** `Jobs` holds a job's definition and state in one row (the override's three columns
   included), so the compare-and-swap and the overlap check lock one row. Then `Runs`, `Events`,
   `RunOutput`, `History`, `Servers`, and `Counters` (the event log's last position).
   - Instants are stored in UTC as the provider's date-time type (`datetime2`,
     `timestamp with time zone`, text on SQLite), so they compare and sort in the database on all
     three. PostgreSQL keeps microseconds, not .NET's 100 ns ticks.
   - Durations are stored as ticks: SQL Server's `time` stops at 24 hours.
   - Names compare ordinally, as in the in-memory store: a binary collation on SQL Server
     (`Latin1_General_100_BIN2`), `"C"` on PostgreSQL, and an ordinal comparer in EF Core's change
     tracker (its SQL Server provider compares string keys case-insensitively).
   - `History` has an identity `Id` that orders ties in paging; the continuation token is
     `completedAt.id`.
4. **Atomicity.** Every method is one transaction, and conditions are conditions of `UPDATE`s,
   not read-then-write:
   - `TryAdvanceAsync`: one `UPDATE … WHERE Name = @job AND NOT IsPaused AND NextRunAt = @expected`
     (null-safe). Zero rows is `Conflict`.
   - No self-overlap: the compare-and-swap (or, for `TryEnqueueAsync`, a no-op `UPDATE`) locks the
     job's row, so enqueues of one job take turns at the "any active run?" check. A filtered unique
     index (`UX_Runs_ExclusiveJob`, one `IsExclusive` run per job) backs it up in the database.
   - Leases: `RenewLeaseAsync`, `CompleteAsync` and `RetryAsync` are `UPDATE`/`DELETE … WHERE Id
     AND Status = Running AND LeaseId = @lease`; the lease id is the fencing token.
   - Claiming locks the rows it takes (decision 6), then marks them running with a new lease each.
   - Events are inserted in the same transaction as the change (decision 5).
   - Upserts (definitions, servers, history records) that lose an insert race to another process
     retry the whole write, which then updates. Rows are written in name order, and every write
     locks job, then runs, then the counter, so Novis's writes don't deadlock each other.
   - The host's execution strategy (`EnableRetryOnFailure`) wraps every write transaction. As with
     any EF Core retry, a commit whose acknowledgement is lost can run twice.
5. **Event positions are taken in commit order, so readers never see a gap.** This was the design
   note's main risk. A write transaction takes its positions as its last step, by incrementing the
   `events` row of `Counters`. That row stays locked until the commit, so the next writer gets the
   next position only after this one's events are visible, and a rollback takes its increment back.
   The log has no holes, `ReadAfterAsync` is a plain range read on the primary key, and
   `EventLogReader`'s 2 s hold at a gap only matters where events were purged.
   - Considered instead: identity positions plus the reader's gap hold (a transaction slower than
     the hold loses its event for live readers), and reading up to a provider-specific safe point
     (PostgreSQL's transaction snapshots; SQL Server has no clean equivalent).
   - Cost: event-writing commits are serialized on one row, for the few milliseconds between the
     increment and the commit. Measured on SQL Server LocalDB: about 900 state changes a second
     (300 runs, each enqueued, claimed and completed) with 4 or 16 concurrent writers, against 230
     with one writer. That's about 25 million runs a day, far beyond what Novis's recurring jobs
     need. If it ever isn't enough, the counter can become a sequence plus a safe-point reader,
     without changing the contract.
   - Tested with real concurrent writers in the contract suite
     (`A_reader_following_concurrent_writers_never_sees_a_gap`, 12 writers): the reader must never
     see a position skip, and must see every event exactly once.
6. **Provider-specific SQL only for claiming.**
   - PostgreSQL: `SELECT … FOR UPDATE SKIP LOCKED LIMIT n`.
   - SQL Server: two steps. `UPDLOCK` holds update locks on every row a statement reads, not just
     on the rows it returns. One locking query kept other jobs' runs it had scanned past locked until
     the claim committed, so other workers skipped them (the gap test caught this). Instead, find
     candidates with `READCOMMITTEDLOCK, READPAST` (short shared locks, skipping rows others hold;
     works with read committed snapshot on, as on Azure SQL). Then lock those by primary key with
     `UPDLOCK, READPAST` and keep the ones still pending.
   - SQLite: plain LINQ. SQLite has one writer at a time and EF Core starts transactions with
     `BEGIN IMMEDIATE`, so a write transaction runs alone. Migrating switches the file to WAL so
     readers in other processes don't block.
   - Otherwise the providers differ only in the filtered index's filter and the name collation.
7. **Housekeeping.** The scheduler's existing purges (history, events, output) work unchanged. The
   EF stores delete in batches of 1,000 by key, so a large purge doesn't hold big locks or grow the
   transaction log in one statement. The `Counters` row keeps the last position, so positions are
   never reused, even when every event is purged.
8. **Trimming and AOT.** EF Core isn't AOT-safe, so the four EF packages set
   `IsAotCompatible=false`, and the `Use…Store` methods carry `RequiresUnreferencedCode` and
   `RequiresDynamicCode`. `Novis` itself doesn't reference EF Core and stays AOT-compatible.
9. **Logging.** Novis's context logs nothing unless `ConfigureDbContext` sets a logger factory,
   because its pollers query every second.

**Indexes and plans.** Measured on SQL Server LocalDB with 500 jobs, 20,000 active runs, 200,000
events, 200,000 output lines and 200,000 history records (average of ten calls):

| Query | Index used | Time |
|---|---|---|
| Due jobs (scheduler poll, 500 names) | Seek `IX_Jobs_NextRunAt` | 17 ms |
| Claim: both steps and the commit (worker poll) | Seek `IX_Runs_JobName`, then the primary key | 15 ms |
| Expired leases | Seek `IX_Runs_Lease` | 2 ms |
| Events after N (event poll) | Seek on the primary key | 4 ms |
| Output of a run | Seek `IX_RunOutput_Run` | 2 ms |
| History page: one job / all | Seek `IX_History_Job` / ordered scan of `IX_History_Completed` | 2 ms |
| Latest record per job (overview) | Distinct scan of `IX_History_Job`, then a top-1 seek per job | 61 ms |

EF Core first translated "latest record per job" into numbering every history row by job, which
read and sorted the whole table (580 ms). It now asks for each job's newest id with a top-1
subquery. What's left is the distinct scan of the job names in history. Passing the job names in
(`GetLatestAsync(jobNames)`) would make it one seek per job, but that changes the contract.

SQLite is a single writer and syncs fully on every commit: about 220 state changes a second,
whatever the number of writers.

**Tests.** The in-memory store's tests became contract suites in `tests/Novis.Storage.Contracts`
(`JobStoreContract`, `JobEventStoreContract`, `JobHistoryStoreContract`). Every store derives them:
the in-memory store in `Novis.Tests`, and SQLite, SQL Server and PostgreSQL in
`Novis.EntityFrameworkCore.Tests`. Each test class gets its own database, created through the
migrations.
- **New contract tests:**
  - concurrent upserts, enqueues and history records;
  - the gap test (decision 5);
  - overlap following a changed definition;
  - round trips of every field;
  - schedule overrides;
  - paging through equal timestamps;
  - a failed change writing no event;
  - the order and limit of due jobs and of expired leases.
- **Two contract tests were relaxed** to what the contract promises, not what the in-memory store
  happens to do. Concurrent claimers now claim until the queue is empty, since one round needn't
  take everything. Output sequences only have to increase, not be 1, 2, 3.
- **`TwoProcessTests`** (each provider) runs a worker host and an admin host; only the worker has
  the jobs.
  - The admin sees the published jobs.
  - It triggers a run and sees it finish through its own event bus.
  - It cancels a running job, which the worker hears through the event log alone (lease renewal set
    to a minute).
  - It sees a scheduled run, and its view of the log has no holes.
- **`MigrationTests`:** the migrations match the model, re-migrating changes nothing, the script
  works, and three hosts can migrate one new SQLite file at once.
- **SQL Server and PostgreSQL** run in Docker through Testcontainers. Set `NOVIS_TEST_SQLSERVER` or
  `NOVIS_TEST_POSTGRESQL` to a server connection string to use another server (LocalDB works for
  SQL Server). Without Docker or those variables, the tests are skipped with a message saying so. CI
  sets `NOVIS_TEST_REQUIRE_DATABASES=1`, which turns a skip into a failure, and pulls both images
  first.
- **Counts:** 382 test runs per framework, 764 in all. Locally, SQL Server ran on LocalDB;
  PostgreSQL ran only in CI, since this machine has no Docker.

**Sample.** `samples/run-two-process.ps1` runs two apps on one SQLite file, with one command and
nothing to install:
- `Novis.Samples.Worker`: a worker service with `Scheduler | Worker` and the jobs;
- `Novis.Samples.Admin`: a web app with `Dashboard` only and no job assembly.

The jobs moved to `Novis.Samples.Jobs`, shared with the one-process dashboard sample, which is
otherwise unchanged. See [samples/README.md](../samples/README.md).

**Not yet:**
- `GetLatestAsync(jobNames)` (above).
- `UsePostgreSqlStore(NpgsqlDataSource)` and `UseSqlServerStore(DbConnection)` overloads, for hosts
  that build their own connections (for example with Entra ID tokens).
- `PRAGMA synchronous=NORMAL` for SQLite in WAL mode would raise its throughput a lot, at the cost
  of losing the last commits on a power loss.
- On SQL Server, an index covering the claim's filter (`Status, DueAt, EnqueuedAt` including
  `Queue, JobName`) would let workers claim from a backlog of thousands of runs without reading
  them all.
- A `modelBuilder.AddNovis()` for hosts that want Novis's tables in their own context (decision 1).

## HTTP API and typed client (branch `http-api`)

Design.md's layers 2 and 3: the in-process API (`IJobMonitor`, `IJobManager`, `IJobEventBus`) over
HTTP, and a typed .NET client for it.

**Packages.**
- **`Novis.AspNetCore`** (new; Design.md has no package for the endpoints): `MapNovisApi(prefix)`
  maps minimal API endpoints into a group and returns the `RouteGroupBuilder`, as Design.md says.
  They can't live in `Novis`, which would then pull ASP.NET Core into every worker service, nor in
  `Novis.Dashboard.Server`, since a host can want the API without the dashboard.
- **`Novis.Client`** (Design.md's package): `INovisClient` / `NovisClient` over an `HttpClient`,
  and `services.AddNovisClient(uri)`, which returns the `IHttpClientBuilder` for auth handlers and
  resilience. It references `Novis` for the models, so callers get the same `JobSummary`, `JobRun`
  and so on as in-process code.
- **The JSON contract is in `Novis`:** `Novis.Http.NovisJsonContext` (source-generated, web defaults,
  enums as strings) and `ScheduleChangeRequest`. Both sides use it, so they can't drift apart.
- **Both packages are trimming- and AOT-compatible.** The endpoints use the request delegate
  generator (`EnableRequestDelegateGenerator`) and source-generated JSON; the client parses events
  with the in-box `SseParser`. This was checked with the AOT analyzers (no warnings), not with a
  Native AOT publish, which needs the C++ build tools.

**Endpoints** (under the prefix, `/novis/api` by default):

| Endpoint | What it does |
|---|---|
| `GET jobs`, `GET jobs/{name}` | All jobs, or one (404 if unknown) |
| `POST jobs/{name}/trigger` | Run now; the body says enqueued, already active, or no worker |
| `POST jobs/{name}/pause`, `…/resume` | 204, or 404 |
| `PUT jobs/{name}/schedule`, `DELETE jobs/{name}/schedule` | Set or reset the override |
| `DELETE jobs/{name}` | Remove a job |
| `GET runs?job=` | Active runs |
| `POST runs/{id}/cancel` | 204, or 404 if no active run has that id |
| `GET runs/{id}/output?after=&limit=` | Log lines and progress after a sequence number |
| `GET history?job=&outcome=&from=&to=&pageSize=&continuationToken=` | A page of history |
| `GET servers`, `GET timezones`, `GET schedules/preview?cron=&timeZone=&count=` | Servers, zone suggestions, a schedule preview |
| `GET events` | Server-sent events (below) |

**Decisions.**
1. **Status codes:**
   - An unknown job or run is 404 with problem details. Bad query parameters are 400 with problem
     details.
   - A command's business result is in the body, not the status: Run now answers 200 with
     `TriggerResult` whether the run was enqueued, already active, or had no worker. Those are
     answers, not failures.
   - The exception is an invalid schedule change: 400 with the `ScheduleChangeResult` as the body,
     so a generic HTTP caller sees it failed and the client still gets the reason.
   - A body that isn't JSON is 415, from the `Accepts` metadata.
2. **Responses are written with `NovisJsonContext`, not the host's JSON options.** A host that
   changes its naming policy, for example, would otherwise break the client. The OpenAPI document
   is generated from the host's options, so for such a host it shows different property names than
   the API sends. That's acceptable: the client doesn't read the document.
3. **Access:**
   - The default is the dashboard's: anonymous callers only in Development, any authenticated caller
     elsewhere. `NovisApiOptions.AllowAnonymous` changes it.
   - The returned group takes `RequireAuthorization(policy)` and the rest. The host's policy runs
     first, in the authorization middleware.
   - Refusals use the host's challenge when it has an authentication scheme (so a bearer handler
     adds `WWW-Authenticate`), else a bare 401.
   - With cookie authentication, ASP.NET Core's default `SameSite=Lax` cookies aren't sent on
     cross-site POST, PUT and DELETE, so the commands aren't open to CSRF. The API is still meant
     mostly for token-authenticated callers.
4. **Error details:** as in the dashboard, stack traces are left out unless
   `NovisApiOptions.ShowErrorDetails` (default: Development only). The exception type and message
   are always sent. The run's lease id (its fencing token) is never sent.
5. **Events** use .NET 10's `TypedResults.ServerSentEvents`:
   - Each event is its JSON, with the log position as the SSE `id`.
   - `Last-Event-ID` (what a reconnecting `EventSource` sends) or `?after=` resumes after a
     position. Without either, only new events are sent, as `IJobEventBus` does.
   - A subscriber that falls too far behind gets the stream ended rather than an error, and resumes
     from its last id.
   - There's no keep-alive comment: `TypedResults.ServerSentEvents` can't write comments. A proxy
     that cuts idle connections makes the client reconnect, which loses nothing.
6. **The client:**
   - It mirrors `IJobMonitor`/`IJobManager`: an unknown job is `null`, `false`, or a `JobNotFound`
     result, not an exception. Other failures throw `HttpRequestException` with `StatusCode` set and
     the problem's detail in the message.
   - `SubscribeAsync` resumes a dropped stream with `Last-Event-ID`, waiting 1 s and then up to 30 s
     while the server is away (unreachable or 5xx). It throws if the first connection fails, or on a
     refusal such as 401, so a wrong address or an expired token shows instead of retrying forever.
   - It takes the base address with or without a trailing slash.
7. **Not `IJobMonitor`/`IJobManager` themselves:** `IJobMonitor.PreviewSchedule` is synchronous,
   and output and time zones aren't on those interfaces, so the client has its own
   `INovisClient`. It has the same shape as the dashboard's `IJobDashboardClient`, so the WASM shell
   can adapt one to the other.
8. **Job names containing `/`** can't be addressed: ASP.NET Core leaves `%2F` encoded in route
   values. Job names come from code (`[RecurringJob(Name = …)]`), so this is noted rather than
   worked around.

**Sample.** The admin app (`samples/Novis.Samples.Admin`) maps the API at `/novis/api`.
`samples/Novis.Samples.ApiClient` is a console app with only `Novis.Client`: it lists the jobs, runs
one, prints its output and progress as they come, and exits 0 if it succeeded. I checked it against
the two-process sample: a run in the worker process, followed through the admin app's API.

**Tests:** `tests/Novis.AspNetCore.Tests`, 19 tests, each on net10.0 and net11.0. They use a real
Kestrel host with all roles, the in-memory store, and jobs that log, report progress, wait to be
released, or fail.
- **Client:**
  - lists jobs and gets one or `null`;
  - Run now with live output, the event sequence (enqueued, started, completed, in log order) and
    history;
  - `AlreadyActive` while a run is going;
  - cancelling a running run;
  - unknown-job results for every command;
  - pause, resume and remove;
  - schedule changes (invalid cron, unknown time zone, not recurring, set, reset);
  - previews and time zones;
  - history filters and paging, and a bad continuation token;
  - error details in Development and Production;
  - servers;
  - replaying events after a position.
- **HTTP:**
  - the wire format (camelCase and string enums even when the host's JSON options say otherwise);
  - the SSE format (`data:` and `id:`);
  - 401 for anonymous callers in Production, including the event stream;
  - a host policy (401, 403, 200);
  - `AllowAnonymous`;
  - 400, 404 and 415 problem responses;
  - the OpenAPI document lists all 16 operations with summaries, tags and 404 responses.
- The test project uses `Microsoft.AspNetCore.OpenApi` 10.0.15 on net10.0 and 11.0.0 on net11.0,
  because the generator must match the ASP.NET Core it runs on.

**Not yet:**
- The dashboard's HTTP `IJobDashboardClient` and the WASM shell (`Novis.Dashboard.WebAssembly`),
  which can now be built on `Novis.Client`.
- The time zone list and error-detail redaction are written twice, in the dashboard's in-process
  client and in the endpoints. They could move into `Novis` when the WASM work touches both.
- A `GET events/position` (or the position in a response header), so a client can start the stream
  exactly where a snapshot it loaded ends. Today it reloads after subscribing, as the sample does.

## Source generator (branch `source-generator`)

`Design.md` asks for discovery through a source generator, AOT-friendly and with compile-time
validation. `Novis.Generators` (netstandard2.0, Roslyn 4.14, so the .NET 9.0.300 SDK or later) is
not a package of its own: it ships inside the `Novis` package under `analyzers/dotnet/cs`, so every
project that references Novis gets it.

**What it generates.** In every assembly with at least one `[RecurringJob]` or `[Job]` class, an
internal `NovisGeneratedJobs.AddJobs(this NovisBuilder)` in namespace `Novis` that calls
`AddJob<TJob>()` for each valid job class, sorted by job name. An assembly without job classes gets
nothing.

- **Explicit, not automatic.** `AddNovis` doesn't pick the jobs up by itself; the host calls
  `novis.AddJobs()`. A module initializer could register them silently, but then every test host and
  every process would get every job, and the order of assembly loading would decide what is
  registered.
- **Internal, one per assembly.** A library of jobs exposes its own public method that calls its
  `AddJobs()`, as `Novis.Samples.Jobs` does with `AddSampleJobs()`. A public generated method would
  clash between assemblies (same name in the same namespace). Two assemblies with
  `InternalsVisibleTo` between them, both with jobs, would see two `AddJobs()`; not handled.
- **Same runtime path.** The generated code calls `AddJob<TJob>()`, which still reads the attribute
  at runtime and creates the job with `ActivatorUtilities`. Generating constructor calls instead
  (`new TJob(sp.GetRequiredService<A>(), ...)`) would drop that reflection but has to match
  `ActivatorUtilities` on optional parameters, keyed services and several constructors; `AddJob<TJob>()`
  is already trim- and AOT-safe, so it isn't worth it yet.

**Compile errors.** Invalid jobs are reported and left out of `AddJobs()`; the valid ones are still
registered, so one mistake doesn't hide every other error.

| ID | When |
|---|---|
| NOVIS001 | The cron expression doesn't parse. Checked with Cronos, `CronFormat.IncludeSeconds`, the parser the scheduler uses, so the generator ships `Cronos.dll` next to itself. A five-field expression gets its own message. |
| NOVIS002 | Two jobs in the assembly share a name (explicit, or the class name by default, also across namespaces). Across assemblies it still fails at startup. |
| NOVIS003 | The class has a job attribute but doesn't implement `IJob`. |
| NOVIS004 | The class is abstract or generic. |
| NOVIS005 | The class, or a class containing it, is private or protected. |
| NOVIS006 | No public constructor. |
| NOVIS007 | `Name` is empty or white space, `MaxAttempts` < 1, or `TimeoutSeconds` < 0. |
| NOVIS008 | Both `[RecurringJob]` and `[Job]` on one class (allowed by C#, since they're different attribute types). |

**Not checked:** the time zone. The generator may run on .NET Framework (Visual Studio), where
`TimeZoneInfo` knows only Windows IDs, so an IANA ID would be reported wrongly; it fails at startup
as before. Classes that implement `IJob` without an attribute aren't reported; they may be
registered by hand.

**In this repo** projects reference Novis as a project, so the generator isn't brought along: a
project with jobs adds `<ProjectReference Include="...Novis.Generators.csproj"
OutputItemType="Analyzer" ReferenceOutputAssembly="false" />`. The generator's
`GetDependencyTargetPaths` target passes `Cronos.dll` along as an analyzer too.

**Checked by hand:** `dotnet pack src/Novis` puts `Novis.Generators.dll` and `Cronos.dll` in
`analyzers/dotnet/cs`; a console app referencing that package gets `AddJobs()`, and a five-field
cron is a compile error at the attribute. No release workflow packs it yet.

## WebAssembly dashboard (branch `dashboard-webassembly`)

`Design.md` says "Blazor Server is the primary path; WASM shell for non-Blazor hosts", with the
components shared "behind IJobDashboardClient (in-process + HTTP implementations)". The package names
follow the plan in "Dashboard, first version" above.

**Packages**

| Package | What it is |
|---|---|
| `Novis.Dashboard.Components` | The pages, layout and components, `IJobDashboardClient`, and its HTTP implementation (`HttpDashboardClient`, over `INovisClient`). A Razor class library with no server dependencies, so it runs in the browser. A dependency of the two below, not installed on its own. |
| `Novis.Dashboard.Server` | As before: the Blazor Server host (`AddNovisDashboard`, `MapNovisDashboard`), the in-process client and the authorization options. Its pages now come from the components package (`AddAdditionalAssemblies`). |
| `Novis.Dashboard.WebAssembly` | Serves the dashboard as a prebuilt WebAssembly app from any ASP.NET Core app, plus the HTTP API it runs on. |
| `Novis.Dashboard.WebAssembly.App` | Not a package: the Blazor WebAssembly app. The package above publishes it while it builds and embeds the published files. |

`IJobDashboardClient` moved from namespace `Novis.Dashboard.Server` to `Novis.Dashboard`. Nothing had
been released, so there's no compatibility shim.

**Hosting: served by the host, from embedded files.** `app.MapNovisDashboard("/novis")` (namespace
`Novis.Dashboard.WebAssembly`) maps a route group with the API at `/novis/api` and a catch-all route.
The catch-all serves the app's files, or the app's page for any other path, so the app's router can
take over. The page's `<base href>` is set to the host's path base plus the dashboard's path. The
returned group takes `RequireAuthorization(...)` for the page, the files and the API together.
`AddNovisDashboard()` turns on the Dashboard role (the event poller behind the API's event stream) and
configures the API.

Considered and not done:
- *The host as a Blazor Web App with `InteractiveWebAssembly` components.* That only serves hosts that
  are already Blazor apps, which is what the Blazor Server package is for.
- *A static web asset package.* It needs the Web SDK and `MapStaticAssets` in the host, which is the
  setup Design.md wants to avoid ("non-Blazor hosts"). The Blazor Server package already has to ask for
  `RequiresAspNetWebAssets`.

**Embedding.** `Novis.Dashboard.WebAssembly.csproj` runs `Publish` on the app after the app's project
reference is built, without passing on the host's target framework. Both target frameworks ask for the
same publish, which MSBuild runs once. It embeds `wwwroot`: the Brotli copy of each file where publish
made one (`app.br/<path>`), else the file itself (`app/<path>`). That's about 3 MB per target
framework instead of 9.5 MB. A browser that doesn't accept Brotli (rare; some browsers over plain
HTTP) gets the file decompressed once and kept in memory. The publish builds the app (incrementally):
with `NoBuild=true` it skipped the steps that fill in `index.html`'s fingerprint placeholders and
compress the files.

**Caching.** Every file is served with an ETag and `Cache-Control: no-cache`. A browser revalidates
on each load (304s) and downloads again only after the host is upgraded. The `_framework` files are
fingerprinted and could be cached for a year, but not every file is, and revalidation is cheap.

**Access.** The page checks the API's rule (`ApiAccess`, `NovisApiOptions.AllowAnonymous`): anonymous
only in Development, otherwise any signed-in user, narrowed with the group. Endpoint filters don't run
for a plain `RequestDelegate` endpoint, so the page calls the rule itself. The other files (scripts,
`.wasm`, the stylesheet) hold no data and are served to anyone the group's own authorization lets
through.

**Trimming.** The app is trimmed when it's published. Razor's generated router code passes page and
layout types as `Type` (IL2111, suppressed in the components project). Trimming dropped the layout's
constructor, which left the page blank, so the app roots the components assembly
(`TrimmerRootAssembly`).

**Load over HTTP.** In process, the overview could afford two things on every refresh, which comes
every 2 s while something runs: paging through a day of history (up to 20 × 500 records) and reading
each running job's output from the start. Over HTTP that came to about 170 requests in 20 s.
`DashboardData` (one per page session) now:
- counts the whole 24 hours at most every 5 minutes (`StatsRecount`), and in between only what
  completed since. `From` is inclusive and `To` exclusive, so the two parts don't overlap; the far end
  of the window lags by up to 5 minutes;
- reads a running job's output only after the last sequence it saw.

Both dashboards get this.

**Time zone.** The WebAssembly dashboard shows times in the browser's time zone (`TimeZoneInfo.Local`
in the browser). The Blazor Server one keeps `NovisDashboardOptions.DisplayTimeZone`, the server's
time zone by default. Components get the zone from `DashboardSettings`, which each host registers.

**Checked in a browser** with `pwsh samples/run-two-process.ps1 -WebAssembly`:
- the overview, with live counts and progress;
- a job page;
- Run now from the browser reaching the worker;
- the run's progress following live over server-sent events.

**Not yet:**
- ~~the docs site's live demo, with Novis running in the browser on the in-memory store with this app;~~
  done on branch `docs-site`, below;
- a size budget for the app;
- caching fingerprinted files for longer.

## Docs site (branch `docs-site`)

A docs site for GitHub Pages, with a live demo. It's two Blazor WebAssembly apps in `site/`:

- **`Novis.Docs`, the docs.**
  - The pages are Markdown in `Content/`, embedded in the assembly and rendered with Markdig (pipe
    tables, heading ids). They read well on GitHub too, and "Edit this page" links to them.
  - Also: a home page and a cron playground. The playground parses with Cronos and
    `CronFormat.IncludeSeconds` like the scheduler, and catches five-field expressions the way
    NOVIS001 does.
- **`Novis.Docs.Demo`, the demo.**
  - The dashboard's components over the real engine: `AddNovis` with the in-memory store and the
    sample jobs (`samples/Novis.Samples.Jobs`), all three roles, in the browser tab.
  - A WebAssembly host doesn't run hosted services, so `Program.cs` starts them itself, in
    registration order.
  - Nothing in the core needed changing for the browser: it has no blocking waits or threads.
    `Environment.MachineName` and `ProcessId` work there, though `ServerId` is set to `browser-demo`
    anyway.
  - The demo uses the in-process dashboard client, which moved from `Novis.Dashboard.Server` to
    `Novis.Dashboard.Components` (still internal, with an IVT to the demo). It now takes
    `showErrorDetails` as a value; the Server package works that out from its options and the
    environment, as before.
  - The dashboard's stylesheet is copied into `wwwroot` at build time (git-ignored). A `Content`
    item with `Link` was served empty by the dev server.

**Publishing.**
- `site/build.ps1` publishes both apps into one folder: the docs at the root, the demo in `demo/`. It
  sets each `<base href>` for the base path (`/Novis/` on GitHub Pages) and drops the precompressed
  `.br`/`.gz` copies, which Pages ignores.
- `.github/workflows/pages.yml` runs the script on every push to `master` and deploys with
  `actions/deploy-pages`. Pages has to be turned on with "GitHub Actions" as the source.
- The site projects are in `Novis.slnx`, so the Build workflow compiles them on pull requests.

**Deep links on a static host.**
- GitHub Pages answers an unknown path such as `/Novis/docs/jobs` or `/Novis/demo/jobs/x` with
  `404.html`. That file stores the address in `sessionStorage` and loads the app that owns it (the
  demo for `demo/...`, the docs otherwise). Each app's `index.html` puts the address back with
  `history.replaceState` before Blazor starts.
- Links from the docs to the demo leave the docs app's router with `target="_top"`. Markdown links
  to `demo/` go to a `Demo` page that does a full load instead. If the docs app was itself loaded at
  a demo address, the demo isn't deployed there (as with `dotnet run` on the docs alone), and the
  page says so instead of loading the same address again in a loop.

**Size.** About 10 MB per app before compression; the demo carries the runtime again. Fine for a
docs site, and a shared runtime isn't worth the complexity.

**Checked in a browser** on a local server that behaves like GitHub Pages (404.html for unknown
paths), at `/Novis/`:
- the home page;
- a deep link with an anchor;
- the docs' link to the demo;
- a deep link into the demo, and Run now with live progress and output there;
- the cron playground, including the five-field hint;
- phone width and dark mode, with no horizontal scroll.

**Design.** The first version looked like RioCharts' docs (Inter, a blue accent, a two-column hero with
a dark code window, a three-card feature grid). A timetable look came next (branch
`docs-site-design`: paper, serif, double rules). The owner then asked for something modern and
slim, and chose "monochrome minimal" (branch `docs-site-minimal`):
- **Colour.** White or near-black, neutral greys, and 1px hairlines. One teal accent, used sparingly:
  links, the active item, and "live" or "running".
- **Type.** The system's sans (Segoe UI Variable or SF Pro), with tight tracking on headings, and
  mono only for times, job names and code. Nothing loads from other sites.
- **Layout.**
  - A slim 52px header with a blurred background and a compact search (`/` or Ctrl+K / ⌘K).
  - The home page has a small status pill, a two-line headline (the second line grey), and a
    hairline "Next runs" list of the demo's jobs, still computed live with Cronos.
  - Then five steps, the setup steps next to the code, a hairline feature grid, and the chapter list.
- **Mark.** The dial, with a teal dot. The dashboard keeps its own look; the demo's banner uses the site's.

**Reading.**
- Chapters are numbered. A chapter page has the chapter list, the text, and "On this page" built
  from its `##` headings.
- Code blocks are highlighted by `CodeHighlighter`, a small tokenizer for C#, JSON and shell, plugged
  into Markdig as the code block renderer. There's no script library.
- Each code block has a copy button. It falls back to `execCommand("copy")` where the clipboard API
  is refused.
- Search covers every `##` section and the two "try it" pages. All words must match. A match in a
  heading counts most, then the page title, then how often the words appear in the text. `/` focuses
  it, and arrows and Enter pick a result.
- The cron playground shows the six fields on a ruler as you type.

**Not yet:**
- versioned docs (one version until there's a release);
- a social card image for link previews.

## Embedding the dashboard in a host's Blazor app (branch `dashboard-embedding`)

Issue #24: an admin app that is a Blazor Web App wanted the dashboard under its own **Admin › Jobs**
menu, in its own layout. Before this, the only way was an iframe (two headers, a second circuit).
This fits Design.md as it stands ("shared Razor components behind IJobDashboardClient", Blazor Server
as the primary path), so Design.md is unchanged.

**One component picks the page.**
- `DashboardView` (Components package) is the whole dashboard: the top bar and the page for `Path`
  (`DashboardRoute.Parse`: empty → overview, `jobs/{name}` → job, else not found). `Overview` and
  `JobPage` lost their `@page` routes, so a host's router never sees them and nothing clashes with the
  host's routes.
- The standalone dashboard (Blazor Server, WebAssembly app, docs demo) keeps its `Routes` with one
  catch-all page, `DashboardPage` (`@page "/{*Path}"`), which renders the same view. Both modes run
  the same code.
- `JobPage` is rendered with `@key` = the job name, so moving from one job to another starts a fresh
  page (its loops, output and model) instead of reusing the previous job's instance.
- **Not found.** Standalone, an unknown path calls `NavigationManager.NotFound()` (.NET 10): a 404
  and the router's `NotFoundPage` (`NotFoundPage.razor`, the not-found content inside the dashboard's
  chrome). Embedded, the view only shows "Page not found" (status 200): a host router without a
  `NotFoundPage` turned `NotFound()` into a blank 404. `DashboardView.UseRouterNotFound` picks this.
  Standalone unknown paths used to be a bare 404 from endpoint routing (no page); now they show the
  page.

**Links** come from `DashboardLinks`, cascaded by the view: `{BasePath}/jobs/{name}`,
`{BasePath}#jobs`, `{BasePath}?q=…#jobs`, relative to the app's `<base href>`. With an empty base path
they're the old relative links (`jobs/{name}`, `./#jobs`), so the standalone markup is unchanged.
Pages outside a view (tests) fall back to `DashboardLinks.Standalone`. The top bar's active section
comes from the route, not from `ToBaseRelativePath`.

**`NovisDashboard`** (Server package, namespace `Novis.Dashboard.Server`) is the public component:
`BasePath`, `Path`, `TopBar` (`DashboardTopBar.Compact` by default; `Full`, `None`). The layout's top
bar became `DashboardHeader`, with the compact mode (no brand, slimmer). Services are the existing
`AddNovisDashboard()`; no new registration method was needed.
- **Access.** The component applies `NovisDashboardOptions` itself (`DashboardAuthorization
  .IsUserAllowedAsync`, shared with the middleware), reading the user from the cascading
  `AuthenticationState`, else the `AuthenticationStateProvider`, else anonymous. So a page that
  forgot `[Authorize]` doesn't expose run, pause and cancel. The `Authorize` callback takes an
  `HttpContext`, which a circuit doesn't have: with only a callback set, the embedded dashboard
  refuses and says to set `AuthorizationPolicy` (the plan said "document it"; refusing is safer than
  silently falling back to "any signed-in user"). With both set, the policy applies when embedded.
- **Render mode.** The host gives it (`@rendermode="InteractiveServer"` on the component or page).
  When the component is neither interactive nor assigned a render mode (static SSR), it shows a
  notice above the dashboard. While an interactive page prerenders, `AssignedRenderMode` is set, so
  the notice doesn't flash (checked by `HostingTests`).

**Styles.**
- The stylesheet moved from `Assets/` to `wwwroot/`: still embedded for the standalone hosts, and now
  a static web asset, `_content/Novis.Dashboard.Components/novis-dashboard.css`, that a host links
  (with `@Assets[...]` for fingerprinting). The docs demo links that asset instead of copying the file.
- Tokens and base rules moved from `body.nv-body` to the view's root, `.nv-root`. `.nv-body` keeps the
  page background and typography for the standalone document (and the WebAssembly app's loading text).
  Dark tokens apply on `.nv-root[data-theme=dark]` or under any `[data-theme=dark]` ancestor.
- **Host bleed.** A host's element rules reach the dashboard's markup. `.nv-root :where(...)` rules
  put back the browser defaults the design relies on (headings, paragraph and list margins, cell
  borders and padding, label display and weight, control font, text-transform and letter-spacing,
  legend, code). They weigh one class: enough to beat element rules, and the nv- rules after them win.
  Checked in the sample against an opinionated stylesheet (serif body, brown headings, underlined
  links, bordered cells, uppercase buttons); the cell borders and uppercase buttons leaked before
  the resets. A host's class rules on our elements, or `!important`, aren't covered.
- Dialog `z-index` stays 40/41. A host header with a higher z-index would sit above the backdrop;
  not seen in the sample.

**Sample:** `samples/Novis.Samples.EmbeddedDashboard`, a Blazor Web App with a sidebar layout and an
Admin › Jobs page (port 5182). Checked in the browser: overview, the jobs table, job page, run now,
pause, edit schedule, search, live updates, an unknown path; and the standalone sample and the docs
demo for regressions.

**Tests:** `DashboardViewTests` (page from path, links under a base path and standalone, search, top
bar modes, moving between jobs, job names with spaces and slashes), `NovisDashboardTests` (access
rules, the callback-only refusal, the non-interactive notice, the compact default), and a hosting
test with a host page that embeds the dashboard (prerendered in the host's layout, links, no notice,
the host's own circuit negotiates, unknown path). Cancel wasn't clicked in the browser; it goes
through the same client call path as run now and pause.

**Not yet:** a `<NovisStyles />` component (a `<link>` is enough); embedding the WebAssembly
dashboard in a host's WebAssembly or Auto app (the view would work with the HTTP client, but
`NovisDashboard` and its access rules are server-side).
