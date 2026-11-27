namespace Novis;

/// <summary>Settings for the Scheduler role.</summary>
public sealed class NovisSchedulerOptions
{
    /// <summary>How often the scheduler looks for due jobs and expired leases. Default 1 second.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The maximum number of due jobs, and of expired leases, handled per poll. Default 100.</summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>
    /// How late an occurrence may be before it counts as missed and the job's
    /// <see cref="MisfirePolicy"/> applies. Default 1 minute.
    /// </summary>
    public TimeSpan MisfireThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long a server may go without a heartbeat before it counts as gone: its jobs become
    /// orphaned unless another live server has them, and housekeeping removes it. Default 1 minute.
    /// </summary>
    public TimeSpan ServerTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long run history is kept; <see langword="null"/> keeps it forever. Default 30 days.
    /// </summary>
    public TimeSpan? HistoryRetention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>
    /// How long state events are kept in the event log. Readers that fall further behind reload
    /// their view from the store instead of replaying events. Default 1 hour.
    /// </summary>
    public TimeSpan EventRetention { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long runs' live output (log lines, progress) is kept. Default 24 hours.</summary>
    public TimeSpan OutputRetention { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How often stale servers, old history, old events, and old output are removed. Default 5 minutes.</summary>
    public TimeSpan HousekeepingInterval { get; set; } = TimeSpan.FromMinutes(5);
}
