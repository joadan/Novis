namespace Novis.Storage.InMemory;

/// <summary>
/// An <see cref="IJobStore"/> that keeps everything in process memory. Suitable for development,
/// tests, and single-process hosts where losing state on restart is acceptable. All operations take
/// one lock, which makes every method atomic, including the event it appends to <see cref="Events"/>.
/// </summary>
public sealed class InMemoryJobStore : IJobStore
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _time;
    private readonly Dictionary<string, JobDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JobState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, JobRun> _runs = [];
    private readonly Dictionary<string, JobServer> _servers = new(StringComparer.Ordinal);

    /// <summary>Creates a store that timestamps events with the system clock.</summary>
    public InMemoryJobStore()
        : this(TimeProvider.System)
    {
    }

    /// <summary>Creates a store that timestamps events with <paramref name="timeProvider"/>.</summary>
    public InMemoryJobStore(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
    }

    /// <summary>The event log and run output belonging to this store.</summary>
    public InMemoryJobEventStore Events { get; } = new();

    // ---- Definitions ----------------------------------------------------------------------

    /// <inheritdoc />
    public Task UpsertDefinitionsAsync(IReadOnlyCollection<JobDefinition> definitions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            bool changed = false;
            foreach (JobDefinition definition in definitions)
            {
                ArgumentNullException.ThrowIfNull(definition, nameof(definitions));

                if (_definitions.TryGetValue(definition.Name, out JobDefinition? existing))
                {
                    // Compare effective schedules: the dashboard's override (kept in the state, never
                    // touched here) may hide a change from code or configuration.
                    JobState state = _states[definition.Name];
                    if (JobSchedule.Effective(existing, state) != JobSchedule.Effective(definition, state))
                    {
                        _states[definition.Name] = state with { NextRunAt = null };
                    }

                    changed |= existing != definition;
                }
                else
                {
                    _states[definition.Name] = new JobState { JobName = definition.Name };
                    changed = true;
                }

                _definitions[definition.Name] = definition;
            }

            if (changed)
            {
                Emit(JobEventKind.DefinitionsChanged);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobDefinition>> GetDefinitionsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<JobDefinition>>(
                [.. _definitions.Values.OrderBy(d => d.Name, StringComparer.Ordinal)]);
        }
    }

    /// <inheritdoc />
    public Task<bool> DeleteDefinitionAsync(string jobName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_definitions.Remove(jobName))
            {
                return Task.FromResult(false);
            }

            _states.Remove(jobName);
            foreach (JobRun run in _runs.Values.Where(r => r.JobName == jobName && r.Status == JobRunStatus.Pending).ToList())
            {
                _runs.Remove(run.Id);
            }

            Emit(JobEventKind.JobRemoved, jobName);
            return Task.FromResult(true);
        }
    }

    // ---- Scheduling state -----------------------------------------------------------------

    /// <inheritdoc />
    public Task<IReadOnlyList<JobState>> GetStatesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<JobState>>(
                [.. _states.Values.OrderBy(s => s.JobName, StringComparer.Ordinal)]);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobState>> GetDueAsync(
        DateTimeOffset now,
        IReadOnlyCollection<string> jobNames,
        int maxCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        cancellationToken.ThrowIfCancellationRequested();

        HashSet<string> names = new(jobNames, StringComparer.Ordinal);

        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<JobState>>(
                [.. _states.Values
                    .Where(s => names.Contains(s.JobName)
                        && !s.IsPaused
                        && _definitions[s.JobName].Cron is not null
                        && (s.NextRunAt is null || s.NextRunAt <= now))
                    .OrderBy(s => s.NextRunAt ?? DateTimeOffset.MinValue)
                    .ThenBy(s => s.JobName, StringComparer.Ordinal)
                    .Take(maxCount)]);
        }
    }

    /// <inheritdoc />
    public Task<ScheduleAdvanceResult> TryAdvanceAsync(ScheduleAdvance advance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(advance);
        if (advance.Run is not null && advance.Run.JobName != advance.JobName)
        {
            throw new ArgumentException("The run must belong to the job being advanced.", nameof(advance));
        }

        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_states.TryGetValue(advance.JobName, out JobState? state)
                || state.IsPaused
                || state.NextRunAt != advance.ExpectedNextRunAt)
            {
                return Task.FromResult(ScheduleAdvanceResult.Conflict);
            }

            ScheduleAdvanceResult result = ScheduleAdvanceResult.Advanced;
            DateTimeOffset? lastScheduledAt = state.LastScheduledAt;

            if (advance.Run is not null)
            {
                if (IsBlockedByOverlap(advance.JobName))
                {
                    result = ScheduleAdvanceResult.SkippedOverlap;
                }
                else
                {
                    AddRun(advance.Run);
                    result = ScheduleAdvanceResult.Enqueued;
                }

                lastScheduledAt = advance.Run.ScheduledFor;
            }

            _states[advance.JobName] = state with { NextRunAt = advance.NextRunAt, LastScheduledAt = lastScheduledAt };
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<bool> SetScheduleOverrideAsync(string jobName, JobScheduleOverride? scheduleOverride, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_states.TryGetValue(jobName, out JobState? state))
            {
                return Task.FromResult(false);
            }

            if (state.ScheduleOverride is null && scheduleOverride is null)
            {
                return Task.FromResult(true); // nothing to reset
            }

            _states[jobName] = state with { ScheduleOverride = scheduleOverride, NextRunAt = null };
            Emit(JobEventKind.ScheduleChanged, jobName);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> SetPausedAsync(string jobName, bool paused, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_states.TryGetValue(jobName, out JobState? state))
            {
                return Task.FromResult(false);
            }

            if (state.IsPaused == paused)
            {
                return Task.FromResult(true);
            }

            _states[jobName] = state with
            {
                IsPaused = paused,
                NextRunAt = paused ? state.NextRunAt : null,
            };

            Emit(paused ? JobEventKind.JobPaused : JobEventKind.JobResumed, jobName);
            return Task.FromResult(true);
        }
    }

    // ---- Runs -----------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<EnqueueResult> TryEnqueueAsync(JobRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_definitions.ContainsKey(run.JobName))
            {
                return Task.FromResult(EnqueueResult.JobNotFound);
            }

            if (IsBlockedByOverlap(run.JobName))
            {
                return Task.FromResult(EnqueueResult.AlreadyActive);
            }

            AddRun(run);
            return Task.FromResult(EnqueueResult.Enqueued);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobRun>> ClaimAsync(RunClaimRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaxCount, nameof(request));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.LeaseDuration, TimeSpan.Zero, nameof(request));
        cancellationToken.ThrowIfCancellationRequested();

        HashSet<string> queues = new(request.Queues, StringComparer.Ordinal);
        HashSet<string> jobNames = new(request.JobNames, StringComparer.Ordinal);

        lock (_lock)
        {
            List<JobRun> candidates = [.. _runs.Values
                .Where(r => r.Status == JobRunStatus.Pending
                    && r.DueAt <= request.Now
                    && queues.Contains(r.Queue)
                    && jobNames.Contains(r.JobName))
                .OrderBy(r => r.DueAt)
                .ThenBy(r => r.EnqueuedAt)
                .Take(request.MaxCount)];

            List<JobRun> claimed = new(candidates.Count);
            foreach (JobRun run in candidates)
            {
                JobRun running = run with
                {
                    Status = JobRunStatus.Running,
                    WorkerId = request.WorkerId,
                    LeaseId = Guid.NewGuid(),
                    LeaseExpiresAt = request.Now + request.LeaseDuration,
                    StartedAt = request.Now,
                };
                _runs[run.Id] = running;
                claimed.Add(running);
                Emit(JobEventKind.RunStarted, run: running, workerId: request.WorkerId);
            }

            return Task.FromResult<IReadOnlyList<JobRun>>(claimed);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A lease that has expired but has not yet been recovered through <see cref="RetryAsync"/> or
    /// <see cref="CompleteAsync"/> can still be renewed: no one else holds the run.
    /// </remarks>
    public Task<LeaseStatus> RenewLeaseAsync(Guid runId, Guid leaseId, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!TryGetLeased(runId, leaseId, out JobRun? run))
            {
                return Task.FromResult(LeaseStatus.Lost);
            }

            _runs[runId] = run with { LeaseExpiresAt = expiresAt };
            return Task.FromResult(run.CancellationRequested ? LeaseStatus.CancellationRequested : LeaseStatus.Renewed);
        }
    }

    /// <inheritdoc />
    public Task<bool> CompleteAsync(Guid runId, Guid leaseId, JobRunOutcome outcome, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!TryGetLeased(runId, leaseId, out JobRun? run))
            {
                return Task.FromResult(false);
            }

            _runs.Remove(runId);
            Emit(JobEventKind.RunCompleted, run: run, outcome: outcome);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> RetryAsync(Guid runId, Guid leaseId, DateTimeOffset dueAt, JobRunOutcome outcome, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!TryGetLeased(runId, leaseId, out JobRun? run))
            {
                return Task.FromResult(false);
            }

            _runs[runId] = AsPending(run) with { Attempt = run.Attempt + 1, DueAt = dueAt };
            Emit(JobEventKind.RunRetrying, run: run, outcome: outcome); // Attempt: the one that ended
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobRun>> GetExpiredLeasesAsync(DateTimeOffset now, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<JobRun>>(
                [.. _runs.Values
                    .Where(r => r.Status == JobRunStatus.Running && r.LeaseExpiresAt <= now)
                    .OrderBy(r => r.LeaseExpiresAt)
                    .Take(maxCount)]);
        }
    }

    /// <inheritdoc />
    public Task<bool> RequestCancellationAsync(Guid runId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_runs.TryGetValue(runId, out JobRun? run))
            {
                return Task.FromResult(false);
            }

            if (!run.CancellationRequested)
            {
                _runs[runId] = run with { CancellationRequested = true };
                Emit(JobEventKind.RunCancellationRequested, run: run);
            }

            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<JobRun>>(
                [.. _runs.Values
                    .Where(r => jobName is null || r.JobName == jobName)
                    .OrderBy(r => r.EnqueuedAt)
                    .ThenBy(r => r.Id)]);
        }
    }

    // ---- Servers --------------------------------------------------------------------------

    /// <inheritdoc />
    public Task UpsertServerAsync(JobServer server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        cancellationToken.ThrowIfCancellationRequested();

        // Copy the lists so later changes by the caller don't leak into the store.
        JobServer copy = server with { Queues = [.. server.Queues], JobNames = [.. server.JobNames] };

        lock (_lock)
        {
            bool isNew = !_servers.ContainsKey(server.Id);
            _servers[server.Id] = copy;
            if (isNew)
            {
                Emit(JobEventKind.ServersChanged);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveServerAsync(string serverId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serverId);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (_servers.Remove(serverId))
            {
                Emit(JobEventKind.ServersChanged);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<JobServer>>(
                [.. _servers.Values.OrderBy(s => s.Id, StringComparer.Ordinal)]);
        }
    }

    /// <inheritdoc />
    public Task<int> RemoveStaleServersAsync(DateTimeOffset heartbeatBefore, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            List<string> stale = [.. _servers.Values.Where(s => s.LastHeartbeatAt < heartbeatBefore).Select(s => s.Id)];
            foreach (string id in stale)
            {
                _servers.Remove(id);
            }

            if (stale.Count > 0)
            {
                Emit(JobEventKind.ServersChanged);
            }

            return Task.FromResult(stale.Count);
        }
    }

    // ---- Helpers (call under _lock) -------------------------------------------------------

    private void Emit(
        JobEventKind kind,
        string? jobName = null,
        JobRun? run = null,
        string? workerId = null,
        JobRunOutcome? outcome = null) =>
        Events.Append(new JobEvent
        {
            Position = 0, // assigned by the log
            Kind = kind,
            Timestamp = _time.GetUtcNow(),
            JobName = jobName ?? run?.JobName,
            RunId = run?.Id,
            Attempt = run?.Attempt,
            WorkerId = workerId,
            Outcome = outcome,
        });

    private bool IsBlockedByOverlap(string jobName) =>
        _definitions.TryGetValue(jobName, out JobDefinition? definition)
        && definition.Overlap == OverlapPolicy.Skip
        && _runs.Values.Any(r => r.JobName == jobName);

    private void AddRun(JobRun run)
    {
        JobRun pending = AsPending(run);
        if (!_runs.TryAdd(run.Id, pending))
        {
            throw new InvalidOperationException($"A run with id {run.Id} already exists.");
        }

        Emit(JobEventKind.RunEnqueued, run: pending);
    }

    private bool TryGetLeased(Guid runId, Guid leaseId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JobRun? run) =>
        _runs.TryGetValue(runId, out run)
        && run.Status == JobRunStatus.Running
        && run.LeaseId == leaseId;

    private static JobRun AsPending(JobRun run) => run with
    {
        Status = JobRunStatus.Pending,
        WorkerId = null,
        LeaseId = null,
        LeaseExpiresAt = null,
        StartedAt = null,
    };
}
