using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis.Tests.Storage;

public sealed class InMemoryJobStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private readonly InMemoryJobStore _store = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Definitions ----------------------------------------------------------------------

    [Fact]
    public async Task Upsert_creates_state_for_new_job()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);

        JobState state = Assert.Single(await _store.GetStatesAsync(Ct));
        Assert.Equal("a", state.JobName);
        Assert.False(state.IsPaused);
        Assert.Null(state.NextRunAt);
    }

    [Fact]
    public async Task Upsert_resets_next_run_when_schedule_changes_only()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await AdvanceAsync("a", null, Now);

        await _store.UpsertDefinitionsAsync([Recurring("a") with { Description = "changed" }], Ct);
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);

        await _store.UpsertDefinitionsAsync([Recurring("a") with { Cron = "0 0 * * * *" }], Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Delete_removes_definition_state_and_pending_runs_but_not_running_ones()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        await _store.TryEnqueueAsync(Run("a"), Ct);
        JobRun running = Assert.Single(await ClaimAsync());
        await _store.TryEnqueueAsync(Run("a"), Ct);

        Assert.True(await _store.DeleteDefinitionAsync("a", Ct));

        Assert.Empty(await _store.GetDefinitionsAsync(Ct));
        Assert.Empty(await _store.GetStatesAsync(Ct));
        Assert.Equal(running.Id, Assert.Single(await _store.GetActiveRunsAsync(null, Ct)).Id);
        Assert.False(await _store.DeleteDefinitionAsync("a", Ct));
    }

    // ---- Scheduling -----------------------------------------------------------------------

    [Fact]
    public async Task GetDue_returns_uncomputed_and_due_jobs_with_a_schedule()
    {
        await _store.UpsertDefinitionsAsync(
            [Recurring("new"), Recurring("due"), Recurring("later"), Recurring("paused"), Manual("manual")], Ct);
        await AdvanceAsync("due", null, Now);
        await AdvanceAsync("later", null, Now.AddMinutes(1));
        await _store.SetPausedAsync("paused", true, Ct);

        IReadOnlyList<JobState> due = await _store.GetDueAsync(Now, ["new", "due", "later", "paused", "manual"], 10, Ct);
        Assert.Equal(["due"], (await _store.GetDueAsync(Now, ["due", "later"], 10, Ct)).Select(s => s.JobName));

        Assert.Equal(["new", "due"], due.Select(s => s.JobName));
    }

    [Fact]
    public async Task Advance_is_a_compare_and_swap()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);

        Assert.Equal(ScheduleAdvanceResult.Advanced, await AdvanceAsync("a", null, Now));
        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("a", null, Now.AddMinutes(1)));
        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("missing", null, Now));
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Concurrent_schedulers_enqueue_an_occurrence_once()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        await AdvanceAsync("a", null, Now);

        ScheduleAdvanceResult[] results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(
            () => AdvanceAsync("a", Now, Now.AddMinutes(1), Run("a", scheduledFor: Now)), Ct)));

        Assert.Equal(1, results.Count(r => r == ScheduleAdvanceResult.Enqueued));
        Assert.Single(await _store.GetActiveRunsAsync("a", Ct));
        JobState state = await StateAsync("a");
        Assert.Equal(Now.AddMinutes(1), state.NextRunAt);
        Assert.Equal(Now, state.LastScheduledAt);
    }

    [Fact]
    public async Task Advance_skips_run_when_job_is_active_and_overlap_is_skip()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await _store.TryEnqueueAsync(Run("a"), Ct);
        await AdvanceAsync("a", null, Now);

        ScheduleAdvanceResult result = await AdvanceAsync("a", Now, Now.AddMinutes(1), Run("a"));

        Assert.Equal(ScheduleAdvanceResult.SkippedOverlap, result);
        Assert.Single(await _store.GetActiveRunsAsync("a", Ct));
        Assert.Equal(Now.AddMinutes(1), (await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Advance_conflicts_when_paused()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await _store.SetPausedAsync("a", true, Ct);

        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("a", null, Now));
    }

    [Fact]
    public async Task Resume_resets_next_run_but_repeated_resume_does_not()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await AdvanceAsync("a", null, Now);
        Assert.True(await _store.SetPausedAsync("a", false, Ct));
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);

        await _store.SetPausedAsync("a", true, Ct);
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);
        await _store.SetPausedAsync("a", false, Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);

        Assert.False(await _store.SetPausedAsync("missing", true, Ct));
    }

    // ---- Enqueue and claim ----------------------------------------------------------------

    [Fact]
    public async Task Enqueue_enforces_job_existence_and_overlap()
    {
        await _store.UpsertDefinitionsAsync([Recurring("skip"), Recurring("allow", OverlapPolicy.Allow)], Ct);

        Assert.Equal(EnqueueResult.JobNotFound, await _store.TryEnqueueAsync(Run("missing"), Ct));
        Assert.Equal(EnqueueResult.Enqueued, await _store.TryEnqueueAsync(Run("skip"), Ct));
        Assert.Equal(EnqueueResult.AlreadyActive, await _store.TryEnqueueAsync(Run("skip"), Ct));
        Assert.Equal(EnqueueResult.Enqueued, await _store.TryEnqueueAsync(Run("allow"), Ct));
        Assert.Equal(EnqueueResult.Enqueued, await _store.TryEnqueueAsync(Run("allow"), Ct));
    }

    [Fact]
    public async Task Enqueue_stores_runs_as_pending_without_lease()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await _store.TryEnqueueAsync(Run("a") with { Status = JobRunStatus.Running, LeaseId = Guid.NewGuid() }, Ct);

        JobRun stored = Assert.Single(await _store.GetActiveRunsAsync("a", Ct));
        Assert.Equal(JobRunStatus.Pending, stored.Status);
        Assert.Null(stored.LeaseId);
    }

    [Fact]
    public async Task Claim_takes_only_due_runs_of_requested_queues_and_jobs_oldest_first()
    {
        await _store.UpsertDefinitionsAsync(
            [Recurring("a", OverlapPolicy.Allow), Recurring("b", OverlapPolicy.Allow), Recurring("c", OverlapPolicy.Allow, queue: "other")], Ct);
        JobRun older = Run("a", dueAt: Now.AddSeconds(-10));
        JobRun newer = Run("a", dueAt: Now);
        await _store.TryEnqueueAsync(newer, Ct);
        await _store.TryEnqueueAsync(older, Ct);
        await _store.TryEnqueueAsync(Run("a", dueAt: Now.AddSeconds(1)), Ct); // not due
        await _store.TryEnqueueAsync(Run("b"), Ct);                              // job not offered
        await _store.TryEnqueueAsync(Run("c", queue: "other"), Ct);              // queue not offered

        IReadOnlyList<JobRun> claimed = await ClaimAsync(jobNames: ["a", "c"]);

        Assert.Equal([older.Id, newer.Id], claimed.Select(r => r.Id));
        Assert.All(claimed, r =>
        {
            Assert.Equal(JobRunStatus.Running, r.Status);
            Assert.Equal("worker-1", r.WorkerId);
            Assert.NotNull(r.LeaseId);
            Assert.Equal(Now + Lease, r.LeaseExpiresAt);
            Assert.Equal(Now, r.StartedAt);
        });
        Assert.Empty(await ClaimAsync(jobNames: ["a", "c"]));
    }

    [Fact]
    public async Task Claim_respects_max_count()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        for (int i = 0; i < 5; i++)
        {
            await _store.TryEnqueueAsync(Run("a"), Ct);
        }

        Assert.Equal(2, (await ClaimAsync(maxCount: 2)).Count);
        Assert.Equal(3, (await ClaimAsync(maxCount: 10)).Count);
    }

    [Fact]
    public async Task Concurrent_claims_never_return_a_run_twice()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        for (int i = 0; i < 200; i++)
        {
            await _store.TryEnqueueAsync(Run("a"), Ct);
        }

        IReadOnlyList<JobRun>[] batches = await Task.WhenAll(Enumerable.Range(0, 20).Select(w => Task.Run(
            () => ClaimAsync(workerId: $"worker-{w}", maxCount: 15), Ct)));

        List<Guid> ids = [.. batches.SelectMany(b => b).Select(r => r.Id)];
        Assert.Equal(200, ids.Count);
        Assert.Equal(200, ids.Distinct().Count());
    }

    // ---- Leases ---------------------------------------------------------------------------

    [Fact]
    public async Task Renew_extends_lease_and_reports_cancellation()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.Equal(LeaseStatus.Renewed, await _store.RenewLeaseAsync(run.Id, run.LeaseId!.Value, Now.AddMinutes(5), Ct));
        Assert.Equal(Now.AddMinutes(5), Assert.Single(await _store.GetActiveRunsAsync(null, Ct)).LeaseExpiresAt);

        Assert.True(await _store.RequestCancellationAsync(run.Id, Ct));
        Assert.Equal(LeaseStatus.CancellationRequested, await _store.RenewLeaseAsync(run.Id, run.LeaseId.Value, Now.AddMinutes(6), Ct));
    }

    [Fact]
    public async Task Operations_with_wrong_lease_are_rejected()
    {
        JobRun run = await EnqueueAndClaimAsync();
        Guid wrong = Guid.NewGuid();

        Assert.Equal(LeaseStatus.Lost, await _store.RenewLeaseAsync(run.Id, wrong, Now, Ct));
        Assert.False(await _store.CompleteAsync(run.Id, wrong, JobRunOutcome.Succeeded, Ct));
        Assert.False(await _store.RetryAsync(run.Id, wrong, Now, JobRunOutcome.Failed, Ct));
        Assert.Equal(LeaseStatus.Lost, await _store.RenewLeaseAsync(Guid.NewGuid(), wrong, Now, Ct));
    }

    [Fact]
    public async Task Complete_removes_the_run()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.True(await _store.CompleteAsync(run.Id, run.LeaseId!.Value, JobRunOutcome.Succeeded, Ct));
        Assert.Empty(await _store.GetActiveRunsAsync(null, Ct));
        Assert.False(await _store.CompleteAsync(run.Id, run.LeaseId.Value, JobRunOutcome.Succeeded, Ct));
    }

    [Fact]
    public async Task Retry_requeues_next_attempt_and_fences_out_old_lease()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.True(await _store.RetryAsync(run.Id, run.LeaseId!.Value, Now.AddMinutes(1), JobRunOutcome.Failed, Ct));

        JobRun pending = Assert.Single(await _store.GetActiveRunsAsync(null, Ct));
        Assert.Equal(JobRunStatus.Pending, pending.Status);
        Assert.Equal(2, pending.Attempt);
        Assert.Equal(Now.AddMinutes(1), pending.DueAt);
        Assert.Null(pending.LeaseId);
        Assert.Null(pending.WorkerId);
        Assert.Equal(LeaseStatus.Lost, await _store.RenewLeaseAsync(run.Id, run.LeaseId.Value, Now, Ct));

        Assert.Empty(await ClaimAsync());
        JobRun reclaimed = Assert.Single(await ClaimAsync(now: Now.AddMinutes(1)));
        Assert.NotEqual(run.LeaseId, reclaimed.LeaseId);
    }

    [Fact]
    public async Task Expired_leases_are_listed_and_recoverable_with_the_stale_lease()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.Empty(await _store.GetExpiredLeasesAsync(Now + Lease - TimeSpan.FromTicks(1), 10, Ct));
        JobRun expired = Assert.Single(await _store.GetExpiredLeasesAsync(Now + Lease, 10, Ct));
        Assert.Equal(run.LeaseId, expired.LeaseId);

        Assert.True(await _store.RetryAsync(expired.Id, expired.LeaseId!.Value, Now + Lease, JobRunOutcome.Abandoned, Ct));
        Assert.Equal(LeaseStatus.Lost, await _store.RenewLeaseAsync(run.Id, run.LeaseId!.Value, Now, Ct));
        Assert.Empty(await _store.GetExpiredLeasesAsync(Now.AddHours(1), 10, Ct));
    }

    [Fact]
    public async Task Cancellation_of_pending_run_is_claimed_with_the_flag()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        JobRun run = Run("a");
        await _store.TryEnqueueAsync(run, Ct);

        Assert.True(await _store.RequestCancellationAsync(run.Id, Ct));
        Assert.False(await _store.RequestCancellationAsync(Guid.NewGuid(), Ct));

        Assert.True(Assert.Single(await ClaimAsync()).CancellationRequested);
    }

    // ---- Servers --------------------------------------------------------------------------

    [Fact]
    public async Task Servers_are_upserted_removed_and_expired()
    {
        List<string> jobNames = ["a"];
        await _store.UpsertServerAsync(Server("s1", Now, jobNames), Ct);
        await _store.UpsertServerAsync(Server("s2", Now.AddMinutes(-5), []), Ct);
        await _store.UpsertServerAsync(Server("s3", Now, []), Ct);
        jobNames.Add("b");

        Assert.Equal(["a"], (await _store.GetServersAsync(Ct))[0].JobNames);

        await _store.RemoveServerAsync("s3", Ct);
        Assert.Equal(1, await _store.RemoveStaleServersAsync(Now.AddMinutes(-1), Ct));
        Assert.Equal("s1", Assert.Single(await _store.GetServersAsync(Ct)).Id);
    }

    // ---- Helpers --------------------------------------------------------------------------

    private static JobDefinition Recurring(string name, OverlapPolicy overlap = OverlapPolicy.Skip, string queue = JobDefinition.DefaultQueue) =>
        new() { Name = name, Cron = "0 */5 * * * *", Overlap = overlap, Queue = queue };

    private static JobDefinition Manual(string name) => new() { Name = name };

    private static JobRun Run(string jobName, DateTimeOffset? scheduledFor = null, DateTimeOffset? dueAt = null, string queue = JobDefinition.DefaultQueue) => new()
    {
        Id = Guid.CreateVersion7(),
        JobName = jobName,
        Queue = queue,
        ScheduledFor = scheduledFor ?? Now,
        EnqueuedAt = Now,
        DueAt = dueAt ?? Now,
    };

    private static JobServer Server(string id, DateTimeOffset heartbeat, IReadOnlyList<string> jobNames) => new()
    {
        Id = id,
        Roles = NovisRoles.All,
        JobNames = jobNames,
        StartedAt = heartbeat,
        LastHeartbeatAt = heartbeat,
    };

    private Task<ScheduleAdvanceResult> AdvanceAsync(string job, DateTimeOffset? expected, DateTimeOffset? next, JobRun? run = null) =>
        _store.TryAdvanceAsync(new ScheduleAdvance(job, expected, next, run), Ct);

    private Task<IReadOnlyList<JobRun>> ClaimAsync(
        string workerId = "worker-1",
        IReadOnlyList<string>? jobNames = null,
        int maxCount = 10,
        DateTimeOffset? now = null) =>
        _store.ClaimAsync(
            new RunClaimRequest(workerId, [JobDefinition.DefaultQueue], jobNames ?? ["a"], maxCount, now ?? Now, Lease),
            Ct);

    private async Task<JobRun> EnqueueAndClaimAsync()
    {
        await _store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await _store.TryEnqueueAsync(Run("a"), Ct);
        return Assert.Single(await ClaimAsync());
    }

    private async Task<JobState> StateAsync(string job) =>
        Assert.Single(await _store.GetStatesAsync(Ct), s => s.JobName == job);
}
