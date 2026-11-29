using System.Runtime.CompilerServices;
using System.Threading.Channels;

using Cronos;

namespace Novis.Dashboard.Server.Tests;

/// <summary>An <see cref="IJobDashboardClient"/> over in-memory lists that records the commands it gets.</summary>
internal sealed class FakeDashboardClient : IJobDashboardClient
{
    public List<JobSummary> Jobs { get; } = [];
    private readonly Channel<JobEvent> _events = Channel.CreateUnbounded<JobEvent>();

    public List<JobRun> ActiveRuns { get; } = [];
    public List<JobRunRecord> History { get; } = [];
    public List<JobServer> Servers { get; } = [];
    public List<JobRunOutput> Output { get; } = [];
    public List<DateTimeOffset> NextRuns { get; } = [];
    public List<string> Commands { get; } = [];
    public EnqueueResult TriggerResult { get; set; } = EnqueueResult.Enqueued;
    public List<(string Cron, string? TimeZoneId)> Previews { get; } = [];
    public ScheduleChangeResult? NextScheduleResult { get; set; }
    public DateTimeOffset Now { get; set; } = DashboardTestContext.Now;

    public Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<JobSummary>>([.. Jobs]);

    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobRun>>([.. ActiveRuns.Where(r => jobName is null || r.JobName == jobName)]);

    /// <summary>Every history query, in order.</summary>
    public List<JobHistoryQuery> HistoryQueries { get; } = [];

    /// <summary>Every output request: the run and the sequence it asked after.</summary>
    public List<(Guid RunId, long AfterSequence)> OutputRequests { get; } = [];

    public Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken)
    {
        HistoryQueries.Add(query);
        return Task.FromResult(new JobHistoryPage(
            [.. History
                .Where(r => (query.JobName is null || r.JobName == query.JobName)
                    && (query.From is null || r.CompletedAt >= query.From)
                    && (query.To is null || r.CompletedAt < query.To))
                .OrderByDescending(r => r.CompletedAt)
                .Take(query.PageSize)],
            null));
    }

    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<JobServer>>([.. Servers]);

    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken)
    {
        OutputRequests.Add((runId, afterSequence));
        return Task.FromResult<IReadOnlyList<JobRunOutput>>([.. Output.Where(o => o.RunId == runId && o.Sequence > afterSequence).Take(limit)]);
    }

    /// <summary>Validates and computes occurrences like the scheduler, unless <see cref="NextRuns"/> are given.</summary>
    public Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId, int count, CancellationToken cancellationToken)
    {
        Previews.Add((cron, timeZoneId));
        if (NextRuns.Count > 0)
        {
            return Task.FromResult(new SchedulePreview(ScheduleStatus.Ok, null, [.. NextRuns.Take(count)]));
        }

        CronExpression expression;
        try
        {
            expression = CronExpression.Parse(cron, CronFormat.IncludeSeconds);
        }
        catch (CronFormatException ex)
        {
            return Task.FromResult(new SchedulePreview(ScheduleStatus.InvalidCron, $"'{cron}' is not a valid cron expression: {ex.Message}", []));
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId ?? "UTC", out TimeZoneInfo? zone))
        {
            return Task.FromResult(new SchedulePreview(ScheduleStatus.UnknownTimeZone, $"'{timeZoneId}' is not a known time zone.", []));
        }

        return Task.FromResult(new SchedulePreview(ScheduleStatus.Ok, null, [.. expression.GetOccurrences(Now, Now.AddYears(1), zone, fromInclusive: false).Take(count)]));
    }

    public Task<IReadOnlyList<string>> GetTimeZoneIdsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(["America/New_York", "Asia/Tokyo", "Europe/Stockholm", "UTC"]);

    public Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken)
    {
        Commands.Add($"set-schedule {jobName} {cron} {timeZoneId}");
        if (NextScheduleResult is { } result)
        {
            NextScheduleResult = null;
            return Task.FromResult(result);
        }

        Update(jobName, state => state with { ScheduleOverride = new JobScheduleOverride { Cron = cron, TimeZoneId = timeZoneId, SetAt = Now } });
        return Task.FromResult(new ScheduleChangeResult(ScheduleStatus.Ok));
    }

    public Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken)
    {
        Commands.Add($"reset-schedule {jobName}");
        Update(jobName, state => state with { ScheduleOverride = null });
        return Task.FromResult(new ScheduleChangeResult(ScheduleStatus.Ok));
    }

    public Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken)
    {
        Commands.Add($"trigger {jobName}");
        if (TriggerResult != EnqueueResult.Enqueued)
        {
            return Task.FromResult(new TriggerResult(TriggerResult, null));
        }

        // Like a store: the triggered run waits on its queue until a worker claims it.
        JobRun run = new()
        {
            Id = Guid.NewGuid(),
            JobName = jobName,
            Queue = "default",
            Trigger = JobRunTrigger.Manual,
            ScheduledFor = Now,
            EnqueuedAt = Now,
            DueAt = Now,
        };
        ActiveRuns.Add(run);
        return Task.FromResult(new TriggerResult(TriggerResult, run.Id));
    }

    public Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken) => SetPaused(jobName, true);

    public Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken) => SetPaused(jobName, false);

    public Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken)
    {
        Commands.Add($"cancel {runId}");
        return Task.FromResult(true);
    }

    public Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken)
    {
        Commands.Add($"remove {jobName}");
        Jobs.RemoveAll(j => j.Definition.Name == jobName);
        return Task.FromResult(true);
    }

    /// <summary>Delivers an event to the pages subscribed through <see cref="SubscribeAsync"/>.</summary>
    public void Publish(JobEvent jobEvent) => _events.Writer.TryWrite(jobEvent);

    public async IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (JobEvent jobEvent in _events.Reader.ReadAllAsync(cancellationToken))
        {
            yield return jobEvent;
        }
    }

    private Task<bool> SetPaused(string jobName, bool paused)
    {
        Commands.Add($"{(paused ? "pause" : "resume")} {jobName}");
        Update(jobName, state => state with { IsPaused = paused });
        return Task.FromResult(true);
    }

    private void Update(string jobName, Func<JobState, JobState> change)
    {
        int index = Jobs.FindIndex(j => j.Definition.Name == jobName);
        Jobs[index] = Jobs[index] with { State = change(Jobs[index].State) };
    }
}
