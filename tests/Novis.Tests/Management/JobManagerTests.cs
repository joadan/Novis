using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Novis.Jobs;
using Novis.Management;
using Novis.Storage.InMemory;

namespace Novis.Tests.Management;

/// <summary>The rest of the manager and monitor, and configuration overrides.</summary>
public sealed class JobManagerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly InMemoryJobStore _store;
    private readonly JobManager _manager;
    private readonly JobMonitor _monitor;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public JobManagerTests()
    {
        _store = new InMemoryJobStore(_time);
        IOptions<NovisSchedulerOptions> options = Options.Create(new NovisSchedulerOptions());
        _manager = new JobManager(_store, options, _time);
        _monitor = new JobMonitor(_store, new InMemoryJobHistoryStore(), options, _time);
    }

    [Fact]
    public async Task Trigger_enqueues_a_manual_run_only_when_a_live_worker_has_the_job()
    {
        await _store.UpsertDefinitionsAsync([new JobDefinition { Name = "a", Queue = "reports" }], Ct);
        Assert.Equal(EnqueueResult.JobNotFound, (await _manager.TriggerAsync("missing", Ct)).Result);
        Assert.Equal(EnqueueResult.NoWorker, (await _manager.TriggerAsync("a", Ct)).Result);
        Assert.True((await _monitor.GetJobAsync("a", Ct))!.IsOrphaned);

        await _store.UpsertServerAsync(new JobServer { Id = "w", Roles = NovisRoles.Worker, JobNames = ["a"], StartedAt = Start, LastHeartbeatAt = Start }, Ct);
        TriggerResult triggered = await _manager.TriggerAsync("a", Ct);

        Assert.Equal(EnqueueResult.Enqueued, triggered.Result);
        JobRun run = Assert.Single(await _monitor.GetActiveRunsAsync("a", Ct));
        Assert.Equal((triggered.RunId, JobRunTrigger.Manual, "reports", Start), (run.Id, run.Trigger, run.Queue, run.DueAt));
        Assert.False((await _monitor.GetJobAsync("a", Ct))!.IsOrphaned);
        Assert.Equal(EnqueueResult.AlreadyActive, (await _manager.TriggerAsync("a", Ct)).Result);

        _time.Advance(TimeSpan.FromMinutes(2)); // the worker's heartbeat goes stale
        Assert.Empty(await _monitor.GetServersAsync(Ct));
        Assert.Equal(EnqueueResult.NoWorker, (await _manager.TriggerAsync("a", Ct)).Result);
    }

    [Fact]
    public async Task Pause_resume_cancel_and_remove_go_to_the_store()
    {
        await _store.UpsertDefinitionsAsync([new JobDefinition { Name = "a", Cron = "0 * * * * *" }], Ct);
        await _store.UpsertServerAsync(new JobServer { Id = "w", Roles = NovisRoles.Worker, JobNames = ["a"], StartedAt = Start, LastHeartbeatAt = Start }, Ct);

        Assert.True(await _manager.PauseAsync("a", Ct));
        Assert.True((await _monitor.GetJobAsync("a", Ct))!.State.IsPaused);
        Assert.True(await _manager.ResumeAsync("a", Ct));
        Assert.False(await _manager.PauseAsync("missing", Ct));

        Guid runId = (await _manager.TriggerAsync("a", Ct)).RunId!.Value;
        Assert.True(await _manager.CancelRunAsync(runId, Ct));
        Assert.True(Assert.Single(await _monitor.GetActiveRunsAsync(null, Ct)).CancellationRequested);

        Assert.True(await _manager.RemoveJobAsync("a", Ct));
        Assert.Empty(await _monitor.GetJobsAsync(Ct));
    }

    [Fact]
    public void Configuration_overrides_any_attribute_key_and_rejects_invalid_values()
    {
        IConfiguration configuration = Configuration(
            ("Novis:Jobs:WeekdayReportJob:Queue", "nightly"),
            ("Novis:Jobs:WeekdayReportJob:Overlap", "skip"),
            ("Novis:Jobs:WeekdayReportJob:MaxAttempts", "6"),
            ("Novis:Jobs:WeekdayReportJob:TimeoutSeconds", "0"),
            ("Novis:Jobs:probe:Cron", "0 0 * * * *")); // gives a [Job] a schedule

        JobCatalog catalog = new([JobRegistration.FromAttribute<WeekdayReportJob>(), JobRegistration.FromAttribute<ProbeJob>()], configuration);
        JobDefinition report = catalog.Definitions.Single(d => d.Name == "WeekdayReportJob");

        Assert.Equal(("nightly", OverlapPolicy.Skip, 6, (TimeSpan?)null), (report.Queue, report.Overlap, report.Retry.MaxAttempts, report.Timeout));
        Assert.Equal(TimeSpan.FromSeconds(10), report.Retry.InitialDelay);
        Assert.Equal("0 0 * * * *", catalog.Definitions.Single(d => d.Name == "probe").Cron);

        Assert.Throws<InvalidOperationException>(() => Catalog(("Novis:Jobs:WeekdayReportJob:Cron", "0 0 9 * *")));
        Assert.Throws<InvalidOperationException>(() => Catalog(("Novis:Jobs:WeekdayReportJob:TimeZone", "Nowhere")));
        Assert.Throws<InvalidOperationException>(() => Catalog(("Novis:Jobs:WeekdayReportJob:Misfire", "sometimes")));
        Assert.Throws<InvalidOperationException>(() => Catalog(("Novis:Jobs:WeekdayReportJob:MaxAttempts", "0")));
        Assert.Throws<InvalidOperationException>(() => Catalog(("Novis:Jobs:WeekdayReportJob:TimeoutSeconds", "soon")));
    }

    private static JobCatalog Catalog(params (string Key, string Value)[] values) =>
        new([JobRegistration.FromAttribute<WeekdayReportJob>()], Configuration(values));

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();
}
