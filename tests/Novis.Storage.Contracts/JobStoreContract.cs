namespace Novis.Storage.Contracts;

/// <summary>The behaviour every <see cref="IJobStore"/> must have.</summary>
public abstract class JobStoreContract : StoreContract
{
    // ---- Definitions ----------------------------------------------------------------------

    [Fact]
    public async Task Upsert_creates_state_for_new_job()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);

        JobState state = Assert.Single(await Store.GetStatesAsync(Ct));
        Assert.Equal("a", state.JobName);
        Assert.False(state.IsPaused);
        Assert.Null(state.NextRunAt);
        Assert.Null(state.LastScheduledAt);
        Assert.Null(state.ScheduleOverride);
    }

    [Fact]
    public async Task Definitions_round_trip_every_field_and_come_back_by_name()
    {
        JobDefinition full = new()
        {
            Name = "full",
            Cron = "0 30 6 * * 1-5",
            TimeZoneId = "Europe/Stockholm",
            Queue = "mail",
            Description = "Sends the report. Åäö and emoji 📬 survive.",
            Overlap = OverlapPolicy.Allow,
            Misfire = MisfirePolicy.Skip,
            Retry = new JobRetryPolicy(5, TimeSpan.FromSeconds(30), 2.5, TimeSpan.FromHours(30)),
            Timeout = TimeSpan.FromDays(2),
            JobType = "Samples.FullJob",
        };

        await Store.UpsertDefinitionsAsync([Manual("b"), full, Manual("B")], Ct);

        IReadOnlyList<JobDefinition> definitions = await Store.GetDefinitionsAsync(Ct);
        Assert.Equal(["B", "b", "full"], definitions.Select(d => d.Name));
        Assert.Equal(full, definitions[2]);
        Assert.Equal(Manual("b"), definitions[1]);
    }

    [Fact]
    public async Task Upsert_resets_next_run_when_schedule_changes_only()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await AdvanceAsync("a", null, Now);

        await Store.UpsertDefinitionsAsync([Recurring("a") with { Description = "changed" }], Ct);
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);
        Assert.Equal("changed", Assert.Single(await Store.GetDefinitionsAsync(Ct)).Description);

        await Store.UpsertDefinitionsAsync([Recurring("a") with { Cron = "0 0 * * * *" }], Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);

        await AdvanceAsync("a", null, Now);
        await Store.UpsertDefinitionsAsync([Recurring("a") with { Cron = "0 0 * * * *", TimeZoneId = "Asia/Tokyo" }], Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Upsert_leaves_other_definitions_alone()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a"), Recurring("b")], Ct);
        await AdvanceAsync("b", null, Now);

        await Store.UpsertDefinitionsAsync([Recurring("a") with { Description = "only a" }], Ct);

        Assert.Equal(2, (await Store.GetDefinitionsAsync(Ct)).Count);
        Assert.Equal(Now, (await StateAsync("b")).NextRunAt);
    }

    [Fact]
    public async Task Concurrent_upserts_of_the_same_jobs_all_succeed()
    {
        // Workers starting together publish the same definitions at once.
        JobDefinition[] definitions = [.. Enumerable.Range(0, 5).Select(i => Recurring($"job-{i}"))];

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () => Store.UpsertDefinitionsAsync([.. definitions.Reverse()], Ct), Ct)));

        Assert.Equal(definitions.Select(d => d.Name), (await Store.GetDefinitionsAsync(Ct)).Select(d => d.Name));
        Assert.Equal(5, (await Store.GetStatesAsync(Ct)).Count);
    }

    [Fact]
    public async Task Delete_removes_definition_state_and_pending_runs_but_not_running_ones()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        await Store.TryEnqueueAsync(Run("a"), Ct);
        JobRun running = Assert.Single(await ClaimAsync());
        await Store.TryEnqueueAsync(Run("a"), Ct);

        Assert.True(await Store.DeleteDefinitionAsync("a", Ct));

        Assert.Empty(await Store.GetDefinitionsAsync(Ct));
        Assert.Empty(await Store.GetStatesAsync(Ct));
        Assert.Equal(running.Id, Assert.Single(await Store.GetActiveRunsAsync(null, Ct)).Id);
        Assert.False(await Store.DeleteDefinitionAsync("a", Ct));

        // The running run finishes normally.
        Assert.True(await Store.CompleteAsync(running.Id, running.LeaseId!.Value, JobRunOutcome.Succeeded, Ct));
        Assert.Empty(await Store.GetActiveRunsAsync(null, Ct));
    }

    // ---- Scheduling -----------------------------------------------------------------------

    [Fact]
    public async Task GetDue_returns_uncomputed_and_due_jobs_with_a_schedule()
    {
        await Store.UpsertDefinitionsAsync(
            [Recurring("new"), Recurring("due"), Recurring("later"), Recurring("paused"), Manual("manual")], Ct);
        await AdvanceAsync("due", null, Now);
        await AdvanceAsync("later", null, Now.AddMinutes(1));
        await Store.SetPausedAsync("paused", true, Ct);

        IReadOnlyList<JobState> due = await Store.GetDueAsync(Now, ["new", "due", "later", "paused", "manual"], 10, Ct);
        Assert.Equal(["due"], (await Store.GetDueAsync(Now, ["due", "later"], 10, Ct)).Select(s => s.JobName));

        Assert.Equal(["new", "due"], due.Select(s => s.JobName));
    }

    [Fact]
    public async Task GetDue_returns_earliest_first_up_to_max_count()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a"), Recurring("b"), Recurring("c")], Ct);
        await AdvanceAsync("a", null, Now.AddMinutes(-1));
        await AdvanceAsync("b", null, Now.AddMinutes(-3));
        await AdvanceAsync("c", null, Now.AddMinutes(-2));

        Assert.Equal(["b", "c"], (await Store.GetDueAsync(Now, ["a", "b", "c"], 2, Ct)).Select(s => s.JobName));
        Assert.Empty(await Store.GetDueAsync(Now, [], 2, Ct));
    }

    [Fact]
    public async Task Advance_is_a_compare_and_swap()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);

        Assert.Equal(ScheduleAdvanceResult.Advanced, await AdvanceAsync("a", null, Now));
        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("a", null, Now.AddMinutes(1)));
        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("a", Now.AddTicks(10), Now.AddMinutes(1)));
        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("missing", null, Now));
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);

        Assert.Equal(ScheduleAdvanceResult.Advanced, await AdvanceAsync("a", Now, null));
        Assert.Null((await StateAsync("a")).NextRunAt);
    }

    [Fact]
    public async Task Advance_compares_instants_not_offsets()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await AdvanceAsync("a", null, Now);

        DateTimeOffset sameInstant = Now.ToOffset(TimeSpan.FromHours(2));
        Assert.Equal(ScheduleAdvanceResult.Advanced, await AdvanceAsync("a", sameInstant, Now.AddMinutes(5)));
    }

    [Fact]
    public async Task Advance_rejects_a_run_of_another_job()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => AdvanceAsync("a", null, Now, Run("b")));
    }

    [Fact]
    public async Task Advance_with_a_run_enqueues_it_and_records_the_occurrence()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await AdvanceAsync("a", null, Now);
        JobRun run = Run("a", scheduledFor: Now) with { Trigger = JobRunTrigger.Schedule };

        Assert.Equal(ScheduleAdvanceResult.Enqueued, await AdvanceAsync("a", Now, Now.AddMinutes(5), run));

        Assert.Equal(run, Assert.Single(await Store.GetActiveRunsAsync("a", Ct)));
        JobState state = await StateAsync("a");
        Assert.Equal((Now.AddMinutes(5), Now), (state.NextRunAt, state.LastScheduledAt));
    }

    [Fact]
    public async Task Concurrent_schedulers_enqueue_an_occurrence_once()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        await AdvanceAsync("a", null, Now);

        ScheduleAdvanceResult[] results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(
            () => AdvanceAsync("a", Now, Now.AddMinutes(1), Run("a", scheduledFor: Now)), Ct)));

        Assert.Equal(1, results.Count(r => r == ScheduleAdvanceResult.Enqueued));
        Assert.Equal(15, results.Count(r => r == ScheduleAdvanceResult.Conflict));
        Assert.Single(await Store.GetActiveRunsAsync("a", Ct));
        JobState state = await StateAsync("a");
        Assert.Equal(Now.AddMinutes(1), state.NextRunAt);
        Assert.Equal(Now, state.LastScheduledAt);
    }

    [Fact]
    public async Task Advance_skips_run_when_job_is_active_and_overlap_is_skip()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await Store.TryEnqueueAsync(Run("a"), Ct);
        await AdvanceAsync("a", null, Now);

        ScheduleAdvanceResult result = await AdvanceAsync("a", Now, Now.AddMinutes(1), Run("a", scheduledFor: Now));

        Assert.Equal(ScheduleAdvanceResult.SkippedOverlap, result);
        Assert.Single(await Store.GetActiveRunsAsync("a", Ct));
        JobState state = await StateAsync("a");
        Assert.Equal((Now.AddMinutes(1), Now), (state.NextRunAt, state.LastScheduledAt));
    }

    [Fact]
    public async Task Advance_conflicts_when_paused()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await Store.SetPausedAsync("a", true, Ct);

        Assert.Equal(ScheduleAdvanceResult.Conflict, await AdvanceAsync("a", null, Now));
    }

    [Fact]
    public async Task Resume_resets_next_run_but_repeated_resume_does_not()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await AdvanceAsync("a", null, Now);
        Assert.True(await Store.SetPausedAsync("a", false, Ct));
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);

        await Store.SetPausedAsync("a", true, Ct);
        Assert.True((await StateAsync("a")).IsPaused);
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);
        await Store.SetPausedAsync("a", false, Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);

        Assert.False(await Store.SetPausedAsync("missing", true, Ct));
    }

    [Fact]
    public async Task Schedule_override_is_kept_apart_from_the_definition_and_resets_next_run()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a") with { TimeZoneId = "Europe/Stockholm" }], Ct);
        await AdvanceAsync("a", null, Now);
        JobScheduleOverride cronOnly = new() { Cron = "0 0 9 * * *", SetAt = Now };

        Assert.True(await Store.SetScheduleOverrideAsync("a", cronOnly, Ct));
        JobState state = await StateAsync("a");
        Assert.Equal(cronOnly, state.ScheduleOverride);
        Assert.Null(state.NextRunAt);

        // A cron change from code is hidden by the override; a time zone change is not.
        await AdvanceAsync("a", null, Now);
        await Store.UpsertDefinitionsAsync([Recurring("a") with { Cron = "0 0 * * * *", TimeZoneId = "Europe/Stockholm" }], Ct);
        Assert.Equal(Now, (await StateAsync("a")).NextRunAt);
        await Store.UpsertDefinitionsAsync([Recurring("a") with { Cron = "0 0 * * * *", TimeZoneId = "UTC" }], Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);
        Assert.Equal(cronOnly, (await StateAsync("a")).ScheduleOverride);

        JobScheduleOverride zoneOnly = new() { TimeZoneId = "Asia/Tokyo", SetAt = Now.AddMinutes(1) };
        Assert.True(await Store.SetScheduleOverrideAsync("a", zoneOnly, Ct));
        Assert.Equal(zoneOnly, (await StateAsync("a")).ScheduleOverride);

        Assert.True(await Store.SetScheduleOverrideAsync("a", null, Ct));
        Assert.Null((await StateAsync("a")).ScheduleOverride);
        Assert.True(await Store.SetScheduleOverrideAsync("a", null, Ct));
        Assert.False(await Store.SetScheduleOverrideAsync("missing", cronOnly, Ct));
    }

    // ---- Enqueue and claim ----------------------------------------------------------------

    [Fact]
    public async Task Enqueue_enforces_job_existence_and_overlap()
    {
        await Store.UpsertDefinitionsAsync([Recurring("skip"), Recurring("allow", OverlapPolicy.Allow)], Ct);

        Assert.Equal(EnqueueResult.JobNotFound, await Store.TryEnqueueAsync(Run("missing"), Ct));
        Assert.Equal(EnqueueResult.Enqueued, await Store.TryEnqueueAsync(Run("skip"), Ct));
        Assert.Equal(EnqueueResult.AlreadyActive, await Store.TryEnqueueAsync(Run("skip"), Ct));
        Assert.Equal(EnqueueResult.Enqueued, await Store.TryEnqueueAsync(Run("allow"), Ct));
        Assert.Equal(EnqueueResult.Enqueued, await Store.TryEnqueueAsync(Run("allow"), Ct));
    }

    [Fact]
    public async Task Overlap_follows_the_current_definition()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        Assert.Equal(EnqueueResult.Enqueued, await Store.TryEnqueueAsync(Run("a"), Ct));

        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Skip)], Ct);
        Assert.Equal(EnqueueResult.AlreadyActive, await Store.TryEnqueueAsync(Run("a"), Ct));

        JobRun claimed = Assert.Single(await ClaimAsync());
        await Store.CompleteAsync(claimed.Id, claimed.LeaseId!.Value, JobRunOutcome.Succeeded, Ct);
        Assert.Equal(EnqueueResult.Enqueued, await Store.TryEnqueueAsync(Run("a"), Ct));
    }

    [Fact]
    public async Task Concurrent_enqueues_of_a_skip_job_leave_one_active_run()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);

        EnqueueResult[] results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(
            () => Store.TryEnqueueAsync(Run("a"), Ct), Ct)));

        Assert.Equal(1, results.Count(r => r == EnqueueResult.Enqueued));
        Assert.Equal(15, results.Count(r => r == EnqueueResult.AlreadyActive));
        Assert.Single(await Store.GetActiveRunsAsync("a", Ct));
    }

    [Fact]
    public async Task Enqueue_stores_runs_as_pending_without_lease()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        JobRun run = Run("a") with { Trigger = JobRunTrigger.Manual, Attempt = 3 };
        await Store.TryEnqueueAsync(run with { Status = JobRunStatus.Running, LeaseId = Guid.NewGuid(), WorkerId = "w", StartedAt = Now }, Ct);

        JobRun stored = Assert.Single(await Store.GetActiveRunsAsync("a", Ct));
        Assert.Equal(run, stored);
        Assert.Equal(JobRunStatus.Pending, stored.Status);
        Assert.Null(stored.LeaseId);
    }

    [Fact]
    public async Task Active_runs_are_listed_oldest_first_and_per_job()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow), Recurring("b", OverlapPolicy.Allow)], Ct);
        JobRun second = Run("a") with { EnqueuedAt = Now.AddSeconds(2) };
        JobRun first = Run("b") with { EnqueuedAt = Now.AddSeconds(1) };
        await Store.TryEnqueueAsync(second, Ct);
        await Store.TryEnqueueAsync(first, Ct);

        Assert.Equal([first.Id, second.Id], (await Store.GetActiveRunsAsync(null, Ct)).Select(r => r.Id));
        Assert.Equal([second.Id], (await Store.GetActiveRunsAsync("a", Ct)).Select(r => r.Id));
        Assert.Empty(await Store.GetActiveRunsAsync("missing", Ct));
    }

    [Fact]
    public async Task Claim_takes_only_due_runs_of_requested_queues_and_jobs_oldest_first()
    {
        await Store.UpsertDefinitionsAsync(
            [Recurring("a", OverlapPolicy.Allow), Recurring("b", OverlapPolicy.Allow), Recurring("c", OverlapPolicy.Allow, queue: "other")], Ct);
        JobRun older = Run("a", dueAt: Now.AddSeconds(-10));
        JobRun newer = Run("a", dueAt: Now);
        await Store.TryEnqueueAsync(newer, Ct);
        await Store.TryEnqueueAsync(older, Ct);
        await Store.TryEnqueueAsync(Run("a", dueAt: Now.AddSeconds(1)), Ct); // not due
        await Store.TryEnqueueAsync(Run("b"), Ct);                              // job not offered
        await Store.TryEnqueueAsync(Run("c", queue: "other"), Ct);              // queue not offered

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
        Assert.Equal(claimed, (await Store.GetActiveRunsAsync("a", Ct)).Where(r => r.Status == JobRunStatus.Running).OrderBy(r => r.DueAt));
        Assert.Empty(await ClaimAsync(jobNames: ["a", "c"]));
    }

    [Fact]
    public async Task Claim_respects_max_count()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        for (int i = 0; i < 5; i++)
        {
            await Store.TryEnqueueAsync(Run("a"), Ct);
        }

        Assert.Equal(2, (await ClaimAsync(maxCount: 2)).Count);
        Assert.Equal(3, (await ClaimAsync(maxCount: 10)).Count);
    }

    [Fact]
    public async Task Concurrent_claims_never_return_a_run_twice()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        for (int i = 0; i < 200; i++)
        {
            await Store.TryEnqueueAsync(Run("a"), Ct);
        }

        // Each worker claims until the queue is empty.
        List<Guid>[] perWorker = await Task.WhenAll(Enumerable.Range(0, 20).Select(w => Task.Run(
            async () =>
            {
                List<Guid> mine = [];
                IReadOnlyList<JobRun> batch;
                do
                {
                    batch = await ClaimAsync(workerId: $"worker-{w}", maxCount: 15);
                    mine.AddRange(batch.Select(r => r.Id));
                }
                while (batch.Count > 0);

                return mine;
            },
            Ct)));

        List<Guid> ids = [.. perWorker.SelectMany(b => b)];
        Assert.Equal(200, ids.Count);
        Assert.Equal(200, ids.Distinct().Count());
        Assert.Empty(await ClaimAsync());
    }

    // ---- Leases ---------------------------------------------------------------------------

    [Fact]
    public async Task Renew_extends_lease_and_reports_cancellation()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.Equal(LeaseStatus.Renewed, await Store.RenewLeaseAsync(run.Id, run.LeaseId!.Value, Now.AddMinutes(5), Ct));
        Assert.Equal(Now.AddMinutes(5), Assert.Single(await Store.GetActiveRunsAsync(null, Ct)).LeaseExpiresAt);

        Assert.True(await Store.RequestCancellationAsync(run.Id, Ct));
        Assert.Equal(LeaseStatus.CancellationRequested, await Store.RenewLeaseAsync(run.Id, run.LeaseId.Value, Now.AddMinutes(6), Ct));
    }

    [Fact]
    public async Task Operations_with_wrong_lease_are_rejected()
    {
        JobRun run = await EnqueueAndClaimAsync();
        Guid wrong = Guid.NewGuid();

        Assert.Equal(LeaseStatus.Lost, await Store.RenewLeaseAsync(run.Id, wrong, Now, Ct));
        Assert.False(await Store.CompleteAsync(run.Id, wrong, JobRunOutcome.Succeeded, Ct));
        Assert.False(await Store.RetryAsync(run.Id, wrong, Now, JobRunOutcome.Failed, Ct));
        Assert.Equal(LeaseStatus.Lost, await Store.RenewLeaseAsync(Guid.NewGuid(), wrong, Now, Ct));
        Assert.Equal(run, Assert.Single(await Store.GetActiveRunsAsync(null, Ct)));
    }

    [Fact]
    public async Task Pending_runs_have_no_lease_to_present()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        JobRun run = Run("a");
        await Store.TryEnqueueAsync(run, Ct);

        Assert.Equal(LeaseStatus.Lost, await Store.RenewLeaseAsync(run.Id, Guid.Empty, Now, Ct));
        Assert.False(await Store.CompleteAsync(run.Id, Guid.Empty, JobRunOutcome.Succeeded, Ct));
    }

    [Fact]
    public async Task Complete_removes_the_run()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.True(await Store.CompleteAsync(run.Id, run.LeaseId!.Value, JobRunOutcome.Succeeded, Ct));
        Assert.Empty(await Store.GetActiveRunsAsync(null, Ct));
        Assert.False(await Store.CompleteAsync(run.Id, run.LeaseId.Value, JobRunOutcome.Succeeded, Ct));
    }

    [Fact]
    public async Task Retry_requeues_next_attempt_and_fences_out_old_lease()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.True(await Store.RetryAsync(run.Id, run.LeaseId!.Value, Now.AddMinutes(1), JobRunOutcome.Failed, Ct));

        JobRun pending = Assert.Single(await Store.GetActiveRunsAsync(null, Ct));
        Assert.Equal(JobRunStatus.Pending, pending.Status);
        Assert.Equal(2, pending.Attempt);
        Assert.Equal(Now.AddMinutes(1), pending.DueAt);
        Assert.Null(pending.LeaseId);
        Assert.Null(pending.WorkerId);
        Assert.Null(pending.LeaseExpiresAt);
        Assert.Null(pending.StartedAt);
        Assert.Equal(LeaseStatus.Lost, await Store.RenewLeaseAsync(run.Id, run.LeaseId.Value, Now, Ct));

        Assert.Empty(await ClaimAsync());
        JobRun reclaimed = Assert.Single(await ClaimAsync(now: Now.AddMinutes(1)));
        Assert.NotEqual(run.LeaseId, reclaimed.LeaseId);
        Assert.False(await Store.CompleteAsync(run.Id, run.LeaseId.Value, JobRunOutcome.Succeeded, Ct));
    }

    [Fact]
    public async Task Expired_leases_are_listed_and_recoverable_with_the_stale_lease()
    {
        JobRun run = await EnqueueAndClaimAsync();

        Assert.Empty(await Store.GetExpiredLeasesAsync(Now + Lease - TimeSpan.FromMilliseconds(1), 10, Ct));
        JobRun expired = Assert.Single(await Store.GetExpiredLeasesAsync(Now + Lease, 10, Ct));
        Assert.Equal(run.LeaseId, expired.LeaseId);

        Assert.True(await Store.RetryAsync(expired.Id, expired.LeaseId!.Value, Now + Lease, JobRunOutcome.Abandoned, Ct));
        Assert.Equal(LeaseStatus.Lost, await Store.RenewLeaseAsync(run.Id, run.LeaseId!.Value, Now, Ct));
        Assert.Empty(await Store.GetExpiredLeasesAsync(Now.AddHours(1), 10, Ct));
    }

    [Fact]
    public async Task Expired_leases_come_oldest_first_up_to_max_count()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        for (int i = 0; i < 3; i++)
        {
            await Store.TryEnqueueAsync(Run("a"), Ct);
        }

        IReadOnlyList<JobRun> claimed = await ClaimAsync();
        await Store.RenewLeaseAsync(claimed[0].Id, claimed[0].LeaseId!.Value, Now.AddSeconds(3), Ct);
        await Store.RenewLeaseAsync(claimed[1].Id, claimed[1].LeaseId!.Value, Now.AddSeconds(1), Ct);
        await Store.RenewLeaseAsync(claimed[2].Id, claimed[2].LeaseId!.Value, Now.AddSeconds(2), Ct);

        Assert.Equal([claimed[1].Id, claimed[2].Id], (await Store.GetExpiredLeasesAsync(Now.AddMinutes(1), 2, Ct)).Select(r => r.Id));
    }

    [Fact]
    public async Task Cancellation_of_pending_run_is_claimed_with_the_flag()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        JobRun run = Run("a");
        await Store.TryEnqueueAsync(run, Ct);

        Assert.True(await Store.RequestCancellationAsync(run.Id, Ct));
        Assert.True(await Store.RequestCancellationAsync(run.Id, Ct));
        Assert.False(await Store.RequestCancellationAsync(Guid.NewGuid(), Ct));

        Assert.True(Assert.Single(await ClaimAsync()).CancellationRequested);
    }

    // ---- Servers --------------------------------------------------------------------------

    [Fact]
    public async Task Servers_are_upserted_removed_and_expired()
    {
        List<string> jobNames = ["a"];
        await Store.UpsertServerAsync(Server("s1", Now, jobNames), Ct);
        await Store.UpsertServerAsync(Server("s2", Now.AddMinutes(-5), []), Ct);
        await Store.UpsertServerAsync(Server("s3", Now, []), Ct);
        jobNames.Add("b");

        Assert.Equal(["a"], (await Store.GetServersAsync(Ct))[0].JobNames);

        await Store.RemoveServerAsync("s3", Ct);
        await Store.RemoveServerAsync("missing", Ct);
        Assert.Equal(1, await Store.RemoveStaleServersAsync(Now.AddMinutes(-1), Ct));
        Assert.Equal("s1", Assert.Single(await Store.GetServersAsync(Ct)).Id);
    }

    [Fact]
    public async Task Servers_round_trip_every_field_and_heartbeats_replace_them()
    {
        JobServer server = new()
        {
            Id = "host-1:1234",
            HostName = "host-1",
            Roles = NovisRoles.Scheduler | NovisRoles.Worker,
            Queues = ["default", "mail"],
            JobNames = ["a", "b"],
            StartedAt = Now.AddHours(-1),
            LastHeartbeatAt = Now,
        };

        await Store.UpsertServerAsync(server, Ct);
        await Store.UpsertServerAsync(server with { LastHeartbeatAt = Now.AddSeconds(15), JobNames = ["a", "b", "c"] }, Ct);

        JobServer stored = Assert.Single(await Store.GetServersAsync(Ct));
        Assert.Equal((server.Id, server.HostName, server.Roles, server.StartedAt), (stored.Id, stored.HostName, stored.Roles, stored.StartedAt));
        Assert.Equal(["default", "mail"], stored.Queues);
        Assert.Equal(["a", "b", "c"], stored.JobNames);
        Assert.Equal(Now.AddSeconds(15), stored.LastHeartbeatAt);
    }

    // ---- Helpers --------------------------------------------------------------------------

    private static JobServer Server(string id, DateTimeOffset heartbeat, IReadOnlyList<string> jobNames) => new()
    {
        Id = id,
        Roles = NovisRoles.All,
        JobNames = jobNames,
        StartedAt = heartbeat,
        LastHeartbeatAt = heartbeat,
    };

    private async Task<JobRun> EnqueueAndClaimAsync()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a")], Ct);
        await Store.TryEnqueueAsync(Run("a"), Ct);
        return Assert.Single(await ClaimAsync());
    }
}
