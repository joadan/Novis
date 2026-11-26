# Implementation notes

Where the code differs from, or fills in, [Design.md](../Design.md). Design.md stays the owner's
document; record decisions and open questions here.

## Core contracts sketch (branch `core-contracts`)

Contracts only: interfaces, records, enums, and the attribute. No scheduler, worker, stores, or
source generator yet. Everything is in `src/Novis`.

### Layout

| Namespace | Contents | Audience |
| --- | --- | --- |
| `Novis` | `IJob`, `JobContext`, `RecurringJobAttribute`, policies, `JobDefinition`, `JobState`, `JobRun`, `JobRunRecord`, `IJobMonitor`, `IJobManager`, `IJobEventBus`, `NovisDiagnostics` | Job authors, hosts, dashboard |
| `Novis.Storage` | `IJobStore`, `IJobHistoryStore`, and their request/result types | Store implementers (EF Core, in-memory) |

Models that both the store and the monitor return (`JobDefinition`, `JobState`, `JobRun`,
`JobRunRecord`) live in `Novis` so the query API doesn't leak `Novis.Storage`.

### Build setup

- `Novis.slnx` (the SDK's default solution format) and `Directory.Build.props`: nullable, latest
  C#, warnings as errors, `AnalysisLevel=latest`, code style enforced in build.
- Projects under `src/` also get `IsAotCompatible` and `GenerateDocumentationFile` (so every public
  member must be documented).
- `Novis` targets `net10.0;net11.0`, matching RioCharts. No package dependencies.
- No `global.json`; the build uses the newest installed SDK (11.0.100 here).

### Decisions

**Job authoring**
- `IJob.ExecuteAsync(JobContext, CancellationToken)`. The token covers shutdown, timeout, manual
  cancel, and lost lease. Jobs get dependencies by constructor injection from the run's scope, so
  `JobContext` has no `IServiceProvider`.
- `JobContext` is a sealed class (not a record) with `required init` members: room to grow, and
  constructible in unit tests.
- `[RecurringJob(cron, Name, Queue, TimeZone, Description, Overlap, Misfire, MaxAttempts, TimeoutSeconds)]`.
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
  fencing token for `RenewLeaseAsync`, `CompleteAsync` and `RetryAsync`.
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

### Open questions

1. ~~**Cron library.**~~ Decided: Cronos (see below).
2. **Manual-only jobs.** `RecurringJobAttribute` requires a cron. Do we want jobs that only run when
   triggered (a `[Job]` attribute, or a nullable `Cron`)? And jobs with arguments (`IJob<TArgs>`),
   or is Novis deliberately recurring-only?
3. **Overlap = queue.** Should there be a third `OverlapPolicy` that queues the occurrence until the
   active run finishes? It moves the overlap check from enqueue into `ClaimAsync`.
4. **Misfire.** Only `RunOnce` and `Skip`. Is a backfill (`RunAll`) mode wanted? What is the misfire
   threshold (how late is "missed" vs. merely late)? Probably a scheduler option.
5. **Paused jobs on resume** skip missed occurrences (`NextRunAt` reset). Should resume honour the
   job's `MisfirePolicy` instead?
6. **Definition lifecycle.** Upsert never deletes. How does a job removed from code disappear: an
   explicit "retire" command, or workers publish a full set per deployment and the store marks
   unlisted jobs as orphaned? Related: should the store track live servers (worker id, queues,
   last heartbeat) for the dashboard?
7. **Configuration overrides.** Shape of the configuration section (for example
   `Novis:Jobs:<name>:Cron`) and whether `JobDefinition` should record which values came from
   configuration.
8. **Run retention in history.** `PurgeAsync` exists; who calls it and with what default retention?
9. **Progress/log output from jobs.** `JobContext` has no progress or logging channel; is per-run
   log capture in scope for the dashboard?
10. **Store granularity.** `IJobStore` has 14 methods across definitions, state, and runs. Splitting
    into `IJobDefinitionStore`/`IJobRunStore` would be narrower, but `TryAdvanceAsync` must update
    state and insert a run atomically, so the split would need a shared transaction.
11. **Task vs ValueTask.** Store and API methods return `Task` (EF Core returns `Task`; an in-memory
    store pays an allocation). Only `IJobEventBus.PublishAsync` returns `ValueTask`.
12. **Name.** "Novis" is a working name; the namespace and package ids follow it.
