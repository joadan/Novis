namespace Novis.EntityFrameworkCore.Storage;

// The tables. Rows are mutable classes for EF Core; the stores map them to Novis's records, so the
// public model never depends on how it is stored.

/// <summary>A job: its definition (written by workers) and its scheduling state, in one row.</summary>
internal sealed class JobRow
{
    public string Name { get; set; } = "";

    // ---- Definition ----
    public string? Cron { get; set; }

    public string? TimeZoneId { get; set; }

    public string Queue { get; set; } = "";

    public string? Description { get; set; }

    public OverlapPolicy Overlap { get; set; }

    public MisfirePolicy Misfire { get; set; }

    public int RetryMaxAttempts { get; set; }

    public TimeSpan RetryInitialDelay { get; set; }

    public double RetryBackoffMultiplier { get; set; }

    public TimeSpan RetryMaxDelay { get; set; }

    public TimeSpan? Timeout { get; set; }

    public string? JobType { get; set; }

    // ---- State ----
    public bool IsPaused { get; set; }

    public DateTimeOffset? NextRunAt { get; set; }

    public DateTimeOffset? LastScheduledAt { get; set; }

    /// <summary>Set when the dashboard's override exists; the override's other columns may both be null.</summary>
    public DateTimeOffset? OverrideSetAt { get; set; }

    public string? OverrideCron { get; set; }

    public string? OverrideTimeZoneId { get; set; }
}

/// <summary>An active run, pending or running.</summary>
internal sealed class RunRow
{
    public Guid Id { get; set; }

    public string JobName { get; set; } = "";

    public string Queue { get; set; } = "";

    public JobRunTrigger Trigger { get; set; }

    public DateTimeOffset ScheduledFor { get; set; }

    public DateTimeOffset EnqueuedAt { get; set; }

    public DateTimeOffset DueAt { get; set; }

    public int Attempt { get; set; }

    public JobRunStatus Status { get; set; }

    public string? WorkerId { get; set; }

    public Guid? LeaseId { get; set; }

    public DateTimeOffset? LeaseExpiresAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public bool CancellationRequested { get; set; }

    /// <summary>
    /// The job used <see cref="OverlapPolicy.Skip"/> when the run was enqueued. A filtered unique
    /// index allows one such run per job, so the database itself enforces no self-overlap.
    /// </summary>
    public bool IsExclusive { get; set; }
}

/// <summary>A state event. Positions come from <see cref="CounterRow"/>, never from an identity column.</summary>
internal sealed class EventRow
{
    public long Position { get; set; }

    public JobEventKind Kind { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public string? JobName { get; set; }

    public Guid? RunId { get; set; }

    public int? Attempt { get; set; }

    public string? WorkerId { get; set; }

    public JobRunOutcome? Outcome { get; set; }
}

/// <summary>A line of run output. <see cref="Sequence"/> is an identity column.</summary>
internal sealed class OutputRow
{
    public long Sequence { get; set; }

    public Guid RunId { get; set; }

    public int Attempt { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public JobRunOutputKind Kind { get; set; }

    public int? Level { get; set; }

    public string? Category { get; set; }

    public string? Message { get; set; }

    public double? Percent { get; set; }
}

/// <summary>A finished attempt. <see cref="Id"/> is an identity column that orders ties in paging.</summary>
internal sealed class HistoryRow
{
    public long Id { get; set; }

    public Guid RunId { get; set; }

    public int Attempt { get; set; }

    public string JobName { get; set; } = "";

    public string Queue { get; set; } = "";

    public JobRunTrigger Trigger { get; set; }

    public DateTimeOffset ScheduledFor { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset CompletedAt { get; set; }

    public JobRunOutcome Outcome { get; set; }

    public bool WillRetry { get; set; }

    public string? WorkerId { get; set; }

    public string? ErrorType { get; set; }

    public string? ErrorMessage { get; set; }

    public string? ErrorDetails { get; set; }
}

/// <summary>A registered process.</summary>
internal sealed class ServerRow
{
    public string Id { get; set; } = "";

    public string? HostName { get; set; }

    public NovisRoles Roles { get; set; }

    public List<string> Queues { get; set; } = [];

    public List<string> JobNames { get; set; } = [];

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset LastHeartbeatAt { get; set; }
}

/// <summary>A named counter; the <c>events</c> row is the event log's last position.</summary>
internal sealed class CounterRow
{
    public const string Events = "events";

    public string Name { get; set; } = "";

    public long Value { get; set; }
}
