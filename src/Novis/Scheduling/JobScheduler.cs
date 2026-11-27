using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Storage;

namespace Novis.Scheduling;

/// <summary>
/// The Scheduler role's work, one poll at a time: creates runs for due occurrences, recovers runs
/// whose lease expired, and periodically removes stale servers and old history. Safe to run in
/// several processes at once; the store's compare-and-swap and lease fencing decide every race.
/// </summary>
internal sealed partial class JobScheduler
{
    private const string LeaseExpiredErrorType = "Novis.LeaseExpired";

    private readonly IJobStore _store;
    private readonly IJobHistoryStore _history;
    private readonly IJobEventStore _events;
    private readonly NovisSchedulerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly HashSet<(string Job, string? Cron, string? TimeZoneId)> _reportedBadSchedules = [];
    private DateTimeOffset? _lastHousekeepingAt;

    public JobScheduler(
        IJobStore store,
        IJobHistoryStore history,
        IJobEventStore events,
        IOptions<NovisSchedulerOptions> options,
        TimeProvider time,
        ILogger<JobScheduler> logger)
    {
        _store = store;
        _history = history;
        _events = events;
        _options = options.Value;
        _time = time;
        _logger = logger;
        Validate(_options);
    }

    /// <summary>Does one poll.</summary>
    /// <returns>
    /// <see langword="true"/> if a batch was full, so more work is probably waiting and the caller
    /// should poll again without delay.
    /// </returns>
    public async Task<bool> TickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        Dictionary<string, JobDefinition>? definitions = null;

        async ValueTask<Dictionary<string, JobDefinition>> GetDefinitionsAsync() =>
            definitions ??= (await _store.GetDefinitionsAsync(cancellationToken).ConfigureAwait(false))
                .ToDictionary(d => d.Name, StringComparer.Ordinal);

        int scheduled = await ScheduleDueJobsAsync(now, GetDefinitionsAsync, cancellationToken).ConfigureAwait(false);
        int recovered = await RecoverExpiredLeasesAsync(now, GetDefinitionsAsync, cancellationToken).ConfigureAwait(false);

        if (_lastHousekeepingAt is null || now - _lastHousekeepingAt >= _options.HousekeepingInterval)
        {
            await HousekeepAsync(now, cancellationToken).ConfigureAwait(false);
            _lastHousekeepingAt = now;
        }

        return scheduled >= _options.BatchSize || recovered >= _options.BatchSize;
    }

    // ---- Due occurrences ------------------------------------------------------------------

    private async Task<int> ScheduleDueJobsAsync(
        DateTimeOffset now,
        Func<ValueTask<Dictionary<string, JobDefinition>>> getDefinitions,
        CancellationToken cancellationToken)
    {
        Dictionary<string, JobDefinition> definitions = await getDefinitions().ConfigureAwait(false);
        Dictionary<string, JobState> states = (await _store.GetStatesAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.JobName, StringComparer.Ordinal);
        HashSet<string> runnable = await GetRunnableJobsAsync(now, cancellationToken).ConfigureAwait(false);

        // Orphaned jobs (no live worker) and jobs with a broken effective schedule are left out, so
        // they can't fill the batch. An orphaned job's NextRunAt stays put; its MisfirePolicy applies
        // once a worker comes back. A dashboard override can fix a broken schedule from code.
        List<string> candidates = [];
        foreach (JobDefinition definition in definitions.Values)
        {
            if (runnable.Contains(definition.Name)
                && JobSchedule.Effective(definition, states.GetValueOrDefault(definition.Name)) is { } schedule
                && TryGetNextOccurrence(definition.Name, schedule, now, out _))
            {
                candidates.Add(definition.Name);
            }
        }

        if (candidates.Count == 0)
        {
            return 0;
        }

        IReadOnlyList<JobState> due = await _store
            .GetDueAsync(now, candidates, _options.BatchSize, cancellationToken)
            .ConfigureAwait(false);

        foreach (JobState state in due)
        {
            // The due state is fresher than the states read above (the override may have just changed).
            if (definitions.TryGetValue(state.JobName, out JobDefinition? definition)
                && JobSchedule.Effective(definition, state) is { } schedule
                && TryGetNextOccurrence(definition.Name, schedule, now, out DateTimeOffset? next))
            {
                await ScheduleAsync(definition, schedule, state, next, now, cancellationToken).ConfigureAwait(false);
            }
        }

        return due.Count;
    }

    /// <summary>
    /// Computes the schedule's first occurrence after <paramref name="now"/>. Occurrences between the
    /// due one and now are coalesced: a job gets at most one run per poll.
    /// </summary>
    /// <returns><see langword="false"/> if the schedule is invalid (logged once per schedule).</returns>
    private bool TryGetNextOccurrence(string jobName, JobSchedule schedule, DateTimeOffset now, out DateTimeOffset? next)
    {
        try
        {
            next = CronSchedules.GetNextOccurrence(schedule, now);
            return true;
        }
        catch (FormatException ex)
        {
            if (_reportedBadSchedules.Add((jobName, schedule.Cron, schedule.TimeZoneId)))
            {
                LogInvalidSchedule(_logger, ex, jobName);
            }

            next = null;
            return false;
        }
    }

    private async Task ScheduleAsync(JobDefinition definition, JobSchedule schedule, JobState state, DateTimeOffset? next, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (next is null && state.NextRunAt is null)
        {
            if (_reportedBadSchedules.Add((definition.Name, schedule.Cron, schedule.TimeZoneId)))
            {
                LogNoFutureOccurrence(_logger, definition.Name, schedule.Cron);
            }

            return;
        }

        JobRun? run = null;
        if (state.NextRunAt is { } occurrence)
        {
            TimeSpan lateness = now - occurrence;
            if (lateness > _options.MisfireThreshold && definition.Misfire == MisfirePolicy.Skip)
            {
                LogMisfireSkipped(_logger, definition.Name, occurrence, lateness);
                NovisInstrumentation.OccurrencesSkipped.Add(1, Tag(NovisInstrumentation.JobNameTag, definition.Name), Tag(NovisInstrumentation.ReasonTag, "misfire"));
            }
            else
            {
                run = new JobRun
                {
                    Id = Guid.CreateVersion7(now),
                    JobName = definition.Name,
                    Queue = definition.Queue,
                    Trigger = JobRunTrigger.Schedule,
                    ScheduledFor = occurrence,
                    EnqueuedAt = now,
                    DueAt = occurrence,
                };
            }
        }

        ScheduleAdvanceResult result = await _store
            .TryAdvanceAsync(new ScheduleAdvance(definition.Name, state.NextRunAt, next, run), cancellationToken)
            .ConfigureAwait(false);

        switch (result)
        {
            case ScheduleAdvanceResult.Enqueued:
                LogEnqueued(_logger, definition.Name, run!.ScheduledFor, run.Id);
                NovisInstrumentation.RunsEnqueued.Add(1, Tag(NovisInstrumentation.JobNameTag, definition.Name));
                break;
            case ScheduleAdvanceResult.SkippedOverlap:
                LogOverlapSkipped(_logger, definition.Name, run!.ScheduledFor);
                NovisInstrumentation.OccurrencesSkipped.Add(1, Tag(NovisInstrumentation.JobNameTag, definition.Name), Tag(NovisInstrumentation.ReasonTag, "overlap"));
                break;
            case ScheduleAdvanceResult.Conflict:
                LogConflict(_logger, definition.Name);
                break;
        }
    }

    /// <summary>Names of jobs some live worker can run.</summary>
    private async Task<HashSet<string>> GetRunnableJobsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<JobServer> servers = await _store.GetServersAsync(cancellationToken).ConfigureAwait(false);
        DateTimeOffset liveSince = now - _options.ServerTimeout;
        return servers
            .Where(s => s.Roles.HasFlag(NovisRoles.Worker) && s.LastHeartbeatAt >= liveSince)
            .SelectMany(s => s.JobNames)
            .ToHashSet(StringComparer.Ordinal);
    }

    // ---- Expired leases -------------------------------------------------------------------

    private async Task<int> RecoverExpiredLeasesAsync(
        DateTimeOffset now,
        Func<ValueTask<Dictionary<string, JobDefinition>>> getDefinitions,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<JobRun> expired = await _store.GetExpiredLeasesAsync(now, _options.BatchSize, cancellationToken).ConfigureAwait(false);
        if (expired.Count == 0)
        {
            return 0;
        }

        Dictionary<string, JobDefinition> definitions = await getDefinitions().ConfigureAwait(false);

        foreach (JobRun run in expired)
        {
            definitions.TryGetValue(run.JobName, out JobDefinition? definition);
            bool retry = definition is not null
                && !run.CancellationRequested
                && RetryBackoff.CanRetry(definition.Retry, run.Attempt);

            // History first (idempotent), then the store; see docs/implementation-notes.md.
            await _history.RecordAsync(
                new JobRunRecord
                {
                    RunId = run.Id,
                    Attempt = run.Attempt,
                    JobName = run.JobName,
                    Queue = run.Queue,
                    Trigger = run.Trigger,
                    ScheduledFor = run.ScheduledFor,
                    StartedAt = run.StartedAt,
                    CompletedAt = now,
                    Outcome = JobRunOutcome.Abandoned,
                    WillRetry = retry,
                    WorkerId = run.WorkerId,
                    Error = new JobError(
                        LeaseExpiredErrorType,
                        $"The lease held by worker '{run.WorkerId}' expired at {run.LeaseExpiresAt:O} without a heartbeat.",
                        Details: null),
                },
                cancellationToken).ConfigureAwait(false);

            Guid leaseId = run.LeaseId!.Value;
            bool recovered = retry
                ? await _store.RetryAsync(run.Id, leaseId, now + RetryBackoff.GetDelay(definition!.Retry, run.Attempt), JobRunOutcome.Abandoned, cancellationToken).ConfigureAwait(false)
                : await _store.CompleteAsync(run.Id, leaseId, JobRunOutcome.Abandoned, cancellationToken).ConfigureAwait(false);

            if (recovered)
            {
                LogLeaseRecovered(_logger, run.JobName, run.Id, run.Attempt, run.WorkerId, retry);
                NovisInstrumentation.LeasesRecovered.Add(1, Tag(NovisInstrumentation.JobNameTag, run.JobName), Tag(NovisInstrumentation.RetriedTag, retry));
            }
            else
            {
                // The worker renewed in time (its own result will overwrite the Abandoned record),
                // or another scheduler recovered the run first.
                LogLeaseRecoveryLost(_logger, run.JobName, run.Id);
            }
        }

        return expired.Count;
    }

    // ---- Housekeeping ---------------------------------------------------------------------

    private async Task HousekeepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        int servers = await _store.RemoveStaleServersAsync(now - _options.ServerTimeout, cancellationToken).ConfigureAwait(false);
        if (servers > 0)
        {
            LogStaleServersRemoved(_logger, servers);
        }

        if (_options.HistoryRetention is { } retention)
        {
            int records = await _history.PurgeAsync(now - retention, cancellationToken).ConfigureAwait(false);
            if (records > 0)
            {
                LogHistoryPurged(_logger, records, retention);
            }
        }

        (int events, int output) = await _events
            .PurgeAsync(now - _options.EventRetention, now - _options.OutputRetention, cancellationToken)
            .ConfigureAwait(false);
        if (events + output > 0)
        {
            LogEventsPurged(_logger, events, output);
        }
    }

    // ---- Helpers --------------------------------------------------------------------------

    private static KeyValuePair<string, object?> Tag(string key, object? value) => new(key, value);

    private static void Validate(NovisSchedulerOptions options)
    {
        static void Positive(TimeSpan value, string name)
        {
            if (value <= TimeSpan.Zero)
            {
                throw new OptionsValidationException(name, typeof(NovisSchedulerOptions), [$"{nameof(NovisSchedulerOptions)}.{name} must be positive."]);
            }
        }

        Positive(options.PollInterval, nameof(options.PollInterval));
        Positive(options.ServerTimeout, nameof(options.ServerTimeout));
        Positive(options.HousekeepingInterval, nameof(options.HousekeepingInterval));
        Positive(options.EventRetention, nameof(options.EventRetention));
        Positive(options.OutputRetention, nameof(options.OutputRetention));
        if (options.HistoryRetention is { } retention)
        {
            Positive(retention, nameof(options.HistoryRetention));
        }

        if (options.MisfireThreshold < TimeSpan.Zero)
        {
            throw new OptionsValidationException(nameof(options.MisfireThreshold), typeof(NovisSchedulerOptions), [$"{nameof(NovisSchedulerOptions)}.{nameof(options.MisfireThreshold)} must not be negative."]);
        }

        if (options.BatchSize <= 0)
        {
            throw new OptionsValidationException(nameof(options.BatchSize), typeof(NovisSchedulerOptions), [$"{nameof(NovisSchedulerOptions)}.{nameof(options.BatchSize)} must be positive."]);
        }
    }

    // ---- Logging --------------------------------------------------------------------------

    [LoggerMessage(1001, LogLevel.Debug, "Enqueued run {RunId} of job {JobName} for {ScheduledFor:O}.")]
    private static partial void LogEnqueued(ILogger logger, string jobName, DateTimeOffset scheduledFor, Guid runId);

    [LoggerMessage(1002, LogLevel.Information, "Skipped occurrence {ScheduledFor:O} of job {JobName}: a run is still active.")]
    private static partial void LogOverlapSkipped(ILogger logger, string jobName, DateTimeOffset scheduledFor);

    [LoggerMessage(1003, LogLevel.Warning, "Skipped occurrence {ScheduledFor:O} of job {JobName}: {Lateness} late, past the misfire threshold.")]
    private static partial void LogMisfireSkipped(ILogger logger, string jobName, DateTimeOffset scheduledFor, TimeSpan lateness);

    [LoggerMessage(1004, LogLevel.Debug, "Job {JobName} was scheduled by another scheduler or changed meanwhile.")]
    private static partial void LogConflict(ILogger logger, string jobName);

    [LoggerMessage(1006, LogLevel.Error, "Job {JobName} has an invalid schedule and will not be scheduled.")]
    private static partial void LogInvalidSchedule(ILogger logger, Exception exception, string jobName);

    [LoggerMessage(1007, LogLevel.Warning, "Job {JobName}'s cron expression '{Cron}' has no future occurrence.")]
    private static partial void LogNoFutureOccurrence(ILogger logger, string jobName, string cron);

    [LoggerMessage(1010, LogLevel.Warning, "Lease of run {RunId} (job {JobName}, attempt {Attempt}) held by worker {WorkerId} expired; retrying: {Retry}.")]
    private static partial void LogLeaseRecovered(ILogger logger, string jobName, Guid runId, int attempt, string? workerId, bool retry);

    [LoggerMessage(1011, LogLevel.Debug, "Lease of run {RunId} (job {JobName}) was renewed or recovered elsewhere before recovery.")]
    private static partial void LogLeaseRecoveryLost(ILogger logger, string jobName, Guid runId);

    [LoggerMessage(1020, LogLevel.Information, "Removed {Count} stale servers.")]
    private static partial void LogStaleServersRemoved(ILogger logger, int count);

    [LoggerMessage(1021, LogLevel.Information, "Purged {Count} history records older than {Retention}.")]
    private static partial void LogHistoryPurged(ILogger logger, int count, TimeSpan retention);

    [LoggerMessage(1022, LogLevel.Information, "Purged {Events} events and {Output} output entries past their retention.")]
    private static partial void LogEventsPurged(ILogger logger, int events, int output);
}
