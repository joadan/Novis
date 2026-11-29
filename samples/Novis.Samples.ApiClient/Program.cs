using Novis;
using Novis.Client;

// Runs a job through the Novis HTTP API and follows it to the end, as a script or another service
// would: lists the jobs, triggers one, prints its live output, and reports how it ended.
//
//   pwsh samples/run-two-process.ps1                                 (in one terminal)
//   dotnet run --project samples/Novis.Samples.ApiClient             (in another)
//   dotnet run --project samples/Novis.Samples.ApiClient -- send-digest-emails
//
// The API address defaults to the admin app's; set NOVIS_API to use another.

string jobName = args.Length > 0 ? args[0] : "rebuild-search-index";
Uri api = new(Environment.GetEnvironmentVariable("NOVIS_API") ?? "http://localhost:5190/novis/api/");

using HttpClient http = new() { BaseAddress = api };
NovisClient novis = new(http);
using CancellationTokenSource stop = new(TimeSpan.FromMinutes(5));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

Console.WriteLine($"Jobs at {api}:");
foreach (JobSummary job in await novis.GetJobsAsync(stop.Token))
{
    string schedule = job.Schedule is { } s ? $"{s.Cron} ({s.TimeZoneId ?? "UTC"})" : "Run now only";
    string last = job.LastRun is { } run ? $"last {run.Outcome} {run.CompletedAt:u}" : "never ran";
    Console.WriteLine($"  {job.Definition.Name,-24} {schedule,-36} {(job.State.IsPaused ? "paused, " : "")}{last}");
}

// Events say when the run starts and ends; output isn't an event (it would flood the log), so it's
// read every second. The stream starts with new events only, so a run that ends before it connects
// is caught by the check on active runs.
IAsyncEnumerator<JobEvent> events = novis.SubscribeAsync(cancellationToken: stop.Token).GetAsyncEnumerator(stop.Token);
Task<bool> next = events.MoveNextAsync().AsTask();

TriggerResult trigger = await novis.TriggerAsync(jobName, stop.Token);
if (trigger is not { Result: EnqueueResult.Enqueued, RunId: { } runId })
{
    Console.WriteLine();
    Console.WriteLine($"{jobName}: not started ({trigger.Result}).");
    await stop.CancelAsync();
    await DisposeQuietlyAsync(events, next);
    return 1;
}

Console.WriteLine();
Console.WriteLine($"{jobName}: run {runId} queued.");
long afterSequence = 0;
try
{
    while (true)
    {
        Task woke = await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(1), stop.Token));
        afterSequence = await PrintOutputAsync(runId, afterSequence);

        if (woke == next && await next)
        {
            JobEvent jobEvent = events.Current;
            next = events.MoveNextAsync().AsTask();
            if (jobEvent.RunId != runId)
            {
                continue;
            }

            if (jobEvent.Kind == JobEventKind.RunStarted)
            {
                Console.WriteLine($"Started on {jobEvent.WorkerId}.");
            }
            else if (jobEvent.Kind == JobEventKind.RunRetrying)
            {
                Console.WriteLine($"Attempt {jobEvent.Attempt} ended {jobEvent.Outcome}; retrying.");
            }
            else if (jobEvent.Kind == JobEventKind.RunCompleted)
            {
                return Finished(jobEvent.Outcome);
            }
        }
        else if (!(await novis.GetActiveRunsAsync(jobName, stop.Token)).Any(r => r.Id == runId))
        {
            // Ended without us seeing the event: its outcome is in the history.
            JobHistoryPage history = await novis.GetHistoryAsync(new JobHistoryQuery { JobName = jobName, PageSize = 10 }, stop.Token);
            return Finished(history.Items.FirstOrDefault(r => r.RunId == runId)?.Outcome);
        }
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.WriteLine("Stopped following; the run goes on.");
    return 1;
}
finally
{
    await stop.CancelAsync();
    await DisposeQuietlyAsync(events, next);
}

int Finished(JobRunOutcome? outcome)
{
    Console.WriteLine($"Finished: {outcome?.ToString() ?? "unknown"}.");
    return outcome == JobRunOutcome.Succeeded ? 0 : 1;
}

async Task<long> PrintOutputAsync(Guid run, long after)
{
    foreach (JobRunOutput line in await novis.GetOutputAsync(run, after, cancellationToken: stop.Token))
    {
        after = line.Sequence;
        Console.WriteLine(line.Kind == JobRunOutputKind.Progress
            ? $"  [{line.Percent,3:0}%] {line.Message}"
            : $"  {line.Timestamp:HH:mm:ss} {line.Level} {line.Message}");
    }

    return after;
}

static async Task DisposeQuietlyAsync(IAsyncEnumerator<JobEvent> events, Task<bool> pending)
{
    try
    {
        await pending;
    }
    catch (OperationCanceledException)
    {
    }

    await events.DisposeAsync();
}
