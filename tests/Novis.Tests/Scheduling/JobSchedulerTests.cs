using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Novis.Scheduling;
using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis.Tests.Scheduling;

public sealed class JobSchedulerTests
{
    private const string Every5Minutes = "0 */5 * * * *";
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 10, 1, 30, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly InMemoryJobStore _store;
    private readonly InMemoryJobHistoryStore _history = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public JobSchedulerTests() => _store = new InMemoryJobStore(_time);

    // ---- Scheduling -----------------------------------------------------------------------

    [Fact]
    public async Task First_poll_computes_next_occurrence_without_a_run()
    {
        await AddJobsAsync(Job("a"));

        await CreateScheduler().TickAsync(Ct);

        Assert.Equal(At(10, 5), (await StateAsync("a")).NextRunAt);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
    }

    [Fact]
    public async Task Due_occurrence_gets_a_run_and_the_schedule_moves_on()
    {
        await AddJobsAsync(Job("a") with { Queue = "mail" });
        JobScheduler scheduler = CreateScheduler();
        await scheduler.TickAsync(Ct);

        _time.SetUtcNow(At(10, 5).AddMilliseconds(200));
        await HeartbeatAsync("a");
        await scheduler.TickAsync(Ct);

        JobRun run = Assert.Single(await _store.GetActiveRunsAsync("a", Ct));
        Assert.Equal(JobRunTrigger.Schedule, run.Trigger);
        Assert.Equal(At(10, 5), run.ScheduledFor);
        Assert.Equal(At(10, 5), run.DueAt);
        Assert.Equal(_time.GetUtcNow(), run.EnqueuedAt);
        Assert.Equal("mail", run.Queue);
        JobState state = await StateAsync("a");
        Assert.Equal(At(10, 10), state.NextRunAt);
        Assert.Equal(At(10, 5), state.LastScheduledAt);
    }

    [Fact]
    public async Task Late_occurrences_within_the_threshold_are_coalesced_into_one_run()
    {
        await AddJobsAsync(Job("a", "*/10 * * * * *") with { Overlap = OverlapPolicy.Allow });
        JobScheduler scheduler = CreateScheduler();
        await scheduler.TickAsync(Ct); // next: 10:01:40

        _time.SetUtcNow(At(10, 2, 5)); // 25 s late; 10:01:50 and 10:02:00 also passed
        await HeartbeatAsync("a");
        await scheduler.TickAsync(Ct);

        Assert.Equal(At(10, 1, 40), Assert.Single(await _store.GetActiveRunsAsync("a", Ct)).ScheduledFor);
        Assert.Equal(At(10, 2, 10), (await StateAsync("a")).NextRunAt);
    }

    [Theory]
    [InlineData(MisfirePolicy.RunOnce, true)]
    [InlineData(MisfirePolicy.Skip, false)]
    public async Task Missed_occurrence_follows_the_misfire_policy(MisfirePolicy misfire, bool runs)
    {
        await AddJobsAsync(Job("a") with { Misfire = misfire });
        JobScheduler scheduler = CreateScheduler();
        await scheduler.TickAsync(Ct); // next: 10:05

        _time.SetUtcNow(At(10, 20, 30)); // past the 1-minute threshold
        await HeartbeatAsync("a");
        await scheduler.TickAsync(Ct);

        IReadOnlyList<JobRun> active = await _store.GetActiveRunsAsync("a", Ct);
        Assert.Equal(runs ? 1 : 0, active.Count);
        if (runs)
        {
            Assert.Equal(At(10, 5), active[0].ScheduledFor);
        }

        Assert.Equal(At(10, 25), (await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Occurrence_is_skipped_while_a_run_is_active_and_overlap_is_skip()
    {
        await AddJobsAsync(Job("a"));
        JobScheduler scheduler = CreateScheduler();
        await scheduler.TickAsync(Ct);
        await RunUntilAsync(scheduler, At(10, 5));

        await RunUntilAsync(scheduler, At(10, 10)); // the 10:05 run is still pending

        Assert.Equal(At(10, 5), Assert.Single(await _store.GetActiveRunsAsync("a", Ct)).ScheduledFor);
        Assert.Equal(At(10, 15), (await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Jobs_without_a_live_worker_are_not_scheduled()
    {
        await _store.UpsertDefinitionsAsync([Job("a")], Ct);
        await _store.UpsertServerAsync(Server(Start.AddMinutes(-2), NovisRoles.All, "a"), Ct);               // stale
        await _store.UpsertServerAsync(Server(Start, NovisRoles.Scheduler | NovisRoles.Dashboard, "a") with { Id = "dash" }, Ct); // no worker role

        await CreateScheduler().TickAsync(Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);

        await HeartbeatAsync("a");
        await CreateScheduler().TickAsync(Ct);
        Assert.Equal(At(10, 5), (await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Manual_only_jobs_are_never_scheduled()
    {
        await AddJobsAsync(new JobDefinition { Name = "manual" });

        await CreateScheduler().TickAsync(Ct);

        Assert.Null((await StateAsync("manual")).NextRunAt);
    }

    [Fact]
    public async Task Cron_is_evaluated_in_the_job_time_zone_across_daylight_saving()
    {
        await AddJobsAsync(Job("a", "0 0 9 * * *") with { TimeZoneId = "Europe/Stockholm" });
        JobScheduler scheduler = CreateScheduler();

        _time.SetUtcNow(new DateTimeOffset(2026, 11, 28, 7, 0, 0, TimeSpan.Zero));
        await HeartbeatAsync("a");
        await scheduler.TickAsync(Ct);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero), (await StateAsync("a")).NextRunAt); // CET, UTC+1

        await _store.SetPausedAsync("a", true, Ct);
        await _store.SetPausedAsync("a", false, Ct);
        _time.SetUtcNow(new DateTimeOffset(2027, 3, 27, 12, 0, 0, TimeSpan.Zero));
        await HeartbeatAsync("a");
        await scheduler.TickAsync(Ct);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 7, 0, 0, TimeSpan.Zero), (await StateAsync("a")).NextRunAt); // CEST, UTC+2
    }

    [Fact]
    public async Task Invalid_schedules_are_skipped_without_blocking_other_jobs()
    {
        await AddJobsAsync(Job("bad-cron", "not a cron"), Job("bad-zone") with { TimeZoneId = "Nowhere/Special" }, Job("good"));

        await CreateScheduler().TickAsync(Ct);

        Assert.Null((await StateAsync("bad-cron")).NextRunAt);
        Assert.Null((await StateAsync("bad-zone")).NextRunAt);
        Assert.Equal(At(10, 5), (await StateAsync("good")).NextRunAt);
    }

    [Fact]
    public async Task Two_schedulers_create_one_run_per_occurrence()
    {
        await AddJobsAsync(Job("a") with { Overlap = OverlapPolicy.Allow });
        JobScheduler first = CreateScheduler();
        JobScheduler second = CreateScheduler();
        await first.TickAsync(Ct);

        _time.SetUtcNow(At(10, 5));
        await HeartbeatAsync("a");
        await Task.WhenAll(first.TickAsync(Ct), second.TickAsync(Ct));

        Assert.Single(await _store.GetActiveRunsAsync("a", Ct));
    }

    [Fact]
    public async Task Tick_reports_more_work_when_a_batch_is_full()
    {
        await AddJobsAsync(Job("a"), Job("b"), Job("c"));
        JobScheduler scheduler = CreateScheduler(o => o.BatchSize = 2);

        Assert.True(await scheduler.TickAsync(Ct));
        Assert.False(await scheduler.TickAsync(Ct));
        Assert.All(await _store.GetStatesAsync(Ct), s => Assert.NotNull(s.NextRunAt));
    }

    // ---- Expired leases -------------------------------------------------------------------

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    public async Task Expired_lease_is_recorded_as_abandoned_and_retried_with_backoff(int attempt, int expectedDelaySeconds)
    {
        JobRun claimed = await ClaimExpiredAsync(attempt);

        await CreateScheduler().TickAsync(Ct);

        JobRunRecord record = Assert.Single((await _history.QueryAsync(new JobHistoryQuery(), Ct)).Items);
        Assert.Equal(JobRunOutcome.Abandoned, record.Outcome);
        Assert.Equal(attempt, record.Attempt);
        Assert.True(record.WillRetry);
        Assert.Equal("worker-1", record.WorkerId);
        Assert.Equal("Novis.LeaseExpired", record.Error?.Type);

        JobRun retried = Assert.Single(await _store.GetActiveRunsAsync("a", Ct));
        Assert.Equal(claimed.Id, retried.Id);
        Assert.Equal(JobRunStatus.Pending, retried.Status);
        Assert.Equal(attempt + 1, retried.Attempt);
        Assert.Equal(_time.GetUtcNow().AddSeconds(expectedDelaySeconds), retried.DueAt);
    }

    [Fact]
    public async Task Expired_lease_on_last_attempt_completes_the_run()
    {
        await ClaimExpiredAsync(attempt: 3);

        await CreateScheduler().TickAsync(Ct);

        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
        Assert.False(Assert.Single((await _history.QueryAsync(new JobHistoryQuery(), Ct)).Items).WillRetry);
    }

    [Fact]
    public async Task Expired_lease_of_cancelled_or_deleted_job_is_not_retried()
    {
        JobRun cancelled = await ClaimExpiredAsync(attempt: 1);
        await _store.RequestCancellationAsync(cancelled.Id, Ct);

        await CreateScheduler().TickAsync(Ct);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));

        JobRun orphan = await ClaimExpiredAsync(attempt: 1);
        await _store.DeleteDefinitionAsync("a", Ct);

        await CreateScheduler().TickAsync(Ct);
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
        Assert.Contains((await _history.QueryAsync(new JobHistoryQuery(), Ct)).Items, r => r.RunId == orphan.Id && !r.WillRetry);
    }

    // ---- Housekeeping ---------------------------------------------------------------------

    [Fact]
    public async Task Housekeeping_removes_stale_servers_and_old_history_once_per_interval()
    {
        JobScheduler scheduler = CreateScheduler();
        await _store.UpsertServerAsync(Server(Start.AddMinutes(-2), NovisRoles.All) with { Id = "gone" }, Ct);
        await _history.RecordAsync(Record(Start.AddDays(-31)), Ct);
        await _history.RecordAsync(Record(Start.AddDays(-1)), Ct);

        await scheduler.TickAsync(Ct);

        Assert.Empty(await _store.GetServersAsync(Ct));
        Assert.Single((await _history.QueryAsync(new JobHistoryQuery(), Ct)).Items);

        await _store.UpsertServerAsync(Server(Start.AddMinutes(-2), NovisRoles.All) with { Id = "gone" }, Ct);
        _time.Advance(TimeSpan.FromMinutes(4));
        await scheduler.TickAsync(Ct);
        Assert.Single(await _store.GetServersAsync(Ct));

        _time.Advance(TimeSpan.FromMinutes(1));
        await scheduler.TickAsync(Ct);
        Assert.Empty(await _store.GetServersAsync(Ct));
    }

    [Fact]
    public async Task Housekeeping_purges_events_and_output_past_their_retention()
    {
        await AddJobsAsync(Job("a"));                         // events at Start
        Guid run = Guid.NewGuid();
        await _store.Events.AppendOutputAsync(run, [Output(run, Start)], Ct);
        _time.Advance(TimeSpan.FromHours(2));
        await _store.Events.AppendOutputAsync(run, [Output(run, _time.GetUtcNow())], Ct);
        await _store.UpsertDefinitionsAsync([Job("b")], Ct);   // an event at Start + 2 h

        await CreateScheduler(o => o.OutputRetention = TimeSpan.FromHours(1)).TickAsync(Ct);

        Assert.All(await _store.Events.ReadAfterAsync(0, 100, Ct), e => Assert.True(e.Timestamp > Start));
        Assert.Single(await _store.Events.GetOutputAsync(run, 0, 100, Ct));
    }

    private static JobRunOutput Output(Guid runId, DateTimeOffset at) =>
        new() { RunId = runId, Attempt = 1, Timestamp = at, Kind = JobRunOutputKind.Log, Message = "line" };

    [Fact]
    public void Invalid_options_are_rejected()
    {
        Assert.Throws<OptionsValidationException>(() => CreateScheduler(o => o.PollInterval = TimeSpan.Zero));
        Assert.Throws<OptionsValidationException>(() => CreateScheduler(o => o.BatchSize = 0));
        Assert.Throws<OptionsValidationException>(() => CreateScheduler(o => o.HistoryRetention = TimeSpan.FromDays(-1)));
        Assert.Throws<OptionsValidationException>(() => CreateScheduler(o => o.MisfireThreshold = TimeSpan.FromSeconds(-1)));
    }

    // ---- Helpers --------------------------------------------------------------------------

    private JobScheduler CreateScheduler(Action<NovisSchedulerOptions>? configure = null)
    {
        NovisSchedulerOptions options = new();
        configure?.Invoke(options);
        return new JobScheduler(_store, _history, _store.Events, Options.Create(options), _time, NullLogger<JobScheduler>.Instance);
    }

    private static DateTimeOffset At(int hour, int minute, int second = 0) => new(2026, 11, 27, hour, minute, second, TimeSpan.Zero);

    private static JobDefinition Job(string name, string cron = Every5Minutes) => new()
    {
        Name = name,
        Cron = cron,
        Retry = new JobRetryPolicy(MaxAttempts: 3, TimeSpan.FromSeconds(10), BackoffMultiplier: 2, MaxDelay: TimeSpan.FromMinutes(1)),
    };

    private static JobServer Server(DateTimeOffset heartbeat, NovisRoles roles, params string[] jobNames) => new()
    {
        Id = "server-1",
        Roles = roles,
        JobNames = jobNames,
        StartedAt = heartbeat,
        LastHeartbeatAt = heartbeat,
    };

    private static JobRunRecord Record(DateTimeOffset completedAt) => new()
    {
        RunId = Guid.NewGuid(),
        Attempt = 1,
        JobName = "a",
        Queue = JobDefinition.DefaultQueue,
        ScheduledFor = completedAt,
        CompletedAt = completedAt,
        Outcome = JobRunOutcome.Succeeded,
    };

    /// <summary>Stores the definitions and registers a live worker that has them.</summary>
    private async Task AddJobsAsync(params JobDefinition[] definitions)
    {
        await _store.UpsertDefinitionsAsync(definitions, Ct);
        await HeartbeatAsync([.. definitions.Select(d => d.Name)]);
    }

    private Task HeartbeatAsync(params string[] jobNames) =>
        _store.UpsertServerAsync(Server(_time.GetUtcNow(), NovisRoles.All, jobNames), Ct);

    private async Task RunUntilAsync(JobScheduler scheduler, DateTimeOffset at)
    {
        _time.SetUtcNow(at);
        JobServer server = Assert.Single(await _store.GetServersAsync(Ct));
        await _store.UpsertServerAsync(server with { LastHeartbeatAt = at }, Ct);
        await scheduler.TickAsync(Ct);
    }

    private async Task<JobState> StateAsync(string job) =>
        Assert.Single(await _store.GetStatesAsync(Ct), s => s.JobName == job);

    /// <summary>Enqueues a run of job "a" at the given attempt, claims it, and lets the lease expire.</summary>
    private async Task<JobRun> ClaimExpiredAsync(int attempt)
    {
        await AddJobsAsync(Job("a"));
        DateTimeOffset now = _time.GetUtcNow();
        await _store.TryEnqueueAsync(
            new JobRun
            {
                Id = Guid.CreateVersion7(now),
                JobName = "a",
                Queue = JobDefinition.DefaultQueue,
                Trigger = JobRunTrigger.Manual,
                ScheduledFor = now,
                EnqueuedAt = now,
                DueAt = now,
                Attempt = attempt,
            },
            Ct);
        JobRun claimed = Assert.Single(await _store.ClaimAsync(
            new RunClaimRequest("worker-1", [JobDefinition.DefaultQueue], ["a"], 1, now, TimeSpan.FromSeconds(30)), Ct));
        _time.Advance(TimeSpan.FromSeconds(31));
        return claimed;
    }
}
