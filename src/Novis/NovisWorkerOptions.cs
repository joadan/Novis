namespace Novis;

/// <summary>Settings for the Worker role.</summary>
public sealed class NovisWorkerOptions
{
    /// <summary>The queues to claim runs from. Default <see cref="JobDefinition.DefaultQueue"/> only.</summary>
    public IList<string> Queues { get; } = [JobDefinition.DefaultQueue];

    /// <summary>The maximum number of runs executing at once. Default 10.</summary>
    public int MaxConcurrency { get; set; } = 10;

    /// <summary>How often the worker looks for runs while it has free capacity. Default 1 second.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a claim holds without a heartbeat. After that the scheduler records the attempt as
    /// <see cref="JobRunOutcome.Abandoned"/> and retries or completes the run. Default 30 seconds.
    /// </summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often a running run's lease is renewed, which is also how quickly a cancellation request
    /// reaches the job. Must be shorter than <see cref="LeaseDuration"/>. Default 10 seconds.
    /// </summary>
    public TimeSpan LeaseRenewalInterval { get; set; } = TimeSpan.FromSeconds(10);
}
