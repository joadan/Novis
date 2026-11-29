using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Novis.Http;
using Novis.Storage;

namespace Novis.AspNetCore;

/// <summary>
/// The endpoints. Each is a thin translation of <see cref="IJobMonitor"/>, <see cref="IJobManager"/>,
/// <see cref="IJobEventBus"/> and <see cref="IJobEventStore"/> to HTTP:
/// <list type="bullet">
/// <item>an unknown job or run is 404 (problem details);</item>
/// <item>a command's business result (a run already active, no worker, an invalid cron) is in the
/// body, not the status code, except that an invalid schedule change is 400;</item>
/// <item>bad query parameters are 400 (problem details).</item>
/// </list>
/// </summary>
internal static class NovisApiEndpoints
{
    public const int DefaultOutputLimit = 500;
    public const int MaxOutputLimit = 5_000;
    public const int MaxHistoryPageSize = 500;
    public const int DefaultPreviewCount = 5;
    public const int MaxPreviewCount = 100;

    private static NovisJsonContext Json => NovisJsonContext.Default;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("jobs", GetJobsAsync)
            .WithSummary("Lists all jobs with their state, latest result, and whether a live worker has them.")
            .Produces<IReadOnlyList<JobSummary>>();
        api.MapGet("jobs/{name}", GetJobAsync)
            .WithSummary("Returns one job.")
            .Produces<JobSummary>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapDelete("jobs/{name}", RemoveJobAsync)
            .WithSummary("Removes a job's definition, state, and pending runs; meant for jobs no worker has any more. History is kept.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("jobs/{name}/trigger", TriggerAsync)
            .WithSummary("Enqueues a run now, outside the schedule. The body says whether it was enqueued, already active, or refused for lack of a worker.")
            .Produces<TriggerResult>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("jobs/{name}/pause", PauseAsync)
            .WithSummary("Stops the scheduler from creating runs for the job. Active runs continue.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("jobs/{name}/resume", ResumeAsync)
            .WithSummary("Resumes the job from its next occurrence; missed occurrences are skipped.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPut("jobs/{name}/schedule", SetScheduleAsync)
            .WithSummary("Overrides the job's schedule until it is reset. Validated first: an invalid cron or time zone is 400 with the reason in the body.")
            .Accepts<ScheduleChangeRequest>("application/json")
            .Produces<ScheduleChangeResult>()
            .Produces<ScheduleChangeResult>(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapDelete("jobs/{name}/schedule", ResetScheduleAsync)
            .WithSummary("Removes the schedule override, so the schedule from code and configuration applies again.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("runs", GetActiveRunsAsync)
            .WithSummary("Lists pending and running runs, optionally of one job (?job=).")
            .Produces<IReadOnlyList<JobRun>>();
        api.MapPost("runs/{id:guid}/cancel", CancelRunAsync)
            .WithSummary("Requests cancellation of an active run.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapGet("runs/{id:guid}/output", GetOutputAsync)
            .WithSummary("Returns a run's captured log lines and progress reports after a sequence number (?after=, ?limit=).")
            .Produces<IReadOnlyList<JobRunOutput>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        api.MapGet("history", GetHistoryAsync)
            .WithSummary("Returns a page of run history, newest first. Filter with ?job=, ?outcome=, ?from=, ?to=; page with ?pageSize= and ?continuationToken=.")
            .Produces<JobHistoryPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        api.MapGet("servers", GetServersAsync)
            .WithSummary("Lists the live servers (processes running Novis) with their roles, queues, and jobs.")
            .Produces<IReadOnlyList<JobServer>>();
        api.MapGet("schedules/preview", PreviewSchedule)
            .WithSummary("Validates a schedule and returns its next occurrences (?cron=, ?timeZone=, ?count=), computed as the scheduler does.")
            .Produces<SchedulePreview>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        api.MapGet("timezones", GetTimeZoneIds)
            .WithSummary("Lists the IANA time zone ids this server knows, as suggestions. Other ids the scheduler accepts work too.")
            .Produces<IReadOnlyList<string>>();

        api.MapGet("events", GetEvents)
            .WithSummary("Streams state events as server-sent events, each with its log position as the event id. Resume with Last-Event-ID (or ?after=); without either, only new events are sent.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream");
    }

    // ---- Jobs ---------------------------------------------------------------------------------

    private static async Task<IResult> GetJobsAsync(IJobMonitor monitor, IOptions<NovisApiOptions> options, IHostEnvironment environment, CancellationToken cancellationToken)
    {
        IReadOnlyList<JobSummary> jobs = await monitor.GetJobsAsync(cancellationToken).ConfigureAwait(false);
        bool details = ShowErrorDetails(options, environment);
        return TypedResults.Json<IReadOnlyList<JobSummary>>([.. jobs.Select(j => Redact(j, details))], Json.IReadOnlyListJobSummary);
    }

    private static async Task<IResult> GetJobAsync(string name, IJobMonitor monitor, IOptions<NovisApiOptions> options, IHostEnvironment environment, CancellationToken cancellationToken) =>
        await monitor.GetJobAsync(name, cancellationToken).ConfigureAwait(false) is { } job
            ? TypedResults.Json(Redact(job, ShowErrorDetails(options, environment)), Json.JobSummary)
            : JobNotFound(name);

    private static async Task<IResult> RemoveJobAsync(string name, IJobManager manager, CancellationToken cancellationToken) =>
        await manager.RemoveJobAsync(name, cancellationToken).ConfigureAwait(false) ? TypedResults.NoContent() : JobNotFound(name);

    private static async Task<IResult> TriggerAsync(string name, IJobManager manager, CancellationToken cancellationToken)
    {
        TriggerResult result = await manager.TriggerAsync(name, cancellationToken).ConfigureAwait(false);
        return result.Result == EnqueueResult.JobNotFound ? JobNotFound(name) : TypedResults.Json(result, Json.TriggerResult);
    }

    private static async Task<IResult> PauseAsync(string name, IJobManager manager, CancellationToken cancellationToken) =>
        await manager.PauseAsync(name, cancellationToken).ConfigureAwait(false) ? TypedResults.NoContent() : JobNotFound(name);

    private static async Task<IResult> ResumeAsync(string name, IJobManager manager, CancellationToken cancellationToken) =>
        await manager.ResumeAsync(name, cancellationToken).ConfigureAwait(false) ? TypedResults.NoContent() : JobNotFound(name);

    private static async Task<IResult> SetScheduleAsync(string name, HttpRequest request, IJobManager manager, CancellationToken cancellationToken)
    {
        ScheduleChangeRequest? change;
        try
        {
            change = await request.ReadFromJsonAsync(Json.ScheduleChangeRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Malformed JSON, or not JSON at all (InvalidOperationException for another content type).
            return BadRequest("The body must be JSON: {\"cron\": \"...\", \"timeZoneId\": \"...\"}.");
        }

        if (change is null)
        {
            return BadRequest("The body must be JSON: {\"cron\": \"...\", \"timeZoneId\": \"...\"}.");
        }

        ScheduleChangeResult result = await manager.SetScheduleAsync(name, change.Cron, change.TimeZoneId, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            ScheduleStatus.Ok => TypedResults.Json(result, Json.ScheduleChangeResult),
            ScheduleStatus.JobNotFound => JobNotFound(name),
            _ => TypedResults.Json(result, Json.ScheduleChangeResult, statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private static async Task<IResult> ResetScheduleAsync(string name, IJobManager manager, CancellationToken cancellationToken) =>
        (await manager.ResetScheduleAsync(name, cancellationToken).ConfigureAwait(false)).Status == ScheduleStatus.JobNotFound
            ? JobNotFound(name)
            : TypedResults.NoContent();

    // ---- Runs ---------------------------------------------------------------------------------

    private static async Task<IResult> GetActiveRunsAsync([FromQuery(Name = "job")] string? job, IJobMonitor monitor, CancellationToken cancellationToken)
    {
        IReadOnlyList<JobRun> runs = await monitor.GetActiveRunsAsync(string.IsNullOrEmpty(job) ? null : job, cancellationToken).ConfigureAwait(false);
        return TypedResults.Json<IReadOnlyList<JobRun>>([.. runs.Select(r => r with { LeaseId = null })], Json.IReadOnlyListJobRun);
    }

    private static async Task<IResult> CancelRunAsync(Guid id, IJobManager manager, CancellationToken cancellationToken) =>
        await manager.CancelRunAsync(id, cancellationToken).ConfigureAwait(false)
            ? TypedResults.NoContent()
            : NotFound($"No active run has the id {id}. It may have finished already.");

    private static async Task<IResult> GetOutputAsync(
        Guid id,
        [FromQuery(Name = "after")] long? after,
        [FromQuery(Name = "limit")] int? limit,
        IJobEventStore events,
        CancellationToken cancellationToken)
    {
        int take = limit ?? DefaultOutputLimit;
        if (take is < 1 or > MaxOutputLimit)
        {
            return BadRequest($"limit must be between 1 and {MaxOutputLimit}.");
        }

        IReadOnlyList<JobRunOutput> output = await events.GetOutputAsync(id, after ?? 0, take, cancellationToken).ConfigureAwait(false);
        return TypedResults.Json(output, Json.IReadOnlyListJobRunOutput);
    }

    // ---- History, servers, schedules ------------------------------------------------------------

    private static async Task<IResult> GetHistoryAsync(
        [FromQuery(Name = "job")] string? job,
        [FromQuery(Name = "outcome")] string? outcome,
        [FromQuery(Name = "from")] DateTimeOffset? from,
        [FromQuery(Name = "to")] DateTimeOffset? to,
        [FromQuery(Name = "pageSize")] int? pageSize,
        [FromQuery(Name = "continuationToken")] string? continuationToken,
        IJobMonitor monitor,
        IOptions<NovisApiOptions> options,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        JobRunOutcome? outcomeFilter = null;
        if (!string.IsNullOrEmpty(outcome))
        {
            if (!Enum.TryParse(outcome, ignoreCase: true, out JobRunOutcome parsed) || !Enum.IsDefined(parsed))
            {
                return BadRequest($"outcome must be one of {string.Join(", ", Enum.GetNames<JobRunOutcome>())}.");
            }

            outcomeFilter = parsed;
        }

        JobHistoryQuery query = new() { JobName = string.IsNullOrEmpty(job) ? null : job, Outcome = outcomeFilter, From = from, To = to, ContinuationToken = continuationToken };
        if (pageSize is { } size)
        {
            if (size is < 1 or > MaxHistoryPageSize)
            {
                return BadRequest($"pageSize must be between 1 and {MaxHistoryPageSize}.");
            }

            query = query with { PageSize = size };
        }

        JobHistoryPage page;
        try
        {
            page = await monitor.GetHistoryAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message); // a malformed continuation token
        }

        bool details = ShowErrorDetails(options, environment);
        return TypedResults.Json(details ? page : page with { Items = [.. page.Items.Select(r => Redact(r)!)] }, Json.JobHistoryPage);
    }

    private static async Task<IResult> GetServersAsync(IJobMonitor monitor, CancellationToken cancellationToken) =>
        TypedResults.Json(await monitor.GetServersAsync(cancellationToken).ConfigureAwait(false), Json.IReadOnlyListJobServer);

    private static IResult PreviewSchedule(
        [FromQuery(Name = "cron")] string? cron,
        [FromQuery(Name = "timeZone")] string? timeZone,
        [FromQuery(Name = "count")] int? count,
        IJobMonitor monitor)
    {
        int take = count ?? DefaultPreviewCount;
        return take is < 1 or > MaxPreviewCount
            ? BadRequest($"count must be between 1 and {MaxPreviewCount}.")
            : TypedResults.Json(monitor.PreviewSchedule(cron ?? "", timeZone, take), Json.SchedulePreview);
    }

    private static IResult GetTimeZoneIds() => TypedResults.Json(TimeZoneIds.Value, Json.IReadOnlyListString);

    // ---- Events -------------------------------------------------------------------------------

    private static ServerSentEventsResult<string> GetEvents(
        [FromQuery(Name = "after")] long? after,
        [FromHeader(Name = "Last-Event-ID")] string? lastEventId,
        IJobEventBus bus,
        CancellationToken cancellationToken)
    {
        // An EventSource reconnecting sends the last id it saw; it wins over the query string it was opened with.
        long? start = long.TryParse(lastEventId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : after;
        return TypedResults.ServerSentEvents(StreamAsync(bus, start, cancellationToken));
    }

    /// <summary>
    /// Writes each event as JSON with its position as the SSE id. If this subscriber falls too far behind
    /// (the bus's buffer overflows) the stream ends, and the client resumes from the last id it got.
    /// </summary>
    private static async IAsyncEnumerable<SseItem<string>> StreamAsync(IJobEventBus bus, long? after, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IAsyncEnumerator<JobEvent> events = bus.SubscribeAsync(after, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await events.MoveNextAsync().ConfigureAwait(false))
                    {
                        yield break;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    yield break; // the client went away
                }
                catch (InvalidOperationException)
                {
                    yield break; // fell behind; the client reconnects with Last-Event-ID
                }

                JobEvent current = events.Current;
                yield return new SseItem<string>(JsonSerializer.Serialize(current, Json.JobEvent))
                {
                    EventId = current.Position.ToString(CultureInfo.InvariantCulture),
                };
            }
        }
        finally
        {
            await events.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private static ProblemHttpResult JobNotFound(string name) =>
        NotFound($"There's no job named '{name}'. It may have been removed, or no worker has published it yet.");

    private static ProblemHttpResult NotFound(string detail) =>
        TypedResults.Problem(detail, statusCode: StatusCodes.Status404NotFound, title: "Not found");

    private static ProblemHttpResult BadRequest(string detail) =>
        TypedResults.Problem(detail, statusCode: StatusCodes.Status400BadRequest, title: "Bad request");

    private static bool ShowErrorDetails(IOptions<NovisApiOptions> options, IHostEnvironment environment) =>
        options.Value.ShowErrorDetails ?? environment.IsDevelopment();

    private static JobSummary Redact(JobSummary job, bool details) =>
        details ? job : job with { LastRun = Redact(job.LastRun) };

    private static JobRunRecord? Redact(JobRunRecord? record) =>
        record?.Error is { Details: not null } error ? record with { Error = error with { Details = null } } : record;

    /// <summary>
    /// The machine's zones as IANA ids, plus UTC. Windows lists its own ids, each mapped to one IANA id;
    /// other IANA ids are still accepted by the scheduler. (The dashboard lists them the same way.)
    /// </summary>
    private static readonly Lazy<IReadOnlyList<string>> TimeZoneIds = new(static () =>
    {
        SortedSet<string> ids = new(StringComparer.Ordinal) { "UTC" };
        foreach (TimeZoneInfo zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (zone.HasIanaId)
            {
                ids.Add(zone.Id);
            }
            else if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out string? iana))
            {
                ids.Add(iana);
            }
        }

        return [.. ids];
    });
}
