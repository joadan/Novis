namespace Novis;

/// <summary>
/// Declares an <see cref="IJob"/> implementation as a recurring job. Read at compile time by the
/// Novis source generator; configuration can override every value set here. A recurring job can
/// also be triggered manually.
/// </summary>
/// <example>
/// <code>
/// [RecurringJob("0 */5 * * * *", Name = "send-digest", Queue = "mail")]
/// public sealed class SendDigestJob(IMailer mailer) : IJob { ... }
/// </code>
/// </example>
/// <param name="cron">
/// The schedule as a six-field cron expression with seconds
/// (<c>second minute hour day-of-month month day-of-week</c>), parsed with Cronos.
/// </param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RecurringJobAttribute(string cron) : JobAttribute
{
    /// <summary>The schedule as a six-field cron expression with seconds.</summary>
    public string Cron { get; } = cron;

    /// <summary>The IANA time zone the cron expression is evaluated in. Defaults to UTC.</summary>
    public string? TimeZone { get; set; }

    /// <summary>What to do with occurrences that are later than the scheduler's misfire threshold.</summary>
    public MisfirePolicy Misfire { get; set; } = MisfirePolicy.RunOnce;
}
