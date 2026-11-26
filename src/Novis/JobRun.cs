namespace Novis;

/// <summary>
/// An active run: pending on a queue or running on a worker. Once it finishes it leaves the job
/// store, and each attempt is kept as a <see cref="JobRunRecord"/> in the history store.
/// </summary>
public sealed record JobRun
{
    /// <summary>Identifies the run; stays the same across retries.</summary>
    public required Guid Id { get; init; }

    /// <summary>The job's unique name.</summary>
    public required string JobName { get; init; }

    /// <summary>The queue the run is placed on.</summary>
    public required string Queue { get; init; }

    /// <summary>What caused the run.</summary>
    public JobRunTrigger Trigger { get; init; }

    /// <summary>The occurrence the run was created for (the trigger time for manual runs).</summary>
    public required DateTimeOffset ScheduledFor { get; init; }

    /// <summary>When the run was placed on its queue.</summary>
    public required DateTimeOffset EnqueuedAt { get; init; }

    /// <summary>The earliest time a worker may claim the run; later than <see cref="ScheduledFor"/> for retries.</summary>
    public required DateTimeOffset DueAt { get; init; }

    /// <summary>The current attempt number, starting at 1.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>Whether the run is waiting on its queue or held by a worker.</summary>
    public JobRunStatus Status { get; init; }

    /// <summary>The worker holding the run, while <see cref="JobRunStatus.Running"/>.</summary>
    public string? WorkerId { get; init; }

    /// <summary>
    /// Fencing token for the current claim, while <see cref="JobRunStatus.Running"/>. Every
    /// operation on a claimed run must present it; a new claim issues a new token.
    /// </summary>
    public Guid? LeaseId { get; init; }

    /// <summary>When the current lease expires unless renewed by a heartbeat.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; init; }

    /// <summary>When the current attempt started.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Whether cancellation has been requested through <see cref="IJobManager.CancelRunAsync"/>.</summary>
    public bool CancellationRequested { get; init; }
}

/// <summary>What caused a run.</summary>
public enum JobRunTrigger
{
    /// <summary>A scheduled occurrence.</summary>
    Schedule = 0,

    /// <summary>A manual trigger through <see cref="IJobManager.TriggerAsync"/>.</summary>
    Manual = 1,
}

/// <summary>Where an active run is.</summary>
public enum JobRunStatus
{
    /// <summary>On its queue, waiting to be claimed.</summary>
    Pending = 0,

    /// <summary>Claimed by a worker under a lease.</summary>
    Running = 1,
}

/// <summary>The result of placing a run on its queue.</summary>
public enum EnqueueResult
{
    /// <summary>The run was placed on its queue.</summary>
    Enqueued = 0,

    /// <summary>No job with that name exists.</summary>
    JobNotFound = 1,

    /// <summary>The job uses <see cref="OverlapPolicy.Skip"/> and already has an active run.</summary>
    AlreadyActive = 2,

    /// <summary>
    /// The job is orphaned: no live server can run it. Returned by
    /// <see cref="IJobManager.TriggerAsync"/>, which checks the live servers before enqueuing;
    /// stores never return it.
    /// </summary>
    NoWorker = 3,
}
