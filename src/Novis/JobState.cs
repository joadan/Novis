namespace Novis;

/// <summary>The mutable scheduling state of a job, kept next to its <see cref="JobDefinition"/>.</summary>
public sealed record JobState
{
    /// <summary>The job's unique name.</summary>
    public required string JobName { get; init; }

    /// <summary>Whether the scheduler is creating runs for the job.</summary>
    public bool IsPaused { get; init; }

    /// <summary>
    /// The next occurrence the scheduler will create a run for; <see langword="null"/> until a
    /// scheduler has computed it (new job, changed schedule, or resumed job), and always
    /// <see langword="null"/> for jobs without a <see cref="JobDefinition.Cron"/>.
    /// </summary>
    public DateTimeOffset? NextRunAt { get; init; }

    /// <summary>The most recent occurrence a run was created for.</summary>
    public DateTimeOffset? LastScheduledAt { get; init; }

    /// <summary>
    /// The schedule set in the dashboard, which overrides the definition's; <see langword="null"/>
    /// if none. Kept in the state, not the definition, so republishing definitions never clears it.
    /// </summary>
    public JobScheduleOverride? ScheduleOverride { get; init; }
}
