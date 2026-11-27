using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Novis.Storage;

namespace Novis.Tests.Hosting;

/// <summary>End to end, in real time: a host with AddNovis and the in-memory store.</summary>
public sealed class NovisHostTests
{
    private static readonly TimeSpan RealTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FastPoll = TimeSpan.FromMilliseconds(50);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recurring_job_is_scheduled_executed_and_recorded()
    {
        Probe probe = new();
        using IHost host = BuildHost(probe, novis => novis.AddJob<EverySecondJob>());
        await host.StartAsync(Ct);

        await probe.Started.Task.WaitAsync(RealTimeout, Ct);
        IJobHistoryStore history = host.Services.GetRequiredService<IJobHistoryStore>();
        JobRunRecord record = await WaitForAsync(async () =>
            (await history.QueryAsync(new JobHistoryQuery { JobName = "every-second" }, Ct)).Items.FirstOrDefault());

        Assert.Equal(JobRunOutcome.Succeeded, record.Outcome);
        Assert.Equal(JobRunTrigger.Schedule, record.Trigger);
        Assert.Equal(0, record.ScheduledFor.Millisecond);

        IJobStore store = host.Services.GetRequiredService<IJobStore>();
        JobServer server = Assert.Single(await store.GetServersAsync(Ct));
        Assert.Equal(NovisRoles.All, server.Roles);
        Assert.Equal(["every-second"], server.JobNames);

        await host.StopAsync(Ct);
        Assert.Empty(await store.GetServersAsync(Ct));
    }

    [Fact]
    public async Task Shutdown_lets_a_running_attempt_finish()
    {
        Probe probe = new();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.Behavior = (_, _) => release.Task; // ignores cancellation
        using IHost host = BuildHost(probe, novis => novis.AddJob<ProbeJob>(), services => services.AddScoped<ScopedDependency>());
        await host.StartAsync(Ct);

        IJobStore store = host.Services.GetRequiredService<IJobStore>();
        await WaitForAsync(async () => (await store.GetDefinitionsAsync(Ct)).Count > 0 ? "published" : null);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.Equal(EnqueueResult.Enqueued, await store.TryEnqueueAsync(
            new JobRun { Id = Guid.CreateVersion7(), JobName = "probe", Queue = JobDefinition.DefaultQueue, Trigger = JobRunTrigger.Manual, ScheduledFor = now, EnqueuedAt = now, DueAt = now },
            Ct));
        await probe.Started.Task.WaitAsync(RealTimeout, Ct);

        Task stopping = host.StopAsync(Ct);
        await Task.Delay(200, Ct);
        Assert.False(stopping.IsCompleted);

        release.SetResult();
        await stopping.WaitAsync(RealTimeout, Ct);

        IJobHistoryStore history = host.Services.GetRequiredService<IJobHistoryStore>();
        Assert.Equal(JobRunOutcome.Succeeded, Assert.Single((await history.QueryAsync(new JobHistoryQuery(), Ct)).Items).Outcome);
        Assert.Empty(await store.GetActiveRunsAsync(null, Ct));
    }

    [Fact]
    public async Task Process_without_worker_role_runs_nothing()
    {
        Probe probe = new();
        using IHost host = BuildHost(
            probe,
            novis => novis.AddJob<EverySecondJob>(),
            services => services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Scheduler | NovisRoles.Dashboard));
        await host.StartAsync(Ct);

        IJobStore store = host.Services.GetRequiredService<IJobStore>();
        JobServer server = await WaitForAsync(async () => (await store.GetServersAsync(Ct)).FirstOrDefault());
        await Task.Delay(1500, Ct);

        Assert.Empty(server.JobNames);
        Assert.Empty(await store.GetDefinitionsAsync(Ct)); // only workers publish definitions
        Assert.Empty(probe.Contexts);
        await host.StopAsync(Ct);
    }

    private static IHost BuildHost(Probe probe, Action<NovisBuilder> configure, Action<IServiceCollection>? services = null)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(probe);
        builder.Services.AddNovis(novis => configure(novis.UseInMemoryStore()));
        builder.Services.Configure<NovisSchedulerOptions>(o => o.PollInterval = FastPoll);
        builder.Services.Configure<NovisWorkerOptions>(o => o.PollInterval = FastPoll);
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> probe)
    {
        using CancellationTokenSource timeout = new(RealTimeout);
        while (true)
        {
            if (await probe() is { } value)
            {
                return value;
            }

            await Task.Delay(20, timeout.Token);
        }
    }
}
