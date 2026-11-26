namespace Novis;

/// <summary>
/// Declares an <see cref="IJob"/> implementation as a recurring job. Read at compile time by the
/// Novis source generator; configuration can override every value set here.
/// </summary>
/// <example>
/// <code>
/// [RecurringJob("0 */5 * * * *", Name = "send-digest", Queue = "mail")]
/// public sealed class SendDigestJob(IMailer mailer) : IJob { ... }
/// </code>
/// </example>
/// <param name="cron">
/// The schedule as a six-field cron expression with seconds
/// (<c>second minute hour day-of-month month day-of-week</c>).
/// </param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RecurringJobAttribute(string cron) : Attribute
{
    /// <summary>The schedule as a six-field cron expression with seconds.</summary>
    public string Cron { get; } = cron;

    /// <summary>The job's unique name. Defaults to the class name.</summary>
    public string? Name { get; set; }

    /// <summary>The queue runs are placed on. Defaults to <see cref="JobDefinition.DefaultQueue"/>.</summary>
    public string Queue { get; set; } = JobDefinition.DefaultQueue;

    /// <summary>The IANA time zone the cron expression is evaluated in. Defaults to UTC.</summary>
    public string? TimeZone { get; set; }

    /// <summary>A human-readable description shown in the dashboard.</summary>
    public string? Description { get; set; }

    /// <summary>What to do when an occurrence is due while a run is still active.</summary>
    public OverlapPolicy Overlap { get; set; } = OverlapPolicy.Skip;

    /// <summary>What to do with occurrences missed while no scheduler was running.</summary>
    public MisfirePolicy Misfire { get; set; } = MisfirePolicy.RunOnce;

    /// <summary>Total attempts per run including the first; 1 disables retries.</summary>
    public int MaxAttempts { get; set; } = 1;

    /// <summary>Run timeout in seconds; 0 means no timeout.</summary>
    /// <remarks>Seconds because attribute arguments cannot be <see cref="TimeSpan"/>.</remarks>
    public int TimeoutSeconds { get; set; }
}
