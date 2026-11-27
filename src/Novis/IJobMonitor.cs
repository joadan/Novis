namespace Novis;

/// <summary>
/// Read-only queries over jobs and runs. The in-process API (layer 1) that the HTTP endpoints,
/// typed client, and dashboard are built on.
/// </summary>
public interface IJobMonitor
{
    /// <summary>Returns all jobs with their state and latest result.</summary>
    Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken);

    /// <summary>Returns one job, or <see langword="null"/> if no job has that name.</summary>
    Task<JobSummary?> GetJobAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Returns pending and running runs, optionally for one job.</summary>
    Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken);

    /// <summary>Returns a page of run history.</summary>
    Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken);

    /// <summary>Returns the live servers.</summary>
    Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Validates a schedule and returns its next occurrences from now, computed exactly as the
    /// scheduler does (Cronos with seconds, the time zone's daylight saving rules). For the edit
    /// dialog's preview, before <see cref="IJobManager.SetScheduleAsync"/>, and for a job's upcoming runs.
    /// </summary>
    /// <param name="cron">A six-field cron expression with seconds.</param>
    /// <param name="timeZoneId">An IANA time zone id; <see langword="null"/> means UTC.</param>
    /// <param name="count">How many occurrences to return (1–100).</param>
    SchedulePreview PreviewSchedule(string cron, string? timeZoneId, int count);
}

/// <summary>A job as listed by <see cref="IJobMonitor"/>.</summary>
/// <param name="Definition">The job's definition.</param>
/// <param name="State">The job's scheduling state.</param>
/// <param name="LastRun">The newest history record, or <see langword="null"/> if the job never ran.</param>
/// <param name="IsOrphaned">
/// Whether no live server can run the job (it was removed from code, or no worker is up). Orphaned
/// jobs get no scheduled runs and can be removed with <see cref="IJobManager.RemoveJobAsync"/>.
/// </param>
public sealed record JobSummary(JobDefinition Definition, JobState State, JobRunRecord? LastRun, bool IsOrphaned)
{
    /// <summary>The schedule the scheduler uses; <see langword="null"/> for a job without a schedule.</summary>
    public JobSchedule? Schedule => JobSchedule.Effective(Definition, State);

    /// <summary>The schedule from code and configuration, before any dashboard override.</summary>
    public JobSchedule? ConfiguredSchedule => Definition.Cron is { } cron ? new JobSchedule(cron, Definition.TimeZoneId) : null;

    /// <summary>Whether the schedule was edited in the dashboard (shown as "edited").</summary>
    public bool IsScheduleOverridden => Definition.Cron is not null && State.ScheduleOverride is not null;
}
