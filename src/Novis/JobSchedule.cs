namespace Novis;

/// <summary>A cron schedule and the time zone it is evaluated in.</summary>
/// <param name="Cron">A six-field cron expression with seconds.</param>
/// <param name="TimeZoneId">An IANA time zone id; <see langword="null"/> means UTC.</param>
public sealed record JobSchedule(string Cron, string? TimeZoneId)
{
    /// <summary>
    /// The schedule the scheduler uses: the dashboard's <see cref="JobState.ScheduleOverride"/> over
    /// the definition's schedule (which already includes configuration over the attribute).
    /// <see langword="null"/> for a job without a schedule.
    /// </summary>
    internal static JobSchedule? Effective(JobDefinition definition, JobState? state)
    {
        if (definition.Cron is null)
        {
            return null; // jobs without a schedule can't be overridden
        }

        JobScheduleOverride? scheduleOverride = state?.ScheduleOverride;
        return new JobSchedule(
            scheduleOverride?.Cron ?? definition.Cron,
            scheduleOverride?.TimeZoneId ?? definition.TimeZoneId);
    }
}

/// <summary>
/// A schedule set in the dashboard. It overrides the job's schedule from code and configuration,
/// survives deploys (workers republish definitions, never state), and can be reset.
/// </summary>
public sealed record JobScheduleOverride
{
    /// <summary>The cron expression to use; <see langword="null"/> keeps the job's own.</summary>
    public string? Cron { get; init; }

    /// <summary>
    /// The IANA time zone to use; <see langword="null"/> keeps the job's own. To force UTC on a job
    /// that has another zone, use <c>"UTC"</c>.
    /// </summary>
    public string? TimeZoneId { get; init; }

    /// <summary>When the override was set.</summary>
    public required DateTimeOffset SetAt { get; init; }
}

/// <summary>Whether a schedule could be set or previewed, and if not, why.</summary>
public enum ScheduleStatus
{
    /// <summary>The schedule is valid (and was applied, for a change).</summary>
    Ok = 0,

    /// <summary>No job has that name.</summary>
    JobNotFound = 1,

    /// <summary>The job has no schedule in code or configuration (a <see cref="JobAttribute"/> job), so it can't be given one here.</summary>
    NotRecurring = 2,

    /// <summary>The cron expression is not a valid six-field expression with seconds.</summary>
    InvalidCron = 3,

    /// <summary>The time zone id is unknown on this machine.</summary>
    UnknownTimeZone = 4,

    /// <summary>Neither a cron expression nor a time zone was given.</summary>
    NothingToSet = 5,
}

/// <summary>The result of <see cref="IJobManager.SetScheduleAsync"/> or <see cref="IJobManager.ResetScheduleAsync"/>.</summary>
/// <param name="Status">Whether the change was applied, and if not, why.</param>
/// <param name="Message">A message for the user when <paramref name="Status"/> is not <see cref="ScheduleStatus.Ok"/>.</param>
public sealed record ScheduleChangeResult(ScheduleStatus Status, string? Message = null)
{
    /// <summary>Whether the change was applied.</summary>
    public bool Succeeded => Status == ScheduleStatus.Ok;
}

/// <summary>The result of <see cref="IJobMonitor.PreviewSchedule"/>.</summary>
/// <param name="Status">Whether the schedule is valid, and if not, why.</param>
/// <param name="Message">A message for the user when <paramref name="Status"/> is not <see cref="ScheduleStatus.Ok"/>.</param>
/// <param name="Occurrences">The next occurrences in UTC; empty when invalid.</param>
public sealed record SchedulePreview(ScheduleStatus Status, string? Message, IReadOnlyList<DateTimeOffset> Occurrences)
{
    /// <summary>Whether the schedule is valid.</summary>
    public bool IsValid => Status == ScheduleStatus.Ok;
}
