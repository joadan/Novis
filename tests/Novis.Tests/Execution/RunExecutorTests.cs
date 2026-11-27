using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Novis.Execution;
using Novis.Jobs;
using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis.Tests.Execution;

public sealed class RunExecutorTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan RealTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(2); // well inside ProbeJob's 5 s timeout

    private readonly FakeTimeProvider _time = new(Start);
    private readonly InMemoryJobStore _store = new();
    private readonly InMemoryJobHistoryStore _history = new();
    private readonly Probe _probe = new();
    private readonly ServiceProvider _services;
    private readonly NovisWorkerOptions _options = new() { LeaseRenewalInterval = RenewalInterval };
    private readonly JobCatalog _catalog = new([JobRegistration.FromAttribute<ProbeJob>()]);
    private RunExecutor? _executor;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RunExecutorTests()
    {
        ServiceCollection services = new();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<ILoggerProvider, RunOutputLoggerProvider>();
        services.AddSingleton(_probe);
        services.AddScoped<ScopedDependency>();
        _services = services.BuildServiceProvider();
    }

    /// <summary>Created on first use, so a test can adjust <see cref="_options"/> first.</summary>
    private RunExecutor Executor => _executor ??= new RunExecutor(
        _catalog,
        _store,
        _history,
        _store.Events,
        _services.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(_options),
        _time,
        NullLogger<RunExecutor>.Instance);

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public async Task Successful_attempt_is_recorded_and_completes_the_run()
    {
        JobRun run = await ClaimAsync();

        await Executor.ExecuteAsync(run, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Succeeded, record.Outcome);
        Assert.Equal(Start, record.StartedAt);
        Assert.Equal("worker-1", record.WorkerId);
        Assert.False(record.WillRetry);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));

        JobContext context = Assert.Single(_probe.Contexts);
        Assert.Equal(run.Id, context.RunId);
        Assert.Equal("probe", context.JobName);
        Assert.Equal(1, context.Attempt);
        Assert.Equal(JobRunTrigger.Manual, context.Trigger);
        Assert.Equal(Start, context.ScheduledFor);
        Assert.Equal(1, _probe.ScopesDisposed);
    }

    [Fact]
    public async Task Failed_attempt_is_retried_with_backoff()
    {
        _probe.Behavior = static (_, _) => throw new InvalidOperationException("boom");
        JobRun run = await ClaimAsync();

        await Executor.ExecuteAsync(run, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Failed, record.Outcome);
        Assert.True(record.WillRetry);
        Assert.Equal(typeof(InvalidOperationException).FullName, record.Error?.Type);
        Assert.Equal("boom", record.Error?.Message);
        Assert.Contains("boom", record.Error?.Details, StringComparison.Ordinal);

        JobRun retried = Assert.Single(await _store.GetActiveRunsAsync(null, Ct));
        Assert.Equal(2, retried.Attempt);
        Assert.Equal(Start.AddSeconds(10), retried.DueAt);
    }

    [Fact]
    public async Task Failed_last_attempt_completes_the_run()
    {
        _probe.Behavior = static (_, _) => throw new InvalidOperationException("boom");
        JobRun run = await ClaimAsync(attempt: 2);

        await Executor.ExecuteAsync(run, Ct);

        Assert.False((await SingleRecordAsync()).WillRetry);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
    }

    [Fact]
    public async Task Run_cancelled_before_start_is_recorded_without_executing()
    {
        JobRun run = await ClaimAsync(cancelFirst: true);

        await Executor.ExecuteAsync(run, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Cancelled, record.Outcome);
        Assert.Null(record.StartedAt);
        Assert.Empty(_probe.Contexts);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
    }

    [Fact]
    public async Task Heartbeat_renews_the_lease_and_delivers_cancellation()
    {
        _probe.Behavior = Probe.WaitForCancellation;
        JobRun run = await ClaimAsync();
        Task execution = Executor.ExecuteAsync(run, Ct);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        _time.Advance(RenewalInterval);
        await WaitUntilAsync(async () => (await _store.GetActiveRunsAsync(null, Ct))[0].LeaseExpiresAt == Start + RenewalInterval + TimeSpan.FromSeconds(30));

        await _store.RequestCancellationAsync(run.Id, Ct);
        _time.Advance(RenewalInterval);
        await execution.WaitAsync(RealTimeout, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Cancelled, record.Outcome);
        Assert.False(record.WillRetry);
        Assert.Null(record.Error);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
    }

    [Fact]
    public async Task Timeout_cancels_the_job_and_retries()
    {
        _probe.Behavior = Probe.WaitForCancellation;
        JobRun run = await ClaimAsync();
        Task execution = Executor.ExecuteAsync(run, Ct);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        _time.Advance(TimeSpan.FromSeconds(5));
        await execution.WaitAsync(RealTimeout, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.TimedOut, record.Outcome);
        Assert.True(record.WillRetry);
        Assert.Equal("Novis.Timeout", record.Error?.Type);
        Assert.Equal(2, Assert.Single(await _store.GetActiveRunsAsync(null, Ct)).Attempt);
    }

    [Fact]
    public async Task Lost_lease_stops_the_job_and_discards_its_result()
    {
        _probe.Behavior = Probe.WaitForCancellation;
        JobRun run = await ClaimAsync();
        Task execution = Executor.ExecuteAsync(run, Ct);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        // The scheduler recovers the run as if the lease had expired.
        await _store.RetryAsync(run.Id, run.LeaseId!.Value, Start, JobRunOutcome.Abandoned, Ct);
        _time.Advance(RenewalInterval);
        await execution.WaitAsync(RealTimeout, Ct);

        Assert.Empty((await _history.QueryAsync(new JobHistoryQuery(), Ct)).Items);
        JobRun requeued = Assert.Single(await _store.GetActiveRunsAsync(null, Ct));
        Assert.Equal(JobRunStatus.Pending, requeued.Status);
        Assert.Equal(2, requeued.Attempt);
    }

    [Fact]
    public async Task Attempt_cut_off_by_shutdown_is_requeued()
    {
        _probe.Behavior = Probe.WaitForCancellation;
        JobRun run = await ClaimAsync(attempt: 2); // the last attempt, yet it's requeued
        using CancellationTokenSource abort = new();
        Task execution = Executor.ExecuteAsync(run, abort.Token);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        await abort.CancelAsync();
        await execution.WaitAsync(RealTimeout, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Cancelled, record.Outcome);
        Assert.True(record.WillRetry);
        JobRun requeued = Assert.Single(await _store.GetActiveRunsAsync(null, Ct));
        Assert.Equal(3, requeued.Attempt);
        Assert.Equal(Start, requeued.DueAt);
    }

    [Fact]
    public async Task Unknown_job_is_recorded_as_failed()
    {
        await _store.UpsertDefinitionsAsync([new JobDefinition { Name = "elsewhere" }], Ct);
        JobRun run = await ClaimAsync(jobName: "elsewhere");

        await Executor.ExecuteAsync(run, Ct);

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Failed, record.Outcome);
        Assert.Equal("Novis.JobNotRegistered", record.Error?.Type);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
    }

    // ---- Live output and event-driven cancellation ----------------------------------------

    [Fact]
    public async Task Job_log_entries_are_captured_as_run_output_from_information_up()
    {
        _probe.Behavior = (_, _) =>
        {
            ILogger logger = _probe.Logger!;
            logger.LogDebug("not captured");
            logger.LogInformation("Processed {Count} items", 3);
            logger.LogWarning("Running low");
            return Task.CompletedTask;
        };
        JobRun run = await ClaimAsync();

        await Executor.ExecuteAsync(run, Ct);

        IReadOnlyList<JobRunOutput> output = await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct);
        Assert.Equal(["Processed 3 items", "Running low"], output.Select(o => o.Message));
        Assert.Equal([LogLevel.Information, LogLevel.Warning], output.Select(o => o.Level));
        Assert.All(output, o =>
        {
            Assert.Equal(JobRunOutputKind.Log, o.Kind);
            Assert.Equal(typeof(ProbeJob).FullName, o.Category);
            Assert.Equal(1, o.Attempt);
        });
    }

    [Fact]
    public async Task Output_is_not_captured_when_disabled_or_outside_a_run()
    {
        _options.CaptureOutput = false;
        _probe.Behavior = (context, _) =>
        {
            _probe.Logger!.LogWarning("not captured");
            context.ReportProgress(50);
            return Task.CompletedTask;
        };
        JobRun run = await ClaimAsync();

        await Executor.ExecuteAsync(run, Ct);
        _probe.Logger!.LogWarning("outside any run");

        Assert.Empty(await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct));
    }

    [Fact]
    public async Task Lines_over_the_per_flush_limit_are_dropped_with_a_marker()
    {
        _options.MaxOutputLinesPerFlush = 3;
        _probe.Behavior = LogLines(5);
        JobRun run = await ClaimAsync();

        await Executor.ExecuteAsync(run, Ct);

        IReadOnlyList<JobRunOutput> output = await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct);
        Assert.Equal(["line 1", "line 2", "line 3", "2 log lines dropped (output limit: at most 3 per 1 s)."], output.Select(o => o.Message));
        Assert.Equal(LogLevel.Warning, output[^1].Level);
    }

    [Fact]
    public async Task Lines_over_the_per_run_limit_are_dropped_with_one_marker_at_the_end()
    {
        _options.MaxOutputLinesPerRun = 2;
        _probe.Behavior = async (context, cancellationToken) =>
        {
            await LogLines(3)(context, cancellationToken);
            await _probe.Gate.Task.WaitAsync(cancellationToken);
            await LogLines(3)(context, cancellationToken);
        };
        JobRun run = await ClaimAsync();
        Task execution = Executor.ExecuteAsync(run, Ct);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        _time.Advance(TimeSpan.FromSeconds(1)); // a flush in between must not add a marker yet
        await WaitUntilAsync(async () => (await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct)).Count == 2);
        _probe.Gate.SetResult();
        await execution.WaitAsync(RealTimeout, Ct);

        IReadOnlyList<JobRunOutput> output = await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct);
        Assert.Equal(["line 1", "line 2", "4 log lines dropped (output limit: at most 2 per run)."], output.Select(o => o.Message));
    }

    [Fact]
    public async Task Progress_is_coalesced_per_flush_and_the_latest_wins()
    {
        _probe.Behavior = async (context, cancellationToken) =>
        {
            context.ReportProgress(10, "starting");
            context.ReportProgress(20, "halfway there");
            await _probe.Gate.Task.WaitAsync(cancellationToken);
            context.ReportProgress(80);
            context.ReportProgress(null, "finishing");
        };
        JobRun run = await ClaimAsync();
        Task execution = Executor.ExecuteAsync(run, Ct);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(async () => (await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct)).Count == 1);
        _probe.Gate.SetResult();
        await execution.WaitAsync(RealTimeout, Ct);

        IReadOnlyList<JobRunOutput> output = await _store.Events.GetOutputAsync(run.Id, 0, 100, Ct);
        Assert.All(output, o => Assert.Equal(JobRunOutputKind.Progress, o.Kind));
        Assert.Equal([(20d, "halfway there"), (null, "finishing")], output.Select(o => (o.Percent, o.Message)));
    }

    [Fact]
    public void Progress_outside_0_to_100_is_rejected_and_a_bare_context_ignores_reports()
    {
        JobContext context = new() { JobName = "probe", RunId = Guid.NewGuid(), Queue = "default", ScheduledFor = Start };

        context.ReportProgress(42, "fine without a worker");
        Assert.Throws<ArgumentOutOfRangeException>(() => context.ReportProgress(101));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.ReportProgress(double.NaN));
    }

    [Fact]
    public async Task TryCancel_cancels_a_running_attempt_without_waiting_for_lease_renewal()
    {
        _probe.Behavior = Probe.WaitForCancellation;
        JobRun run = await ClaimAsync();
        Task execution = Executor.ExecuteAsync(run, Ct);
        await _probe.Started.Task.WaitAsync(RealTimeout, Ct);

        Assert.False(Executor.TryCancel(Guid.NewGuid()));
        Assert.True(Executor.TryCancel(run.Id));
        await execution.WaitAsync(RealTimeout, Ct); // no time advanced: no renewal happened

        JobRunRecord record = await SingleRecordAsync();
        Assert.Equal(JobRunOutcome.Cancelled, record.Outcome);
        Assert.False(record.WillRetry);
        Assert.False(Executor.TryCancel(run.Id));
    }

    private Func<JobContext, CancellationToken, Task> LogLines(int count) => (_, _) =>
    {
        for (int i = 1; i <= count; i++)
        {
            _probe.Logger!.LogInformation("line {Number}", i);
        }

        return Task.CompletedTask;
    };

    // ---- Helpers --------------------------------------------------------------------------

    private async Task<JobRun> ClaimAsync(int attempt = 1, bool cancelFirst = false, string jobName = "probe")
    {
        await _store.UpsertDefinitionsAsync(_catalog.Definitions, Ct);
        JobRun run = new()
        {
            Id = Guid.CreateVersion7(Start),
            JobName = jobName,
            Queue = JobDefinition.DefaultQueue,
            Trigger = JobRunTrigger.Manual,
            ScheduledFor = Start,
            EnqueuedAt = Start,
            DueAt = Start,
            Attempt = attempt,
        };
        Assert.Equal(EnqueueResult.Enqueued, await _store.TryEnqueueAsync(run, Ct));
        if (cancelFirst)
        {
            await _store.RequestCancellationAsync(run.Id, Ct);
        }

        return Assert.Single(await _store.ClaimAsync(
            new RunClaimRequest("worker-1", [JobDefinition.DefaultQueue], [jobName], 1, Start, TimeSpan.FromSeconds(30)), Ct));
    }

    private async Task<JobRunRecord> SingleRecordAsync() =>
        Assert.Single((await _history.QueryAsync(new JobHistoryQuery(), Ct)).Items);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using CancellationTokenSource timeout = new(RealTimeout);
        while (!await condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
