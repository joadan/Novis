using Novis.Scheduling;

namespace Novis.Tests.Scheduling;

public sealed class RetryBackoffTests
{
    private static readonly JobRetryPolicy Policy = new(MaxAttempts: 5, TimeSpan.FromSeconds(10), BackoffMultiplier: 3, MaxDelay: TimeSpan.FromMinutes(2));

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 30)]
    [InlineData(3, 90)]
    [InlineData(4, 120)] // 270 s capped at 2 minutes
    public void Delay_grows_geometrically_up_to_the_cap(int attempt, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), RetryBackoff.GetDelay(Policy, attempt));

    [Fact]
    public void Huge_attempt_counts_do_not_overflow() =>
        Assert.Equal(TimeSpan.MaxValue, RetryBackoff.GetDelay(Policy with { MaxDelay = TimeSpan.Zero }, 10_000));

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void Retry_is_allowed_until_max_attempts(int attempt, bool expected) =>
        Assert.Equal(expected, RetryBackoff.CanRetry(Policy, attempt));
}
