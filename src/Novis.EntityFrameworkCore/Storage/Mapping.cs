using Microsoft.Extensions.Logging;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>Maps rows to Novis's records and back.</summary>
internal static class Mapping
{
    public static JobDefinition ToDefinition(this JobRow row) => new()
    {
        Name = row.Name,
        Cron = row.Cron,
        TimeZoneId = row.TimeZoneId,
        Queue = row.Queue,
        Description = row.Description,
        Overlap = row.Overlap,
        Misfire = row.Misfire,
        Retry = new JobRetryPolicy(row.RetryMaxAttempts, row.RetryInitialDelay, row.RetryBackoffMultiplier, row.RetryMaxDelay),
        Timeout = row.Timeout,
        JobType = row.JobType,
    };

    public static JobState ToState(this JobRow row) => new()
    {
        JobName = row.Name,
        IsPaused = row.IsPaused,
        NextRunAt = row.NextRunAt,
        LastScheduledAt = row.LastScheduledAt,
        ScheduleOverride = row.OverrideSetAt is { } setAt
            ? new JobScheduleOverride { Cron = row.OverrideCron, TimeZoneId = row.OverrideTimeZoneId, SetAt = setAt }
            : null,
    };

    /// <summary>Copies a definition's columns; leaves the state alone.</summary>
    public static void SetDefinition(this JobRow row, JobDefinition definition)
    {
        row.Name = definition.Name;
        row.Cron = definition.Cron;
        row.TimeZoneId = definition.TimeZoneId;
        row.Queue = definition.Queue;
        row.Description = definition.Description;
        row.Overlap = definition.Overlap;
        row.Misfire = definition.Misfire;
        row.RetryMaxAttempts = definition.Retry.MaxAttempts;
        row.RetryInitialDelay = definition.Retry.InitialDelay;
        row.RetryBackoffMultiplier = definition.Retry.BackoffMultiplier;
        row.RetryMaxDelay = definition.Retry.MaxDelay;
        row.Timeout = definition.Timeout;
        row.JobType = definition.JobType;
    }

    /// <summary>
    /// The schedule the scheduler uses: the override over the definition's. Mirrors
    /// <c>JobSchedule.Effective</c> in Novis, which is internal.
    /// </summary>
    public static (string Cron, string? TimeZoneId)? EffectiveSchedule(JobDefinition definition, JobRow state) =>
        definition.Cron is null
            ? null
            : (state.OverrideCron ?? definition.Cron, state.OverrideTimeZoneId ?? definition.TimeZoneId);

    public static JobRun ToRun(this RunRow row) => new()
    {
        Id = row.Id,
        JobName = row.JobName,
        Queue = row.Queue,
        Trigger = row.Trigger,
        ScheduledFor = row.ScheduledFor,
        EnqueuedAt = row.EnqueuedAt,
        DueAt = row.DueAt,
        Attempt = row.Attempt,
        Status = row.Status,
        WorkerId = row.WorkerId,
        LeaseId = row.LeaseId,
        LeaseExpiresAt = row.LeaseExpiresAt,
        StartedAt = row.StartedAt,
        CancellationRequested = row.CancellationRequested,
    };

    /// <summary>A new pending run, as every store stores it: without lease or worker.</summary>
    public static RunRow ToPendingRow(this JobRun run, bool exclusive) => new()
    {
        Id = run.Id,
        JobName = run.JobName,
        Queue = run.Queue,
        Trigger = run.Trigger,
        ScheduledFor = run.ScheduledFor,
        EnqueuedAt = run.EnqueuedAt,
        DueAt = run.DueAt,
        Attempt = run.Attempt,
        Status = JobRunStatus.Pending,
        CancellationRequested = run.CancellationRequested,
        IsExclusive = exclusive,
    };

    public static JobEvent ToEvent(this EventRow row) => new()
    {
        Position = row.Position,
        Kind = row.Kind,
        Timestamp = row.Timestamp,
        JobName = row.JobName,
        RunId = row.RunId,
        Attempt = row.Attempt,
        WorkerId = row.WorkerId,
        Outcome = row.Outcome,
    };

    public static JobRunOutput ToOutput(this OutputRow row) => new()
    {
        Sequence = row.Sequence,
        RunId = row.RunId,
        Attempt = row.Attempt,
        Timestamp = row.Timestamp,
        Kind = row.Kind,
        Level = (LogLevel?)row.Level,
        Category = row.Category,
        Message = row.Message,
        Percent = row.Percent,
    };

    public static OutputRow ToRow(this JobRunOutput output, Guid runId) => new()
    {
        RunId = runId,
        Attempt = output.Attempt,
        Timestamp = output.Timestamp,
        Kind = output.Kind,
        Level = (int?)output.Level,
        Category = output.Category,
        Message = output.Message,
        Percent = output.Percent,
    };

    public static JobRunRecord ToRecord(this HistoryRow row) => new()
    {
        RunId = row.RunId,
        Attempt = row.Attempt,
        JobName = row.JobName,
        Queue = row.Queue,
        Trigger = row.Trigger,
        ScheduledFor = row.ScheduledFor,
        StartedAt = row.StartedAt,
        CompletedAt = row.CompletedAt,
        Outcome = row.Outcome,
        WillRetry = row.WillRetry,
        WorkerId = row.WorkerId,
        Error = row.ErrorType is null ? null : new JobError(row.ErrorType, row.ErrorMessage ?? "", row.ErrorDetails),
    };

    public static void SetRecord(this HistoryRow row, JobRunRecord record)
    {
        row.RunId = record.RunId;
        row.Attempt = record.Attempt;
        row.JobName = record.JobName;
        row.Queue = record.Queue;
        row.Trigger = record.Trigger;
        row.ScheduledFor = record.ScheduledFor;
        row.StartedAt = record.StartedAt;
        row.CompletedAt = record.CompletedAt;
        row.Outcome = record.Outcome;
        row.WillRetry = record.WillRetry;
        row.WorkerId = record.WorkerId;
        row.ErrorType = record.Error?.Type;
        row.ErrorMessage = record.Error?.Message;
        row.ErrorDetails = record.Error?.Details;
    }

    public static JobServer ToServer(this ServerRow row) => new()
    {
        Id = row.Id,
        HostName = row.HostName,
        Roles = row.Roles,
        Queues = [.. row.Queues],
        JobNames = [.. row.JobNames],
        StartedAt = row.StartedAt,
        LastHeartbeatAt = row.LastHeartbeatAt,
    };

    public static void SetServer(this ServerRow row, JobServer server)
    {
        row.Id = server.Id;
        row.HostName = server.HostName;
        row.Roles = server.Roles;
        row.Queues = [.. server.Queues];
        row.JobNames = [.. server.JobNames];
        row.StartedAt = server.StartedAt;
        row.LastHeartbeatAt = server.LastHeartbeatAt;
    }
}
