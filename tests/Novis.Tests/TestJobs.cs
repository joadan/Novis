using System.Collections.Concurrent;

namespace Novis.Tests;

/// <summary>Shared state between a test and the jobs it runs; register as a singleton.</summary>
public sealed class Probe
{
    public ConcurrentQueue<JobContext> Contexts { get; } = new();

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>What the job does; completes at once by default.</summary>
    public Func<JobContext, CancellationToken, Task> Behavior { get; set; } = static (_, _) => Task.CompletedTask;

    public int ScopesDisposed;

    public static Task WaitForCancellation(JobContext context, CancellationToken cancellationToken) =>
        Task.Delay(Timeout.Infinite, cancellationToken);
}

/// <summary>A scoped dependency, to check that each run gets and disposes its own scope.</summary>
public sealed class ScopedDependency(Probe probe) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref probe.ScopesDisposed);
        return ValueTask.CompletedTask;
    }
}

[Job(Name = "probe", MaxAttempts = 2, TimeoutSeconds = 5)]
public sealed class ProbeJob(Probe probe, ScopedDependency dependency) : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        GC.KeepAlive(dependency);
        probe.Contexts.Enqueue(context);
        probe.Started.TrySetResult();
        return probe.Behavior(context, cancellationToken);
    }
}

[RecurringJob("* * * * * *", Name = "every-second")]
public sealed class EverySecondJob(Probe probe) : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        probe.Contexts.Enqueue(context);
        probe.Started.TrySetResult();
        return Task.CompletedTask;
    }
}

[RecurringJob("0 30 6 * * 1-5", Queue = "reports", TimeZone = "Europe/Stockholm", Description = "Weekday report",
    Overlap = OverlapPolicy.Allow, Misfire = MisfirePolicy.Skip, MaxAttempts = 4, TimeoutSeconds = 90)]
public sealed class WeekdayReportJob : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class UnmarkedJob : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

[Job(Name = "probe")]
public sealed class ClashingNameJob : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}
