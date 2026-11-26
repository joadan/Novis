# Novis — .NET job scheduler (working name)

## Concept
- Jobs defined as C# classes implementing IJob, decorated with an attribute
  (e.g. [RecurringJob("0 */5 * * * *", Name = "...", Queue = "default")])
- Discovery via source generator (AOT-friendly, compile-time validation);
  configuration can override attribute schedules
- Each run in its own DI scope; CancellationToken tied to shutdown
- Policies: no self-overlap by default, misfire handling, retries/backoff,
  timeouts, time zones

## Storage
- Narrow abstractions: IJobStore (definitions, next-run state, claiming)
  and IJobHistoryStore (run history)
- Ship EF Core adapter + in-memory store
- Multi-instance safety via atomic claiming of occurrences + leases/heartbeats

## Hosting
- Roles: Scheduler | Worker | Dashboard, combinable per process
- Default: all roles in-process via BackgroundService
- Scale-out: dedicated worker service; admin app runs Dashboard role only
- All cross-role communication goes through the store (commands as rows)
- IJobEventBus abstraction (in-memory default, cross-process later)
- Workers publish job definitions to the store so the dashboard
  doesn't need job assemblies

## APIs & dashboard
- Layer 1: in-process services IJobMonitor (queries) / IJobManager (commands)
- Layer 2: HTTP endpoints as RouteGroupBuilder + SSE events + OpenAPI
- Layer 3: typed .NET client
- Dashboard: shared Razor components behind IJobDashboardClient
  (in-process + HTTP implementations)
- Blazor Server is the primary path; WASM shell for non-Blazor hosts
- Dashboard uses only public APIs; configurable error-detail exposure
- OpenTelemetry (ActivitySource/Meter) from day one

## Packages
Novis, Novis.EntityFrameworkCore, Novis.Dashboard, Novis.Client

## Next step
Sketch core contracts: IJob, job attribute, IJobStore, IJobMonitor/IJobManager,
event abstraction.
