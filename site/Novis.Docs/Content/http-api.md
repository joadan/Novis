`Novis.AspNetCore` serves Novis over HTTP: minimal API endpoints with OpenAPI metadata, and live
events as server-sent events. `Novis.Client` is a typed .NET client for it. They're for scripts,
other services, and dashboards of your own.

## Serving the API

```csharp
builder.Services.AddNovisApi();
// ...
app.MapNovisApi("/novis/api").RequireAuthorization("NovisAdmins");
```

`MapNovisApi` returns the route group, so you can add authorization, rate limiting, or CORS to it.
Like the dashboard, the API admits anonymous callers only in Development (`NovisApiOptions.AllowAnonymous`),
and includes stack traces only in Development (`ShowErrorDetails`).

The [WebAssembly dashboard](docs/dashboard#webassembly) serves this API for you, at `/novis/api`.

## Endpoints

| Method and path | What it does |
| --- | --- |
| `GET jobs` | All jobs, with their state, schedule, and latest result. |
| `GET jobs/{name}` | One job. |
| `DELETE jobs/{name}` | Removes an orphaned job. |
| `POST jobs/{name}/trigger` | Runs the job now. |
| `POST jobs/{name}/pause` | Pauses its schedule. |
| `POST jobs/{name}/resume` | Resumes its schedule. |
| `PUT jobs/{name}/schedule` | Overrides its cron or time zone. |
| `DELETE jobs/{name}/schedule` | Goes back to the schedule in code. |
| `GET runs?job=` | Pending and running runs. |
| `POST runs/{id}/cancel` | Asks for a run to be cancelled. |
| `GET runs/{id}/output?after=&limit=` | A run's log lines and progress after a sequence number. |
| `GET history?job=&outcome=&from=&to=&pageSize=&continuationToken=` | Finished runs, newest first, a page at a time. |
| `GET servers` | The live servers and their roles. |
| `GET schedules/preview?cron=&timeZone=&count=` | The next occurrences of a schedule. |
| `GET timezones` | Time zone ids the scheduler knows. |
| `GET events?after=` | Live events, as server-sent events. |

## Live events

`GET events` streams state changes as server-sent events: runs enqueued, started, retrying and
completed, jobs paused, resumed, or removed, schedule changes, and servers coming and going. Each
event's id is its position in the log. A reconnecting client sends `Last-Event-ID` (browsers do this
themselves) and misses nothing. Without one, only new events are sent.

Run output isn't sent as events, because a busy job would flood the stream. Read it from
`runs/{id}/output`.

## The .NET client

```csharp
builder.Services.AddNovisClient(new Uri("https://admin.example.com/novis/api/"));

// Then inject INovisClient anywhere:
public sealed class Deployment(INovisClient novis)
{
    public async Task RebuildIndexAsync(CancellationToken cancellationToken)
    {
        TriggerResult result = await novis.TriggerAsync("rebuild-search-index", cancellationToken);
        if (result is { Result: EnqueueResult.Enqueued, RunId: { } runId })
        {
            await foreach (JobEvent e in novis.SubscribeAsync(cancellationToken: cancellationToken))
            {
                if (e.RunId == runId && e.Kind == JobEventKind.RunCompleted)
                {
                    Console.WriteLine($"Finished: {e.Outcome}");
                    break;
                }
            }
        }
    }
}
```

`AddNovisClient` returns the `IHttpClientBuilder`, so you can add a handler that signs requests, or
resilience. Without DI, `new NovisClient(httpClient)` works too. The client's types are the same
records the API and the in-process services use (`JobSummary`, `JobRun`, `JobEvent` and so on),
serialized with source-generated JSON, so the client works in trimmed and native AOT apps.

The repository's `samples/Novis.Samples.ApiClient` triggers a job and follows it to the end, printing
its output as it runs.
