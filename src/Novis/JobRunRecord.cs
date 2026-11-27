namespace Novis;

/// <summary>A finished attempt of a run, as kept in the history store.</summary>
public sealed record JobRunRecord
{
    /// <summary>Identifies the run; shared by all attempts.</summary>
    public required Guid RunId { get; init; }

    /// <summary>The attempt number; together with <see cref="RunId"/> the record's key.</summary>
    public required int Attempt { get; init; }

    /// <summary>The job's unique name.</summary>
    public required string JobName { get; init; }

    /// <summary>The queue the run was on.</summary>
    public required string Queue { get; init; }

    /// <summary>What caused the run.</summary>
    public JobRunTrigger Trigger { get; init; }

    /// <summary>The occurrence the run was created for.</summary>
    public required DateTimeOffset ScheduledFor { get; init; }

    /// <summary>When the attempt started; <see langword="null"/> if it never started (cancelled while pending).</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When the attempt finished.</summary>
    public required DateTimeOffset CompletedAt { get; init; }

    /// <summary>How the attempt ended.</summary>
    public required JobRunOutcome Outcome { get; init; }

    /// <summary>Whether a further attempt was scheduled after this one.</summary>
    public bool WillRetry { get; init; }

    /// <summary>The worker that ran the attempt.</summary>
    public string? WorkerId { get; init; }

    /// <summary>
    /// The error, for <see cref="JobRunOutcome.Failed"/> and <see cref="JobRunOutcome.TimedOut"/>; for
    /// <see cref="JobRunOutcome.Abandoned"/>, a description of the expired lease.
    /// </summary>
    public JobError? Error { get; init; }
}

/// <summary>How an attempt ended.</summary>
public enum JobRunOutcome
{
    /// <summary>The job completed without throwing.</summary>
    Succeeded = 0,

    /// <summary>The job threw an exception.</summary>
    Failed = 1,

    /// <summary>The job was cancelled on request or by shutdown.</summary>
    Cancelled = 2,

    /// <summary>The job exceeded its timeout.</summary>
    TimedOut = 3,

    /// <summary>The worker's lease expired without the attempt being completed (crash or lost connection).</summary>
    Abandoned = 4,
}

/// <summary>An error captured from a failed attempt.</summary>
/// <param name="Type">The exception's full type name.</param>
/// <param name="Message">The exception message.</param>
/// <param name="Details">The full exception text including stack trace; APIs decide whether to expose it.</param>
public sealed record JobError(string Type, string Message, string? Details);
