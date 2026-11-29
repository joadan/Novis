A job is a class that implements `IJob`, with an attribute that names it and says how it runs.

```csharp
public interface IJob
{
    Task ExecuteAsync(JobContext context, CancellationToken cancellationToken);
}
```

## Recurring jobs and triggered jobs

`[RecurringJob]` takes a [cron expression](docs/schedules) and runs on that schedule. It can also
be run on demand.

```csharp
[RecurringJob("0 0 6 * * 1-5", Name = "send-sales-report", Queue = "mail", TimeZone = "Europe/Stockholm")]
public sealed class SendSalesReportJob(IReports reports) : IJob { ... }
```

`[Job]` has no schedule: it runs only when something triggers it, such as **Run now** on the
dashboard, `IJobManager.TriggerAsync`, or the HTTP API.

```csharp
[Job(Name = "rebuild-search-index", Queue = "maintenance", TimeoutSeconds = 300)]
public sealed class RebuildSearchIndexJob(ISearchIndex index) : IJob { ... }
```

## Attribute settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `Name` | The class name | The job's unique name, used in the dashboard, the API and configuration. |
| `Queue` | `"default"` | The queue runs go on. A worker runs only the queues it listens to. |
| `Description` | None | Shown on the dashboard. |
| `MaxAttempts` | `1` | Attempts per run, including the first. `1` means no retries. |
| `TimeoutSeconds` | `0` (none) | Cancels an attempt that runs longer. |
| `Overlap` | `Skip` | `Skip`: no new run while one is active. `Allow`: runs may overlap. |
| `Cron` (recurring only) | Required | Six fields, starting with seconds. |
| `TimeZone` (recurring only) | UTC | The IANA time zone the cron expression is read in. |
| `Misfire` (recurring only) | `RunOnce` | What to do about occurrences missed while no scheduler ran. See [Schedules](docs/schedules#missed-occurrences). |

Configuration can override every one of them, without a rebuild: see
[Schedules](docs/schedules#overriding-in-configuration).

## Dependency injection

Each run gets a new instance of the class, created in a new DI scope, with its constructor
parameters injected. Scoped services (a `DbContext`, say) live for one run, and are disposed when the
run ends.

## The run context

`JobContext` tells the job which run it's executing:

| Property | Meaning |
| --- | --- |
| `JobName` | The job's name. |
| `RunId` | The run (the occurrence). All attempts of a run share it. |
| `Attempt` | The attempt number, from 1. |
| `Queue` | The queue the run was taken from. |
| `ScheduledFor` | The occurrence the run is for, or the time it was triggered. |
| `Trigger` | Whether the schedule or a person started it. |

## Progress

Long jobs can say how far they've got. The dashboard shows it live, as a bar with the message.

```csharp
for (int i = 0; i < batches.Count; i++)
{
    await ImportAsync(batches[i], cancellationToken);
    context.ReportProgress(100.0 * (i + 1) / batches.Count, $"Imported batch {i + 1} of {batches.Count}");
}
```

Call it as often as you like: reports are combined to about one per second, and the latest wins.
Pass `null` as the percentage when you can't tell.

## Logging and output

What a job logs through `ILogger` while it runs is captured as the run's **output**. The dashboard
streams it live and keeps it with the run. The log still reaches your usual providers as well.

Output capture is set in `NovisWorkerOptions`:

| Option | Default |
| --- | --- |
| `CaptureOutput` | `true` |
| `OutputMinimumLevel` | `Information` |
| `MaxOutputLinesPerRun` | `1000` |

## Cancellation

The cancellation token passed to `ExecuteAsync` is signalled when:

- the attempt's timeout runs out (the outcome is `TimedOut`);
- someone cancels the run from the dashboard, the API, or `IJobManager.CancelRunAsync` (`Cancelled`);
- the worker loses the run's lease, for example after a long network outage;
- the app is shutting down and its shutdown timeout runs out. Until then, a running job may finish.
  If it is cut off, the run is put back on its queue for another worker.

Pass the token on to everything that takes one.

## Retries

With `MaxAttempts` above 1, a failed or timed-out attempt is tried again after 10 seconds, then 20,
then 40, and so on, waiting at most 10 minutes between attempts. A cancelled run isn't retried.

A run's outcome is one of `Succeeded`, `Failed`, `Cancelled`, `TimedOut`, or `Abandoned`. The last
means the worker running it stopped renewing its lease (it crashed or lost the store) and no
attempts were left.

## Triggering a job

```csharp
public sealed class ImportController(IJobManager jobs)
{
    public async Task<IResult> Import(CancellationToken cancellationToken)
    {
        TriggerResult result = await jobs.TriggerAsync("import-orders", cancellationToken);
        return result.Result == EnqueueResult.Enqueued ? Results.Accepted() : Results.Conflict(result.Result.ToString());
    }
}
```

`TriggerAsync` refuses with:

- `AlreadyActive` when the job doesn't allow overlap and a run is active;
- `NoWorker` when no live worker has the job;
- `JobNotFound` when there's no job with that name.

`IJobManager` also pauses and resumes jobs, cancels runs, and changes schedules. `IJobMonitor`
answers questions: jobs, active runs, history, and servers.

## Checked at build time

Novis's source generator reads your job classes while you build. It writes `AddJobs()`, and it
reports mistakes as compile errors:

| Id | Error |
| --- | --- |
| NOVIS001 | The cron expression doesn't parse. With five fields, it suggests the six-field form. |
| NOVIS002 | Two jobs have the same name. |
| NOVIS003 | The class doesn't implement `IJob`. |
| NOVIS004 | The class is abstract or generic. |
| NOVIS005 | The class is private or protected. |
| NOVIS006 | The class has no public constructor. |
| NOVIS007 | An attribute value is invalid: an empty name, `MaxAttempts` below 1, or a negative timeout. |
| NOVIS008 | The class has both `[RecurringJob]` and `[Job]`. |

`AddJobs()` is internal to the project that has the jobs. To register another project's jobs, give
that project a public method that calls it. To register only some jobs, call
`novis.AddJob<SendDigestJob>()` for each instead.

## Testing a job

`JobContext` can be created directly, so a job can be unit tested without a host:

```csharp
var job = new SendDigestJob(fakeMailer, NullLogger<SendDigestJob>.Instance);
await job.ExecuteAsync(
    new JobContext { JobName = "send-digest", RunId = Guid.NewGuid(), Queue = "mail", ScheduledFor = DateTimeOffset.UtcNow },
    CancellationToken.None);
```

`ReportProgress` does nothing outside a worker.
