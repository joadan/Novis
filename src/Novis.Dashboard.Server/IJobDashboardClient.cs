namespace Novis.Dashboard.Server;

/// <summary>
/// Everything the dashboard's components read and do. The in-process implementation goes straight to
/// <see cref="IJobMonitor"/>, <see cref="IJobManager"/> and <see cref="IJobEventBus"/>; an HTTP
/// implementation (for the WebAssembly shell) can replace it without changing the components.
/// </summary>
public interface IJobDashboardClient
{
    /// <summary>All jobs with their state, latest result, and orphan status.</summary>
    Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken);

    /// <summary>Pending and running runs, optionally for one job.</summary>
    Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken);

    /// <summary>A page of run history. Error details are left out unless the dashboard may show them.</summary>
    Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken);

    /// <summary>The live servers.</summary>
    Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken);

    /// <summary>A run's captured output after <paramref name="afterSequence"/>.</summary>
    Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken);

    /// <summary>The next occurrences of a schedule, computed as the scheduler does.</summary>
    Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId, int count, CancellationToken cancellationToken);

    /// <summary>
    /// The time zone ids the scheduler knows, as suggestions for the schedule editor. Other ids the
    /// scheduler accepts (any IANA id on Windows, for example) can still be typed.
    /// </summary>
    Task<IReadOnlyList<string>> GetTimeZoneIdsAsync(CancellationToken cancellationToken);

    /// <summary>Overrides a recurring job's schedule; see <see cref="IJobManager.SetScheduleAsync"/>.</summary>
    Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken);

    /// <summary>Removes a job's schedule override; see <see cref="IJobManager.ResetScheduleAsync"/>.</summary>
    Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Enqueues a run now.</summary>
    Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Pauses scheduling of a job.</summary>
    Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Resumes scheduling of a job from its next occurrence.</summary>
    Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Requests cancellation of an active run.</summary>
    Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Removes an (orphaned) job.</summary>
    Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Streams state events from now (or after a position) until cancelled.</summary>
    IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, CancellationToken cancellationToken);
}
