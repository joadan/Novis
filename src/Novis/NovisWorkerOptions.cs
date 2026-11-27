using Microsoft.Extensions.Logging;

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

    /// <summary>
    /// Whether a run's log entries and progress reports are captured as live output for the
    /// dashboard. Log entries still go to the host's logging either way. Default <see langword="true"/>.
    /// </summary>
    public bool CaptureOutput { get; set; } = true;

    /// <summary>The lowest log level captured as run output. Default <see cref="LogLevel.Information"/>.</summary>
    public LogLevel OutputMinimumLevel { get; set; } = LogLevel.Information;

    /// <summary>
    /// How often captured output is written to the store; also how often progress reports are
    /// written at most (the latest wins). Default 1 second.
    /// </summary>
    public TimeSpan OutputFlushInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The most log lines kept per flush; excess lines are dropped and counted in a marker line.
    /// Default 100.
    /// </summary>
    public int MaxOutputLinesPerFlush { get; set; } = 100;

    /// <summary>
    /// The most log lines kept per attempt; excess lines are dropped and counted in one marker line
    /// at the end. Default 1,000.
    /// </summary>
    public int MaxOutputLinesPerRun { get; set; } = 1_000;
}
