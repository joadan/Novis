namespace Novis;

/// <summary>
/// A job as stored and shown: the merged result of its <see cref="JobAttribute"/> or
/// <see cref="RecurringJobAttribute"/> and any configuration overrides (section
/// <c>Novis:Jobs:&lt;name&gt;</c>, same keys as the attributes). Workers publish definitions to the
/// store so that processes without the job assemblies (such as the dashboard) can see them.
/// </summary>
public sealed record JobDefinition
{
    /// <summary>The queue used when none is given.</summary>
    public const string DefaultQueue = "default";

    /// <summary>The job's unique name; the key for everything else.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The schedule as a six-field cron expression with seconds; <see langword="null"/> for a job
    /// that only runs when triggered.
    /// </summary>
    public string? Cron { get; init; }

    /// <summary>The IANA time zone the cron expression is evaluated in; <see langword="null"/> means UTC.</summary>
    public string? TimeZoneId { get; init; }

    /// <summary>The queue runs are placed on.</summary>
    public string Queue { get; init; } = DefaultQueue;

    /// <summary>A human-readable description.</summary>
    public string? Description { get; init; }

    /// <summary>What to do when an occurrence is due while a run is active.</summary>
    public OverlapPolicy Overlap { get; init; } = OverlapPolicy.Skip;

    /// <summary>What to do with missed occurrences.</summary>
    public MisfirePolicy Misfire { get; init; } = MisfirePolicy.RunOnce;

    /// <summary>How failed attempts are retried.</summary>
    public JobRetryPolicy Retry { get; init; } = JobRetryPolicy.None;

    /// <summary>The run timeout; <see langword="null"/> means none.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The implementing type's full name. Informational only; never used to load the type.</summary>
    public string? JobType { get; init; }
}
