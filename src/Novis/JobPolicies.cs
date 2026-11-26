namespace Novis;

/// <summary>What to do when a job's occurrence is due while a run of the same job is active.</summary>
public enum OverlapPolicy
{
    /// <summary>Do not create the run; the occurrence is skipped. The default.</summary>
    Skip = 0,

    /// <summary>Create the run; runs of the job may execute concurrently.</summary>
    Allow = 1,
}

/// <summary>
/// What to do with occurrences the scheduler reaches later than its misfire threshold (a scheduler
/// option), for example because no scheduler was running.
/// </summary>
public enum MisfirePolicy
{
    /// <summary>Run once to catch up, then continue with the next future occurrence. The default.</summary>
    RunOnce = 0,

    /// <summary>Skip all missed occurrences and continue with the next future occurrence.</summary>
    Skip = 1,
}

/// <summary>How failed attempts are retried.</summary>
/// <param name="MaxAttempts">Total attempts including the first; 1 disables retries.</param>
/// <param name="InitialDelay">Delay before the second attempt.</param>
/// <param name="BackoffMultiplier">Factor applied to the delay for each further attempt.</param>
/// <param name="MaxDelay">Upper bound for the delay between attempts.</param>
public sealed record JobRetryPolicy(
    int MaxAttempts,
    TimeSpan InitialDelay,
    double BackoffMultiplier,
    TimeSpan MaxDelay)
{
    /// <summary>A single attempt, no retries.</summary>
    public static JobRetryPolicy None { get; } = new(1, TimeSpan.Zero, 1, TimeSpan.Zero);
}
