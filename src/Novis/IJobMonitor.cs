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
}

/// <summary>A job as listed by <see cref="IJobMonitor"/>.</summary>
/// <param name="Definition">The job's definition.</param>
/// <param name="State">The job's scheduling state.</param>
/// <param name="LastRun">The newest history record, or <see langword="null"/> if the job never ran.</param>
public sealed record JobSummary(JobDefinition Definition, JobState State, JobRunRecord? LastRun);
