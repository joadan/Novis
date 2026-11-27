namespace Novis.Scheduling;

/// <summary>Retry decisions shared by the scheduler (abandoned attempts) and the worker (failed attempts).</summary>
internal static class RetryBackoff
{
    /// <summary>Whether another attempt is allowed after <paramref name="attempt"/> ended.</summary>
    public static bool CanRetry(JobRetryPolicy policy, int attempt) => attempt < policy.MaxAttempts;

    /// <summary>
    /// The delay before the attempt after <paramref name="attempt"/>:
    /// <c>InitialDelay × BackoffMultiplier^(attempt − 1)</c>, capped at <c>MaxDelay</c>.
    /// </summary>
    public static TimeSpan GetDelay(JobRetryPolicy policy, int attempt)
    {
        double ticks = policy.InitialDelay.Ticks * Math.Pow(policy.BackoffMultiplier, Math.Max(0, attempt - 1));
        if (policy.MaxDelay > TimeSpan.Zero && ticks > policy.MaxDelay.Ticks)
        {
            return policy.MaxDelay;
        }

        return ticks >= TimeSpan.MaxValue.Ticks ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)ticks);
    }
}
