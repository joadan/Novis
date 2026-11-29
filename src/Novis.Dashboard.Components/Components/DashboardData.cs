using System.ComponentModel;

namespace Novis.Dashboard.Components;

/// <summary>The color family of a status: maps to the status tokens in the stylesheet. Not supported API.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public enum Tone
{
    /// <summary>Grey: cancelled, skipped, not run yet.</summary>
    Neutral,

    /// <summary>Green: succeeded.</summary>
    Success,

    /// <summary>Red: failed.</summary>
    Failure,

    /// <summary>Blue: running.</summary>
    Running,

    /// <summary>Amber: paused or without a worker.</summary>
    Paused,
}

/// <summary>One bar of a job's recent-runs strip. Not supported API.</summary>
/// <param name="Tone">The bar's color family.</param>
/// <param name="Label">What the bar stands for.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record RunBar(Tone Tone, string Label);

/// <summary>A job as the dashboard shows it.</summary>
internal sealed record JobRow(
    JobSummary Job,
    string Status,
    Tone StatusTone,
    IReadOnlyList<RunBar> Bars,
    JobRun? Running,
    int ConsecutiveFailures,
    JobRunRecord? LastFailure)
{
    public string Name => Job.Definition.Name;

    public bool IsPaused => Job.State.IsPaused;

    public bool IsFailing => StatusTone == Tone.Failure;

    /// <summary>Failed at least twice in a row: shown under "Needs attention".</summary>
    public bool FailingRepeatedly => ConsecutiveFailures >= 2;
}

/// <summary>A running attempt with its latest progress report.</summary>
internal sealed record RunningItem(JobRun Run, JobRunOutput? Progress);

internal sealed record OverviewModel(
    IReadOnlyList<JobRow> Jobs,
    IReadOnlyList<RunningItem> Running,
    int Pending,
    int Succeeded,
    int Failed,
    IReadOnlyList<JobServer> Servers,
    IReadOnlyList<JobRun> ActiveRuns);

internal sealed record JobPageModel(
    JobRow Row,
    JobRun? Pending,
    IReadOnlyList<JobRunRecord> History,
    IReadOnlyList<DateTimeOffset> NextRuns,
    IReadOnlyList<JobRun> ActiveRuns);

/// <summary>Loads what the pages show, through <see cref="IJobDashboardClient"/>.</summary>
internal sealed class DashboardData(IJobDashboardClient client, TimeProvider time)
{
    public const int StripLength = 20;
    public const int HistoryLength = 24;
    private const int StatsPageSize = 500;
    private const int StatsMaxPages = 20;
    private const int OutputScanLimit = 5_000;

    public static readonly TimeSpan StatsWindow = TimeSpan.FromHours(24);

    /// <summary>How often the 24-hour counts are recounted in full.</summary>
    public static readonly TimeSpan StatsRecount = TimeSpan.FromMinutes(5);

    // Per page session (scoped): what earlier refreshes already read.
    private readonly Dictionary<Guid, (long After, JobRunOutput? Latest)> _progress = [];
    private DateTimeOffset? _countedUntil;
    private (int Succeeded, int Failed) _counted;

    public IJobDashboardClient Client => client;

    public async Task<OverviewModel> LoadOverviewAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<JobSummary> jobs = await client.GetJobsAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<JobRun> active = await client.GetActiveRunsAsync(null, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<JobServer> servers = await client.GetServersAsync(cancellationToken).ConfigureAwait(false);

        List<JobRow> rows = new(jobs.Count);
        foreach (JobSummary job in jobs)
        {
            IReadOnlyList<JobRunRecord> recent = (await client.GetHistoryAsync(
                new JobHistoryQuery { JobName = job.Definition.Name, PageSize = StripLength }, cancellationToken).ConfigureAwait(false)).Items;
            rows.Add(Row(job, recent, active));
        }

        foreach (Guid gone in _progress.Keys.Where(id => !active.Any(r => r.Id == id)).ToList())
        {
            _progress.Remove(gone);
        }

        List<RunningItem> running = [];
        foreach (JobRun run in active.Where(r => r.Status == JobRunStatus.Running).OrderBy(r => r.StartedAt))
        {
            running.Add(new RunningItem(run, await LatestProgressAsync(run.Id, cancellationToken).ConfigureAwait(false)));
        }

        (int succeeded, int failed) = await CountRecentOutcomesAsync(cancellationToken).ConfigureAwait(false);
        return new OverviewModel(rows, running, active.Count(r => r.Status == JobRunStatus.Pending), succeeded, failed, servers, active);
    }

    public async Task<JobPageModel?> LoadJobAsync(string jobName, CancellationToken cancellationToken)
    {
        JobSummary? job = (await client.GetJobsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(j => string.Equals(j.Definition.Name, jobName, StringComparison.Ordinal));
        if (job is null)
        {
            return null;
        }

        IReadOnlyList<JobRun> active = await client.GetActiveRunsAsync(jobName, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<JobRunRecord> history = (await client.GetHistoryAsync(
            new JobHistoryQuery { JobName = jobName, PageSize = HistoryLength }, cancellationToken).ConfigureAwait(false)).Items;

        IReadOnlyList<DateTimeOffset> nextRuns = [];
        if (job.Schedule is { } schedule)
        {
            SchedulePreview preview = await client.PreviewScheduleAsync(schedule.Cron, schedule.TimeZoneId, 3, cancellationToken).ConfigureAwait(false);
            nextRuns = preview.Occurrences;
        }

        return new JobPageModel(
            Row(job, [.. history.Take(StripLength)], active),
            active.FirstOrDefault(r => r.Status == JobRunStatus.Pending),
            history,
            nextRuns,
            active);
    }

    /// <summary>Builds a job's row: its status, recent-runs strip, and failure streak.</summary>
    public static JobRow Row(JobSummary job, IReadOnlyList<JobRunRecord> recentNewestFirst, IReadOnlyList<JobRun> activeRuns)
    {
        JobRun? running = activeRuns.FirstOrDefault(r => r.JobName == job.Definition.Name && r.Status == JobRunStatus.Running);
        int streak = recentNewestFirst.TakeWhile(r => IsFailure(r.Outcome)).Count();
        JobRunRecord? lastFailure = recentNewestFirst.FirstOrDefault(r => IsFailure(r.Outcome));

        (string status, Tone tone) = (job, running, recentNewestFirst.FirstOrDefault()) switch
        {
            ({ State.IsPaused: true }, not null, _) => ("Paused · running", Tone.Paused),
            ({ State.IsPaused: true }, _, _) => ("Paused", Tone.Paused),
            ({ IsOrphaned: true }, _, _) => ("No worker", Tone.Paused),
            (_, not null, _) => ("Running", Tone.Running),
            (_, _, { } last) when IsFailure(last.Outcome) => ("Failing", Tone.Failure),
            (_, _, { Outcome: JobRunOutcome.Succeeded }) => ("Succeeded", Tone.Success),
            (_, _, { Outcome: JobRunOutcome.Cancelled }) => ("Cancelled", Tone.Neutral),
            _ => ("Not run yet", Tone.Neutral),
        };

        List<RunBar> bars = [.. recentNewestFirst.Take(StripLength).Reverse().Select(r => new RunBar(OutcomeTone(r.Outcome), r.Outcome.ToString()))];
        if (running is not null)
        {
            if (bars.Count == StripLength)
            {
                bars.RemoveAt(0);
            }

            bars.Add(new RunBar(Tone.Running, "Running"));
        }

        return new JobRow(job, status, tone, bars, running, streak, lastFailure);
    }

    public static bool IsFailure(JobRunOutcome outcome) =>
        outcome is JobRunOutcome.Failed or JobRunOutcome.TimedOut or JobRunOutcome.Abandoned;

    public static Tone OutcomeTone(JobRunOutcome outcome) => outcome switch
    {
        JobRunOutcome.Succeeded => Tone.Success,
        JobRunOutcome.Cancelled => Tone.Neutral,
        _ => Tone.Failure,
    };

    /// <summary>The latest progress report of a run, if any.</summary>
    /// <summary>
    /// A run's latest progress report. Only output after what was read last time is fetched, so a
    /// page refreshing every couple of seconds doesn't read a long run's whole output each time.
    /// </summary>
    public async Task<JobRunOutput?> LatestProgressAsync(Guid runId, CancellationToken cancellationToken)
    {
        (long after, JobRunOutput? latest) = _progress.TryGetValue(runId, out var known) ? known : (0, null);
        while (true)
        {
            IReadOnlyList<JobRunOutput> output = await client.GetOutputAsync(runId, after, OutputScanLimit, cancellationToken).ConfigureAwait(false);
            if (output.Count == 0)
            {
                break;
            }

            after = output[^1].Sequence;
            latest = output.LastOrDefault(o => o.Kind == JobRunOutputKind.Progress) ?? latest;
            if (output.Count < OutputScanLimit)
            {
                break;
            }
        }

        _progress[runId] = (after, latest);
        return latest;
    }

    /// <summary>
    /// Succeeded and failed attempts in the last 24 hours (each count capped at 10,000 records). The
    /// window up to the last full count is reused for <see cref="StatsRecount"/>; each refresh counts
    /// only what completed since, so the dashboard doesn't page through a day of history every few
    /// seconds (over HTTP for the WebAssembly dashboard). Between recounts the far end of the window
    /// lags by up to that long.
    /// </summary>
    private async Task<(int Succeeded, int Failed)> CountRecentOutcomesAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (_countedUntil is not { } until || now - until >= StatsRecount)
        {
            _counted = await CountAsync(now - StatsWindow, now, cancellationToken).ConfigureAwait(false);
            _countedUntil = until = now;
        }

        (int succeeded, int failed) = await CountAsync(until, null, cancellationToken).ConfigureAwait(false);
        return (_counted.Succeeded + succeeded, _counted.Failed + failed);
    }

    private async Task<(int Succeeded, int Failed)> CountAsync(DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        JobHistoryQuery query = new() { From = from, To = to, PageSize = StatsPageSize };
        (int succeeded, int failed) = (0, 0);
        for (int page = 0; page < StatsMaxPages; page++)
        {
            JobHistoryPage result = await client.GetHistoryAsync(query, cancellationToken).ConfigureAwait(false);
            succeeded += result.Items.Count(r => r.Outcome == JobRunOutcome.Succeeded);
            failed += result.Items.Count(r => IsFailure(r.Outcome));
            if (result.ContinuationToken is null)
            {
                break;
            }

            query = query with { ContinuationToken = result.ContinuationToken };
        }

        return (succeeded, failed);
    }
}
