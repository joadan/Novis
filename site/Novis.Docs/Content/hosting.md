Novis is made of three roles, and each process runs any combination of them:

| Role | What it does |
| --- | --- |
| **Scheduler** | Creates a run on its queue for each due occurrence, recovers runs whose worker stopped, and cleans up old data. |
| **Worker** | Claims runs from its queues, runs the jobs, and records the outcome. It also publishes its jobs' definitions to the store. |
| **Dashboard** | Follows the event log, so the dashboard and the API's live events update as things happen. |

`AddNovis` runs all three, which is right for most apps. Every instance can run every role: the
store makes sure each occurrence runs once.

## Choosing roles

```csharp
builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Scheduler | NovisRoles.Worker);
```

Roles can also come from configuration, so one build can be deployed in different shapes.

## A worker service and an admin app

A common split puts the jobs in a worker service and the dashboard in an admin app, sharing one
database:

```csharp
// The worker service: has the jobs, schedules and runs them. No web server needed.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddNovis(novis => novis
    .UseSqlServerStore(connectionString)
    .AddJobs());
builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Scheduler | NovisRoles.Worker);
builder.Build().Run();
```

```csharp
// The admin app: only the dashboard, and none of the job classes.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNovis(novis => novis.UseSqlServerStore(connectionString));
builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Dashboard);
builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");

var app = builder.Build();
app.MapNovisDashboard("/novis");
app.Run();
```

The admin app doesn't need the job assemblies: workers publish their jobs' definitions to the store.
Commands from the dashboard, such as run now, pause or cancel, are written to the store, and the
workers and scheduler pick them up. A job no live worker has any more shows as *orphaned*, and the
dashboard can remove it.

The repository's `samples/run-two-process.ps1` starts this pair on a shared SQLite database.

## Queues

Each job has a queue (`default` unless it says otherwise). A worker runs only the queues it listens
to, so you can give slow or sensitive work its own workers:

```csharp
builder.Services.Configure<NovisWorkerOptions>(o =>
{
    o.Queues.Add("mail");
    o.MaxConcurrency = 4;
});
```

## Options

**`NovisOptions`** (every process)

| Option | Default | Meaning |
| --- | --- | --- |
| `Roles` | All | The roles this process runs. |
| `ServerId` | `machine:pid:random` | How this process appears in the store and on the dashboard. |
| `HeartbeatInterval` | 15 s | How often the process reports that it's alive. |
| `EventPollInterval` | 0.5 s | How quickly cancellations reach workers and changes reach the dashboard. |

**`NovisSchedulerOptions`**

| Option | Default | Meaning |
| --- | --- | --- |
| `PollInterval` | 1 s | How often due jobs are checked. |
| `MisfireThreshold` | 1 min | How late an occurrence may be before the misfire policy applies. |
| `ServerTimeout` | 1 min | When a process without a heartbeat counts as gone. |

**`NovisWorkerOptions`**

| Option | Default | Meaning |
| --- | --- | --- |
| `MaxConcurrency` | 10 | Runs at a time in this process. |
| `PollInterval` | 1 s | How often queues are checked for runs. |
| `LeaseDuration` | 30 s | How long a claimed run is held without renewal. |
| `LeaseRenewalInterval` | 10 s | How often a running job's lease is renewed. |

[Storage](docs/storage#housekeeping) lists the retention options, and [Jobs](docs/jobs#logging-and-output)
lists the output options.

## Shutting down

When the host stops, workers stop claiming runs and let running jobs finish within the host's
shutdown timeout. A job still running when the timeout runs out is cancelled, and its run goes back
on its queue for another worker.

## OpenTelemetry

Novis traces each attempt and records metrics under the name `Novis`:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(NovisDiagnostics.ActivitySourceName))
    .WithMetrics(m => m.AddMeter(NovisDiagnostics.MeterName));
```

| Metric | What it counts |
| --- | --- |
| `novis.worker.attempts.completed` | Attempts finished, by outcome. |
| `novis.worker.attempt.duration` | How long attempts ran, in seconds, by outcome. |
| `novis.scheduler.runs.enqueued` | Runs created for due occurrences. |
| `novis.scheduler.occurrences.skipped` | Occurrences skipped, by reason (overlap, misfire). |
| `novis.scheduler.leases.recovered` | Runs whose worker stopped renewing their lease. |
