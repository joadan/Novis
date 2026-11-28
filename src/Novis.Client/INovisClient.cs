namespace Novis.Client;

/// <summary>
/// The Novis HTTP API (mapped with <c>MapNovisApi</c>) as .NET calls. Mirrors
/// <see cref="IJobMonitor"/> and <see cref="IJobManager"/>: an unknown job is <see langword="null"/> or
/// <see langword="false"/>, not an exception. Other failures (no access, bad input, server errors) throw
/// <see cref="HttpRequestException"/> with <see cref="HttpRequestException.StatusCode"/> set.
/// </summary>
public interface INovisClient
{
    /// <summary>All jobs with their state, latest result, and whether a live worker has them.</summary>
    Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken = default);

    /// <summary>One job, or <see langword="null"/> if no job has that name.</summary>
    Task<JobSummary?> GetJobAsync(string jobName, CancellationToken cancellationToken = default);

    /// <summary>Pending and running runs, optionally of one job.</summary>
    Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName = null, CancellationToken cancellationToken = default);

    /// <summary>A page of run history, newest first.</summary>
    Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken = default);

    /// <summary>The live servers.</summary>
    Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken = default);

    /// <summary>Up to <paramref name="limit"/> (at most 5,000) of a run's log lines and progress reports after <paramref name="afterSequence"/>.</summary>
    Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence = 0, int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>Validates a schedule and returns its next <paramref name="count"/> (1–100) occurrences.</summary>
    Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId = null, int count = 5, CancellationToken cancellationToken = default);

    /// <summary>The IANA time zone ids the server knows, as suggestions.</summary>
    Task<IReadOnlyList<string>> GetTimeZoneIdsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Enqueues a run now. The result says whether it was enqueued, or why not; an unknown job is
    /// <see cref="EnqueueResult.JobNotFound"/>.
    /// </summary>
    Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken = default);

    /// <summary>Pauses scheduling of a job.</summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken = default);

    /// <summary>Resumes scheduling of a job from its next occurrence.</summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Overrides a recurring job's schedule; see <see cref="IJobManager.SetScheduleAsync"/>. An invalid
    /// cron or time zone, or an unknown job, is a result, not an exception.
    /// </summary>
    Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken = default);

    /// <summary>Removes a job's schedule override; see <see cref="IJobManager.ResetScheduleAsync"/>.</summary>
    Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken = default);

    /// <summary>Requests cancellation of an active run.</summary>
    /// <returns><see langword="false"/> if no active run has that id.</returns>
    Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Removes a job no worker has any more; see <see cref="IJobManager.RemoveJobAsync"/>.</summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams state events until <paramref name="cancellationToken"/> is signalled. A dropped
    /// connection is resumed after the last event received, so no event is missed or repeated (as long
    /// as the server still keeps it; see <see cref="IJobEventBus"/>).
    /// </summary>
    /// <param name="afterPosition">Start after this position; <see langword="null"/> for new events only.</param>
    /// <param name="cancellationToken">Ends the stream.</param>
    /// <exception cref="HttpRequestException">The server refused the stream (for example 401).</exception>
    IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition = null, CancellationToken cancellationToken = default);
}
