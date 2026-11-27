using Microsoft.EntityFrameworkCore;

using Novis.Storage;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>
/// <see cref="IJobStore"/> on EF Core. Each method is one transaction; conditions that the
/// in-memory store checks under its lock are conditions of set-based <c>UPDATE</c>s here, or are
/// checked while holding the job's row lock.
/// </summary>
internal sealed class EfJobStore(StoreDatabase database) : IJobStore
{
    // ---- Definitions ----------------------------------------------------------------------

    public Task UpsertDefinitionsAsync(IReadOnlyCollection<JobDefinition> definitions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        foreach (JobDefinition definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition, nameof(definitions));
        }

        // The last definition of a name wins, as in the in-memory store. Rows are written in name
        // order, so concurrent upserts lock them in the same order.
        List<JobDefinition> ordered = [.. definitions
            .GroupBy(d => d.Name, StringComparer.Ordinal)
            .Select(g => g.Last())
            .OrderBy(d => d.Name, StringComparer.Ordinal)];
        if (ordered.Count == 0)
        {
            return Task.CompletedTask;
        }

        string[] names = [.. ordered.Select(d => d.Name)];
        return database.WriteAsync(
            async (db, events, ct) =>
            {
                Dictionary<string, JobRow> existing = await db.Jobs.AsTracking()
                    .Where(j => names.Contains(j.Name))
                    .ToDictionaryAsync(j => j.Name, StringComparer.Ordinal, ct).ConfigureAwait(false);

                bool changed = false;
                foreach (JobDefinition definition in ordered)
                {
                    if (existing.TryGetValue(definition.Name, out JobRow? row))
                    {
                        // Compare effective schedules: the dashboard's override (kept in the
                        // state, never touched here) may hide a change from code or configuration.
                        JobDefinition stored = row.ToDefinition();
                        if (Mapping.EffectiveSchedule(stored, row) != Mapping.EffectiveSchedule(definition, row))
                        {
                            row.NextRunAt = null;
                        }

                        if (stored != definition)
                        {
                            row.SetDefinition(definition);
                            changed = true;
                        }
                    }
                    else
                    {
                        JobRow added = new();
                        added.SetDefinition(definition);
                        db.Jobs.Add(added);
                        changed = true;
                    }
                }

                if (changed)
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    events.Add(JobEventKind.DefinitionsChanged);
                }

                return true;
            },
            cancellationToken,
            retryOnConflict: true);
    }

    public Task<IReadOnlyList<JobDefinition>> GetDefinitionsAsync(CancellationToken cancellationToken) =>
        database.ReadAsync<IReadOnlyList<JobDefinition>>(async db =>
            [.. (await db.Jobs.ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToDefinition)
                .OrderBy(d => d.Name, StringComparer.Ordinal)]);

    public Task<bool> DeleteDefinitionAsync(string jobName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);

        return database.WriteAsync(
            async (db, events, ct) =>
            {
                if (await db.Jobs.Where(j => j.Name == jobName).ExecuteDeleteAsync(ct).ConfigureAwait(false) == 0)
                {
                    return false;
                }

                await db.Runs.Where(r => r.JobName == jobName && r.Status == JobRunStatus.Pending)
                    .ExecuteDeleteAsync(ct).ConfigureAwait(false);
                events.Add(JobEventKind.JobRemoved, jobName);
                return true;
            },
            cancellationToken);
    }

    // ---- Scheduling state -----------------------------------------------------------------

    public Task<IReadOnlyList<JobState>> GetStatesAsync(CancellationToken cancellationToken) =>
        database.ReadAsync<IReadOnlyList<JobState>>(async db =>
            [.. (await db.Jobs.ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToState)
                .OrderBy(s => s.JobName, StringComparer.Ordinal)]);

    public Task<IReadOnlyList<JobState>> GetDueAsync(
        DateTimeOffset now,
        IReadOnlyCollection<string> jobNames,
        int maxCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        string[] names = [.. jobNames];
        if (names.Length == 0)
        {
            return Task.FromResult<IReadOnlyList<JobState>>([]);
        }

        return database.ReadAsync<IReadOnlyList<JobState>>(async db =>
            [.. (await db.Jobs
                .Where(j => names.Contains(j.Name)
                    && !j.IsPaused
                    && j.Cron != null
                    && (j.NextRunAt == null || j.NextRunAt <= now))
                .OrderBy(j => j.NextRunAt != null)
                .ThenBy(j => j.NextRunAt)
                .ThenBy(j => j.Name)
                .Take(maxCount)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToState)]);
    }

    public Task<ScheduleAdvanceResult> TryAdvanceAsync(ScheduleAdvance advance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(advance);
        if (advance.Run is not null && advance.Run.JobName != advance.JobName)
        {
            throw new ArgumentException("The run must belong to the job being advanced.", nameof(advance));
        }

        string jobName = advance.JobName;
        DateTimeOffset? expected = advance.ExpectedNextRunAt;
        DateTimeOffset? next = advance.NextRunAt;
        JobRun? run = advance.Run;
        DateTimeOffset? scheduledFor = run?.ScheduledFor;

        return database.WriteAsync(
            async (db, events, ct) =>
            {
                // The compare-and-swap: one UPDATE whose condition is the state the scheduler read.
                // It also locks the job's row for the overlap check below.
                IQueryable<JobRow> matching = db.Jobs.Where(j => j.Name == jobName && !j.IsPaused && j.NextRunAt == expected);
                int updated = run is null
                    ? await matching.ExecuteUpdateAsync(s => s.SetProperty(j => j.NextRunAt, next), ct).ConfigureAwait(false)
                    : await matching.ExecuteUpdateAsync(
                        s => s.SetProperty(j => j.NextRunAt, next).SetProperty(j => j.LastScheduledAt, scheduledFor),
                        ct).ConfigureAwait(false);

                if (updated == 0)
                {
                    return ScheduleAdvanceResult.Conflict;
                }

                if (run is null)
                {
                    return ScheduleAdvanceResult.Advanced;
                }

                return await EnqueueLockedAsync(db, events, run, ct).ConfigureAwait(false)
                    ? ScheduleAdvanceResult.Enqueued
                    : ScheduleAdvanceResult.SkippedOverlap;
            },
            cancellationToken);
    }

    public Task<bool> SetScheduleOverrideAsync(string jobName, JobScheduleOverride? scheduleOverride, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);

        string? cron = scheduleOverride?.Cron;
        string? timeZoneId = scheduleOverride?.TimeZoneId;
        DateTimeOffset? setAt = scheduleOverride?.SetAt;

        return database.WriteAsync(
            async (db, events, ct) =>
            {
                // Lock the row, then decide.
                IQueryable<JobRow> job = db.Jobs.Where(j => j.Name == jobName);
                if (await job.ExecuteUpdateAsync(s => s.SetProperty(j => j.IsPaused, j => j.IsPaused), ct).ConfigureAwait(false) == 0)
                {
                    return false;
                }

                if (scheduleOverride is null && !await job.AnyAsync(j => j.OverrideSetAt != null, ct).ConfigureAwait(false))
                {
                    return true; // nothing to reset
                }

                await job.ExecuteUpdateAsync(
                    s => s.SetProperty(j => j.OverrideCron, cron)
                        .SetProperty(j => j.OverrideTimeZoneId, timeZoneId)
                        .SetProperty(j => j.OverrideSetAt, setAt)
                        .SetProperty(j => j.NextRunAt, (DateTimeOffset?)null),
                    ct).ConfigureAwait(false);
                events.Add(JobEventKind.ScheduleChanged, jobName);
                return true;
            },
            cancellationToken);
    }

    public Task<bool> SetPausedAsync(string jobName, bool paused, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);

        return database.WriteAsync(
            async (db, events, ct) =>
            {
                IQueryable<JobRow> changing = db.Jobs.Where(j => j.Name == jobName && j.IsPaused != paused);

                // Resuming restarts from the current time instead of catching up.
                int updated = paused
                    ? await changing.ExecuteUpdateAsync(s => s.SetProperty(j => j.IsPaused, true), ct).ConfigureAwait(false)
                    : await changing.ExecuteUpdateAsync(
                        s => s.SetProperty(j => j.IsPaused, false).SetProperty(j => j.NextRunAt, (DateTimeOffset?)null),
                        ct).ConfigureAwait(false);

                if (updated == 0)
                {
                    return await db.Jobs.AnyAsync(j => j.Name == jobName, ct).ConfigureAwait(false);
                }

                events.Add(paused ? JobEventKind.JobPaused : JobEventKind.JobResumed, jobName);
                return true;
            },
            cancellationToken);
    }

    // ---- Runs -----------------------------------------------------------------------------

    public Task<EnqueueResult> TryEnqueueAsync(JobRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        string jobName = run.JobName;
        return database.WriteAsync(
            async (db, events, ct) =>
            {
                // Lock the job's row, so concurrent enqueues of the job take turns at the overlap check.
                int locked = await db.Jobs.Where(j => j.Name == jobName)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.IsPaused, j => j.IsPaused), ct).ConfigureAwait(false);
                if (locked == 0)
                {
                    return EnqueueResult.JobNotFound;
                }

                return await EnqueueLockedAsync(db, events, run, ct).ConfigureAwait(false)
                    ? EnqueueResult.Enqueued
                    : EnqueueResult.AlreadyActive;
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<JobRun>> ClaimAsync(RunClaimRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaxCount, nameof(request));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.LeaseDuration, TimeSpan.Zero, nameof(request));

        if (request.Queues.Count == 0 || request.JobNames.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<JobRun>>([]);
        }

        return database.WriteAsync<IReadOnlyList<JobRun>>(
            async (db, events, ct) =>
            {
                List<RunRow> rows = await db.LockClaimableRunsAsync(request, ct).ConfigureAwait(false);
                if (rows.Count == 0)
                {
                    return [];
                }

                DateTimeOffset expiresAt = request.Now + request.LeaseDuration;
                foreach (RunRow row in rows)
                {
                    row.Status = JobRunStatus.Running;
                    row.WorkerId = request.WorkerId;
                    row.LeaseId = Guid.NewGuid();
                    row.LeaseExpiresAt = expiresAt;
                    row.StartedAt = request.Now;
                    events.Add(JobEventKind.RunStarted, run: row, workerId: request.WorkerId);
                }

                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return [.. rows.Select(Mapping.ToRun)];
            },
            cancellationToken);
    }

    /// <remarks>
    /// A lease that has expired but has not yet been recovered can still be renewed: no one else
    /// holds the run. No transaction and no event: a heartbeat is one conditional UPDATE.
    /// </remarks>
    public Task<LeaseStatus> RenewLeaseAsync(Guid runId, Guid leaseId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        database.ReadAsync(async db =>
        {
            int renewed = await Leased(db, runId, leaseId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseExpiresAt, (DateTimeOffset?)expiresAt), cancellationToken)
                .ConfigureAwait(false);
            if (renewed == 0)
            {
                return LeaseStatus.Lost;
            }

            bool cancel = await db.Runs.Where(r => r.Id == runId).Select(r => r.CancellationRequested)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return cancel ? LeaseStatus.CancellationRequested : LeaseStatus.Renewed;
        });

    public Task<bool> CompleteAsync(Guid runId, Guid leaseId, JobRunOutcome outcome, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async (db, events, ct) =>
            {
                RunRow? run = await Leased(db, runId, leaseId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (run is null || await Leased(db, runId, leaseId).ExecuteDeleteAsync(ct).ConfigureAwait(false) == 0)
                {
                    return false;
                }

                events.Add(JobEventKind.RunCompleted, run: run, outcome: outcome);
                return true;
            },
            cancellationToken);

    public Task<bool> RetryAsync(Guid runId, Guid leaseId, DateTimeOffset dueAt, JobRunOutcome outcome, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async (db, events, ct) =>
            {
                RunRow? run = await Leased(db, runId, leaseId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (run is null)
                {
                    return false;
                }

                int updated = await Leased(db, runId, leaseId).ExecuteUpdateAsync(
                    s => s.SetProperty(r => r.Status, JobRunStatus.Pending)
                        .SetProperty(r => r.Attempt, r => r.Attempt + 1)
                        .SetProperty(r => r.DueAt, dueAt)
                        .SetProperty(r => r.WorkerId, (string?)null)
                        .SetProperty(r => r.LeaseId, (Guid?)null)
                        .SetProperty(r => r.LeaseExpiresAt, (DateTimeOffset?)null)
                        .SetProperty(r => r.StartedAt, (DateTimeOffset?)null),
                    ct).ConfigureAwait(false);
                if (updated == 0)
                {
                    return false;
                }

                events.Add(JobEventKind.RunRetrying, run: run, outcome: outcome); // Attempt: the one that ended
                return true;
            },
            cancellationToken);

    public Task<IReadOnlyList<JobRun>> GetExpiredLeasesAsync(DateTimeOffset now, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        return database.ReadAsync<IReadOnlyList<JobRun>>(async db =>
            [.. (await db.Runs
                .Where(r => r.Status == JobRunStatus.Running && r.LeaseExpiresAt <= now)
                .OrderBy(r => r.LeaseExpiresAt)
                .Take(maxCount)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToRun)]);
    }

    public Task<bool> RequestCancellationAsync(Guid runId, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async (db, events, ct) =>
            {
                int flagged = await db.Runs.Where(r => r.Id == runId && !r.CancellationRequested)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.CancellationRequested, true), ct).ConfigureAwait(false);
                if (flagged == 0)
                {
                    return await db.Runs.AnyAsync(r => r.Id == runId, ct).ConfigureAwait(false);
                }

                RunRow run = await db.Runs.SingleAsync(r => r.Id == runId, ct).ConfigureAwait(false);
                events.Add(JobEventKind.RunCancellationRequested, run: run);
                return true;
            },
            cancellationToken);

    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken) =>
        database.ReadAsync<IReadOnlyList<JobRun>>(async db =>
            [.. (await db.Runs
                .Where(r => jobName == null || r.JobName == jobName)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToRun)
                .OrderBy(r => r.EnqueuedAt)
                .ThenBy(r => r.Id)]);

    // ---- Servers --------------------------------------------------------------------------

    public Task UpsertServerAsync(JobServer server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);

        return database.WriteAsync(
            async (db, events, ct) =>
            {
                ServerRow? row = await db.Servers.AsTracking().FirstOrDefaultAsync(s => s.Id == server.Id, ct).ConfigureAwait(false);
                if (row is null)
                {
                    row = new ServerRow();
                    db.Servers.Add(row);
                    events.Add(JobEventKind.ServersChanged);
                }

                row.SetServer(server);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken,
            retryOnConflict: true);
    }

    public Task RemoveServerAsync(string serverId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serverId);

        return database.WriteAsync(
            async (db, events, ct) =>
            {
                if (await db.Servers.Where(s => s.Id == serverId).ExecuteDeleteAsync(ct).ConfigureAwait(false) > 0)
                {
                    events.Add(JobEventKind.ServersChanged);
                }

                return true;
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken) =>
        database.ReadAsync<IReadOnlyList<JobServer>>(async db =>
            [.. (await db.Servers.ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToServer)
                .OrderBy(s => s.Id, StringComparer.Ordinal)]);

    public Task<int> RemoveStaleServersAsync(DateTimeOffset heartbeatBefore, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async (db, events, ct) =>
            {
                int removed = await db.Servers.Where(s => s.LastHeartbeatAt < heartbeatBefore).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                if (removed > 0)
                {
                    events.Add(JobEventKind.ServersChanged);
                }

                return removed;
            },
            cancellationToken);

    // ---- Helpers --------------------------------------------------------------------------

    /// <summary>The run, if <paramref name="leaseId"/> holds it.</summary>
    private static IQueryable<RunRow> Leased(NovisDbContext db, Guid runId, Guid leaseId) =>
        db.Runs.Where(r => r.Id == runId && r.Status == JobRunStatus.Running && r.LeaseId == leaseId);

    /// <summary>
    /// Inserts a pending run unless its job uses <see cref="OverlapPolicy.Skip"/> and already has an
    /// active run. The caller holds the job's row lock, so the check and the insert can't interleave
    /// with another enqueue of the job; the filtered unique index backs this up.
    /// </summary>
    private static async Task<bool> EnqueueLockedAsync(NovisDbContext db, EventBuffer events, JobRun run, CancellationToken cancellationToken)
    {
        string jobName = run.JobName;
        bool exclusive = await db.Jobs.Where(j => j.Name == jobName).Select(j => j.Overlap)
            .SingleAsync(cancellationToken).ConfigureAwait(false) == OverlapPolicy.Skip;
        if (exclusive && await db.Runs.AnyAsync(r => r.JobName == jobName, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        RunRow row = run.ToPendingRow(exclusive);
        db.Runs.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        events.Add(JobEventKind.RunEnqueued, run: row);
        return true;
    }
}
