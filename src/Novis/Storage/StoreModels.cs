namespace Novis.Storage;

/// <summary>A scheduler's request to move a job to its next occurrence.</summary>
/// <param name="JobName">The job's unique name.</param>
/// <param name="ExpectedNextRunAt">The <see cref="JobState.NextRunAt"/> the scheduler read; the swap fails if it changed.</param>
/// <param name="NextRunAt">The new <see cref="JobState.NextRunAt"/>.</param>
/// <param name="Run">
/// The run to enqueue for the due occurrence, or <see langword="null"/> when only the state moves
/// (first computation, or missed occurrences skipped by <see cref="MisfirePolicy.Skip"/>).
/// </param>
public sealed record ScheduleAdvance(
    string JobName,
    DateTimeOffset? ExpectedNextRunAt,
    DateTimeOffset? NextRunAt,
    JobRun? Run);

/// <summary>The result of <see cref="IJobStore.TryAdvanceAsync"/>.</summary>
public enum ScheduleAdvanceResult
{
    /// <summary>The state was advanced; no run was requested.</summary>
    Advanced = 0,

    /// <summary>The state was advanced and the run enqueued.</summary>
    Enqueued = 1,

    /// <summary>The state was advanced but the run was dropped: a <see cref="OverlapPolicy.Skip"/> job already has an active run.</summary>
    SkippedOverlap = 2,

    /// <summary>Nothing changed: the job's state no longer matched (another scheduler won, or the job was paused, changed, or removed).</summary>
    Conflict = 3,
}

/// <summary>A worker's request for runs.</summary>
/// <param name="WorkerId">Identifies the claiming worker; shown in the dashboard.</param>
/// <param name="Queues">The queues to claim from.</param>
/// <param name="JobNames">
/// The jobs the worker can run; runs of other jobs are never claimed, so during a rolling
/// deployment a run waits for a worker that has its job. Matches <see cref="JobServer.JobNames"/>.
/// </param>
/// <param name="MaxCount">The maximum number of runs to claim.</param>
/// <param name="Now">The current time; runs due at or before it are eligible.</param>
/// <param name="LeaseDuration">How long the claim holds without a heartbeat.</param>
public sealed record RunClaimRequest(
    string WorkerId,
    IReadOnlyList<string> Queues,
    IReadOnlyCollection<string> JobNames,
    int MaxCount,
    DateTimeOffset Now,
    TimeSpan LeaseDuration);

/// <summary>The result of a lease renewal.</summary>
public enum LeaseStatus
{
    /// <summary>The lease was extended.</summary>
    Renewed = 0,

    /// <summary>The lease was extended, and cancellation of the run has been requested.</summary>
    CancellationRequested = 1,

    /// <summary>The lease is no longer held; the worker must stop and must not record a result.</summary>
    Lost = 2,
}
