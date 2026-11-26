namespace Novis;

/// <summary>
/// Commands on jobs and runs. Each command is a write to the store, so it takes effect whichever
/// process runs the Scheduler and Worker roles.
/// </summary>
public interface IJobManager
{
    /// <summary>
    /// Enqueues a run of the job now, outside its schedule. Refused with
    /// <see cref="EnqueueResult.NoWorker"/> when the job is orphaned (no live server can run it).
    /// </summary>
    Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Stops the scheduler from creating runs for the job. Active runs continue.</summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>Resumes a paused job from its next future occurrence; missed occurrences are not caught up.</summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken);

    /// <summary>
    /// Requests cancellation of an active run. A pending run is recorded as cancelled without
    /// executing; a running run has its cancellation token signalled on the worker's next heartbeat.
    /// </summary>
    /// <returns><see langword="false"/> if no active run has that id.</returns>
    Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a job's definition, state, and pending runs; running runs finish. Meant for orphaned
    /// jobs: a job still in code reappears when a worker next publishes its definitions. History is kept.
    /// </summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken);
}

/// <summary>The result of <see cref="IJobManager.TriggerAsync"/>.</summary>
/// <param name="Result">Whether the run was enqueued.</param>
/// <param name="RunId">The new run's id when <paramref name="Result"/> is <see cref="EnqueueResult.Enqueued"/>.</param>
public sealed record TriggerResult(EnqueueResult Result, Guid? RunId);
