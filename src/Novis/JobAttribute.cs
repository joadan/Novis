namespace Novis;

/// <summary>
/// Declares an <see cref="IJob"/> implementation as a job with no schedule: it runs only when
/// triggered through <see cref="IJobManager.TriggerAsync"/>. Use <see cref="RecurringJobAttribute"/>
/// for scheduled jobs. Read at compile time by the Novis source generator; configuration can
/// override every value set here.
/// </summary>
/// <example>
/// <code>
/// [Job(Name = "rebuild-search-index", Queue = "maintenance")]
/// public sealed class RebuildSearchIndexJob(ISearchIndex index) : IJob { ... }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public class JobAttribute : Attribute
{
    /// <summary>The job's unique name. Defaults to the class name.</summary>
    public string? Name { get; set; }

    /// <summary>The queue runs are placed on. Defaults to <see cref="JobDefinition.DefaultQueue"/>.</summary>
    public string Queue { get; set; } = JobDefinition.DefaultQueue;

    /// <summary>A human-readable description shown in the dashboard.</summary>
    public string? Description { get; set; }

    /// <summary>What to do when a run is requested while another run of the job is active.</summary>
    public OverlapPolicy Overlap { get; set; } = OverlapPolicy.Skip;

    /// <summary>Total attempts per run including the first; 1 disables retries.</summary>
    public int MaxAttempts { get; set; } = 1;

    /// <summary>Run timeout in seconds; 0 means no timeout.</summary>
    /// <remarks>Seconds because attribute arguments cannot be <see cref="TimeSpan"/>.</remarks>
    public int TimeoutSeconds { get; set; }
}
