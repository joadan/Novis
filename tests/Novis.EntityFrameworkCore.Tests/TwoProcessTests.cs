using System.Collections.Concurrent;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Novis.Storage;

namespace Novis.EntityFrameworkCore.Tests;

/// <summary>
/// The deployment Novis is designed for, end to end and in real time: a worker service (Scheduler
/// and Worker roles, with the jobs) and an admin app (Dashboard role only, without the jobs) as two
/// hosts sharing one database. Nothing passes between them except through the store.
/// </summary>
public abstract class TwoProcessTests(TestDatabase database)
{
    private static readonly TimeSpan RealTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FastPoll = TimeSpan.FromMilliseconds(100);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_app_without_the_jobs_triggers_cancels_and_watches_runs_on_the_worker()
    {
        await database.CreateStoresAsync(TimeProvider.System); // empties the tables, or skips

        Signals signals = new();
        using IHost worker = BuildHost(NovisRoles.Scheduler | NovisRoles.Worker, signals, novis => novis
            .AddJob<GreetingJob>()
            .AddJob<WaitingJob>()
            .AddJob<HeartbeatJob>());
        using IHost admin = BuildHost(NovisRoles.Dashboard, signals, _ => { });
        await worker.StartAsync(Ct);
        await admin.StartAsync(Ct);

        IJobMonitor monitor = admin.Services.GetRequiredService<IJobMonitor>();
        IJobManager manager = admin.Services.GetRequiredService<IJobManager>();
        IJobEventBus bus = admin.Services.GetRequiredService<IJobEventBus>();
        ConcurrentQueue<JobEvent> seen = new();
        using CancellationTokenSource stopWatching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task watching = WatchAsync(bus, seen, stopWatching.Token);

        // The worker published its jobs; the admin app sees them though it has none of their classes.
        IReadOnlyList<JobSummary> jobs = await WaitForAsync("the published jobs", async () =>
            (await monitor.GetJobsAsync(Ct)) is { Count: 3 } all && all.All(j => !j.IsOrphaned) ? all : null);
        Assert.Equal(["greeting", "heartbeat", "waiting"], jobs.Select(j => j.Definition.Name));

        // Trigger from the admin app; the worker runs it and the admin app sees it finish.
        TriggerResult greeting = await manager.TriggerAsync("greeting", Ct);
        Assert.Equal(EnqueueResult.Enqueued, greeting.Result);
        JobEvent completed = await WaitForAsync("the triggered run to complete", () => Task.FromResult(
            seen.FirstOrDefault(e => e.Kind == JobEventKind.RunCompleted && e.RunId == greeting.RunId)));
        Assert.Equal(JobRunOutcome.Succeeded, completed.Outcome);
        Assert.Equal(JobRunOutcome.Succeeded, (await monitor.GetJobAsync("greeting", Ct))?.LastRun?.Outcome);

        // Cancel a running job from the admin app; the worker hears of it through the event log.
        TriggerResult waiting = await manager.TriggerAsync("waiting", Ct);
        await WaitForAsync("the waiting job to start", () => Task.FromResult(signals.WaitingStarted.Task.IsCompleted ? "started" : null));
        Assert.True(await manager.CancelRunAsync(waiting.RunId!.Value, Ct));
        JobEvent cancelled = await WaitForAsync("the cancelled run to complete", () => Task.FromResult(
            seen.FirstOrDefault(e => e.Kind == JobEventKind.RunCompleted && e.RunId == waiting.RunId)));
        Assert.Equal(JobRunOutcome.Cancelled, cancelled.Outcome);

        // The worker's scheduler runs the recurring job on its own.
        JobRunRecord heartbeat = await WaitForAsync("a scheduled run", async () =>
            (await monitor.GetHistoryAsync(new JobHistoryQuery { JobName = "heartbeat" }, Ct)).Items.FirstOrDefault());
        Assert.Equal(JobRunTrigger.Schedule, heartbeat.Trigger);

        // Both processes are registered, with their roles.
        IReadOnlyList<JobServer> servers = await monitor.GetServersAsync(Ct);
        Assert.Equal([NovisRoles.Scheduler | NovisRoles.Worker, NovisRoles.Dashboard], servers.Select(s => s.Roles).Order());

        // The admin app's view of the log has no holes.
        List<long> positions = [.. seen.Select(e => e.Position)];
        Assert.Equal(Enumerable.Range((int)positions[0], positions.Count).Select(p => (long)p), positions);

        await stopWatching.CancelAsync();
        await watching;
        await admin.StopAsync(Ct);
        await worker.StopAsync(Ct);
    }

    private IHost BuildHost(NovisRoles roles, Signals signals, Action<NovisBuilder> jobs)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(signals);
        builder.Services.AddNovis(novis => jobs(UseStore(novis)));
        builder.Services.Configure<NovisOptions>(o =>
        {
            o.Roles = roles;
            o.ServerId = $"{roles}-{Guid.NewGuid():N}";
            o.EventPollInterval = FastPoll;
        });
        builder.Services.Configure<NovisSchedulerOptions>(o => o.PollInterval = FastPoll);
        builder.Services.Configure<NovisWorkerOptions>(o =>
        {
            o.PollInterval = FastPoll;

            // Renewal far beyond the test's wait, so only the event log can deliver the cancellation.
            (o.LeaseDuration, o.LeaseRenewalInterval) = (TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));
        });
        return builder.Build();
    }

    private NovisBuilder UseStore(NovisBuilder novis)
    {
        database.UseStore(novis, database.ConnectionString);
        return novis;
    }

    private static async Task WatchAsync(IJobEventBus bus, ConcurrentQueue<JobEvent> seen, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (JobEvent e in bus.SubscribeAsync(null, cancellationToken))
            {
                seen.Enqueue(e);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task<T> WaitForAsync<T>(string what, Func<Task<T?>> probe)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + RealTimeout;
        while (true)
        {
            if (await probe() is { } value)
            {
                return value;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, $"Timed out waiting for {what}.");
            await Task.Delay(50, Ct);
        }
    }
}

public sealed class SqliteTwoProcessTests(SqliteDatabase database) : TwoProcessTests(database), IClassFixture<SqliteDatabase>;

public sealed class SqlServerTwoProcessTests(SqlServerDatabase database) : TwoProcessTests(database), IClassFixture<SqlServerDatabase>;

public sealed class PostgreSqlTwoProcessTests(PostgreSqlDatabase database) : TwoProcessTests(database), IClassFixture<PostgreSqlDatabase>;

/// <summary>Lets the test know what the worker's jobs did.</summary>
public sealed class Signals
{
    public TaskCompletionSource WaitingStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

[Job(Name = "greeting")]
public sealed class GreetingJob(ILogger<GreetingJob> logger) : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Hello from the worker");
        return Task.CompletedTask;
    }
}

[Job(Name = "waiting")]
public sealed class WaitingJob(Signals signals) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        signals.WaitingStarted.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}

[RecurringJob("* * * * * *", Name = "heartbeat")]
public sealed class HeartbeatJob : IJob
{
    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}
