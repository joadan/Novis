namespace Novis.Storage;

/// <summary>
/// Stores job definitions, their scheduling state, and active runs, and is the only channel
/// between the Scheduler, Worker, and Dashboard roles. Every method must be safe to call from
/// many processes at once; the atomicity each one needs is stated on the method.
/// </summary>
/// <remarks>
/// <para>
/// Stores never read a clock for decisions: callers pass the current time, so all roles agree on
/// one <see cref="TimeProvider"/> and stores stay deterministic in tests. Only event timestamps come
/// from the store.
/// </para>
/// <para>
/// <b>Events.</b> Every state change appends a <see cref="JobEvent"/> to the log that the paired
/// <see cref="IJobEventStore"/> reads, in the same transaction (or lock) as the change itself:
/// <list type="bullet">
/// <item><see cref="UpsertDefinitionsAsync"/>: <see cref="JobEventKind.DefinitionsChanged"/>, if anything was added or changed.</item>
/// <item><see cref="DeleteDefinitionAsync"/>: <see cref="JobEventKind.JobRemoved"/>.</item>
/// <item><see cref="TryAdvanceAsync"/> and <see cref="TryEnqueueAsync"/>: <see cref="JobEventKind.RunEnqueued"/> when a run is enqueued.</item>
/// <item><see cref="SetPausedAsync"/>: <see cref="JobEventKind.JobPaused"/> or <see cref="JobEventKind.JobResumed"/>, if the flag changed.</item>
/// <item><see cref="SetScheduleOverrideAsync"/>: <see cref="JobEventKind.ScheduleChanged"/>, if the override changed.</item>
/// <item><see cref="ClaimAsync"/>: <see cref="JobEventKind.RunStarted"/> per claimed run.</item>
/// <item><see cref="CompleteAsync"/>: <see cref="JobEventKind.RunCompleted"/>; <see cref="RetryAsync"/>: <see cref="JobEventKind.RunRetrying"/>.</item>
/// <item><see cref="RequestCancellationAsync"/>: <see cref="JobEventKind.RunCancellationRequested"/>, the first time only.</item>
/// <item>Server registration, shutdown, and stale removal: <see cref="JobEventKind.ServersChanged"/> (heartbeats write none).</item>
/// </list>
/// Lease renewals and schedule advances without a run write no event.
/// </para>
/// </remarks>
public interface IJobStore
{
    // ---- Definitions ----------------------------------------------------------------------

    /// <summary>
    /// Inserts or replaces definitions by name. Creates a <see cref="JobState"/> for new jobs, and
    /// resets <see cref="JobState.NextRunAt"/> to <see langword="null"/> for jobs whose effective
    /// schedule changed (<see cref="JobDefinition.Cron"/> and <see cref="JobDefinition.TimeZoneId"/>
    /// under any <see cref="JobState.ScheduleOverride"/>). Never touches the override.
    /// Definitions not in <paramref name="definitions"/> are left alone.
    /// </summary>
    Task UpsertDefinitionsAsync(IReadOnlyCollection<JobDefinition> definitions, CancellationToken cancellationToken);

    /// <summary>Returns all definitions.</summary>
    Task<IReadOnlyList<JobDefinition>> GetDefinitionsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Removes a job's definition, state, and pending runs (typically an orphaned job removed from
    /// code). Running runs are left to finish.
    /// </summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> DeleteDefinitionAsync(string jobName, CancellationToken cancellationToken);

    // ---- Scheduling state -----------------------------------------------------------------

    /// <summary>Returns the state of all jobs.</summary>
    Task<IReadOnlyList<JobState>> GetStatesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Returns up to <paramref name="maxCount"/> unpaused jobs from <paramref name="jobNames"/> that
    /// have a <see cref="JobDefinition.Cron"/> and whose <see cref="JobState.NextRunAt"/> is
    /// <see langword="null"/> or at or before <paramref name="now"/>, earliest first.
    /// </summary>
    /// <param name="now">The current time.</param>
    /// <param name="jobNames">
    /// The jobs the scheduler can schedule: those some live worker can run and whose schedule is valid.
    /// Filtering here keeps orphaned or broken jobs, which stay due indefinitely, from filling every batch.
    /// </param>
    /// <param name="maxCount">The maximum number of jobs to return.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<IReadOnlyList<JobState>> GetDueAsync(
        DateTimeOffset now,
        IReadOnlyCollection<string> jobNames,
        int maxCount,
        CancellationToken cancellationToken);

    /// <summary>
    /// Atomically advances a job's <see cref="JobState.NextRunAt"/> and optionally enqueues a run.
    /// This is a compare-and-swap on <see cref="ScheduleAdvance.ExpectedNextRunAt"/>, so when
    /// several schedulers race for the same occurrence exactly one wins.
    /// </summary>
    /// <returns>
    /// <see cref="ScheduleAdvanceResult.Conflict"/> if the state no longer matches; otherwise the state
    /// was advanced and the result says what happened to <see cref="ScheduleAdvance.Run"/>.
    /// </returns>
    Task<ScheduleAdvanceResult> TryAdvanceAsync(ScheduleAdvance advance, CancellationToken cancellationToken);

    /// <summary>
    /// Sets (or, with <see langword="null"/>, clears) the dashboard's schedule override in the job's
    /// <see cref="JobState"/>. When it changes, resets <see cref="JobState.NextRunAt"/> to
    /// <see langword="null"/>, as a changed schedule in <see cref="UpsertDefinitionsAsync"/> does, so
    /// the new schedule applies from the next occurrence. Callers validate the schedule first.
    /// </summary>
    /// <returns><see langword="false"/> if no job has that name.</returns>
    Task<bool> SetScheduleOverrideAsync(string jobName, JobScheduleOverride? scheduleOverride, CancellationToken cancellationToken);

    /// <summary>
    /// Pauses or resumes a job. Resuming resets <see cref="JobState.NextRunAt"/> to
    /// <see langword="null"/> so the scheduler restarts from the current time instead of catching up.
    /// </summary>
    /// <returns><see langword="false"/> if no job with that name exists.</returns>
    Task<bool> SetPausedAsync(string jobName, bool paused, CancellationToken cancellationToken);

    // ---- Runs -----------------------------------------------------------------------------

    /// <summary>
    /// Places a run on its queue outside the schedule (a manual trigger). Enforces the job's
    /// <see cref="OverlapPolicy"/> atomically: a <see cref="OverlapPolicy.Skip"/> job gets at most
    /// one active run.
    /// </summary>
    Task<EnqueueResult> TryEnqueueAsync(JobRun run, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically claims up to <see cref="RunClaimRequest.MaxCount"/> pending runs from the requested
    /// queues whose job is in <see cref="RunClaimRequest.JobNames"/> and whose
    /// <see cref="JobRun.DueAt"/> has passed, oldest first. Each claimed run is moved to
    /// <see cref="JobRunStatus.Running"/> with a new <see cref="JobRun.LeaseId"/>; no run is ever
    /// returned to two callers. Runs with <see cref="JobRun.CancellationRequested"/> are claimed too,
    /// so the worker records their cancellation.
    /// </summary>
    Task<IReadOnlyList<JobRun>> ClaimAsync(RunClaimRequest request, CancellationToken cancellationToken);

    /// <summary>Extends the lease on a claimed run (the worker's heartbeat).</summary>
    /// <returns>Whether the lease is still held and whether cancellation was requested.</returns>
    Task<LeaseStatus> RenewLeaseAsync(Guid runId, Guid leaseId, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>Removes a claimed run after its final attempt has been recorded in the history store.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="leaseId">The lease the caller holds.</param>
    /// <param name="outcome">How the final attempt ended; carried by the <see cref="JobEventKind.RunCompleted"/> event.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="false"/> if <paramref name="leaseId"/> no longer holds the run.</returns>
    Task<bool> CompleteAsync(Guid runId, Guid leaseId, JobRunOutcome outcome, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a claimed run to its queue for another attempt: increments <see cref="JobRun.Attempt"/>,
    /// sets <see cref="JobRun.DueAt"/>, and clears the lease.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="leaseId">The lease the caller holds.</param>
    /// <param name="dueAt">When the next attempt may be claimed.</param>
    /// <param name="outcome">How the attempt that just ended went; carried by the <see cref="JobEventKind.RunRetrying"/> event.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="false"/> if <paramref name="leaseId"/> no longer holds the run.</returns>
    Task<bool> RetryAsync(Guid runId, Guid leaseId, DateTimeOffset dueAt, JobRunOutcome outcome, CancellationToken cancellationToken);

    /// <summary>
    /// Returns up to <paramref name="maxCount"/> running runs whose lease expired at or before
    /// <paramref name="now"/>. The caller records them as <see cref="JobRunOutcome.Abandoned"/> and
    /// then calls <see cref="RetryAsync"/> or <see cref="CompleteAsync"/> with the run's stale
    /// <see cref="JobRun.LeaseId"/>, which fences out the worker that lost it.
    /// </summary>
    Task<IReadOnlyList<JobRun>> GetExpiredLeasesAsync(DateTimeOffset now, int maxCount, CancellationToken cancellationToken);

    /// <summary>Flags an active run for cancellation; the worker holding it sees this on its next heartbeat.</summary>
    /// <returns><see langword="false"/> if no active run has that id.</returns>
    Task<bool> RequestCancellationAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Returns active runs, optionally for one job.</summary>
    Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken);

    // ---- Servers --------------------------------------------------------------------------

    /// <summary>Inserts or replaces a server by <see cref="JobServer.Id"/>; called at startup and on every heartbeat.</summary>
    Task UpsertServerAsync(JobServer server, CancellationToken cancellationToken);

    /// <summary>Removes a server; called on graceful shutdown.</summary>
    Task RemoveServerAsync(string serverId, CancellationToken cancellationToken);

    /// <summary>Returns all registered servers. Callers decide liveness from <see cref="JobServer.LastHeartbeatAt"/>.</summary>
    Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken);

    /// <summary>Removes servers whose last heartbeat is before <paramref name="heartbeatBefore"/> (crashed processes).</summary>
    /// <returns>The number of servers removed.</returns>
    Task<int> RemoveStaleServersAsync(DateTimeOffset heartbeatBefore, CancellationToken cancellationToken);
}
