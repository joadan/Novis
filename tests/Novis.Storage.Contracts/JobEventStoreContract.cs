using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;

namespace Novis.Storage.Contracts;

/// <summary>
/// The behaviour every <see cref="IJobEventStore"/> must have, together with the events its
/// <see cref="IJobStore"/> writes.
/// </summary>
public abstract class JobEventStoreContract : StoreContract
{
    [Fact]
    public async Task Every_state_change_appends_one_event_and_no_ops_append_none()
    {
        JobDefinition job = new() { Name = "a", Cron = "0 * * * * *" };
        await Store.UpsertDefinitionsAsync([job], Ct);
        await Store.UpsertDefinitionsAsync([job], Ct);                                   // unchanged: none
        await Store.UpsertDefinitionsAsync([job with { Description = "changed" }], Ct);

        JobRun run = Run("a");
        await Store.TryEnqueueAsync(run, Ct);
        JobRun claimed = Assert.Single(await ClaimAsync(maxCount: 1));
        await Store.RenewLeaseAsync(run.Id, claimed.LeaseId!.Value, Now + Lease, Ct);  // none
        await Store.RequestCancellationAsync(run.Id, Ct);
        await Store.RequestCancellationAsync(run.Id, Ct);                               // already requested: none
        await Store.RetryAsync(run.Id, claimed.LeaseId.Value, Now, JobRunOutcome.Failed, Ct);
        JobRun second = Assert.Single(await ClaimAsync(maxCount: 1));
        await Store.CompleteAsync(run.Id, second.LeaseId!.Value, JobRunOutcome.Succeeded, Ct);

        await Store.SetPausedAsync("a", true, Ct);
        await Store.SetPausedAsync("a", true, Ct);                                      // unchanged: none
        await Store.SetPausedAsync("a", false, Ct);
        await Store.TryAdvanceAsync(new ScheduleAdvance("a", null, Now.AddMinutes(1), null), Ct); // no run: none
        await Store.TryAdvanceAsync(new ScheduleAdvance("a", Now.AddMinutes(1), Now.AddMinutes(2), Run("a")), Ct);

        JobServer server = new() { Id = "s1", Roles = NovisRoles.All, StartedAt = Now, LastHeartbeatAt = Now };
        await Store.UpsertServerAsync(server, Ct);
        await Store.UpsertServerAsync(server with { LastHeartbeatAt = Now.AddSeconds(15) }, Ct); // heartbeat: none
        await Store.RemoveServerAsync("s1", Ct);
        await Store.UpsertServerAsync(server with { Id = "s2", LastHeartbeatAt = Now.AddHours(-1) }, Ct);
        await Store.RemoveStaleServersAsync(Now, Ct);
        await Store.SetScheduleOverrideAsync("a", null, Ct);                            // nothing to reset: none
        await Store.SetScheduleOverrideAsync("a", new JobScheduleOverride { Cron = "0 0 * * * *", SetAt = Now }, Ct);
        await Store.DeleteDefinitionAsync("a", Ct);

        IReadOnlyList<JobEvent> events = await Events.ReadAfterAsync(0, 100, Ct);
        Assert.Equal(
            [
                JobEventKind.DefinitionsChanged, JobEventKind.DefinitionsChanged,
                JobEventKind.RunEnqueued, JobEventKind.RunStarted, JobEventKind.RunCancellationRequested,
                JobEventKind.RunRetrying, JobEventKind.RunStarted, JobEventKind.RunCompleted,
                JobEventKind.JobPaused, JobEventKind.JobResumed, JobEventKind.RunEnqueued,
                JobEventKind.ServersChanged, JobEventKind.ServersChanged, JobEventKind.ServersChanged, JobEventKind.ServersChanged,
                JobEventKind.ScheduleChanged, JobEventKind.JobRemoved,
            ],
            events.Select(e => e.Kind));
        Assert.Equal(Enumerable.Range(1, events.Count).Select(i => (long)i), events.Select(e => e.Position));
        Assert.All(events, e => Assert.Equal(Now, e.Timestamp));

        JobEvent started = events[3];
        Assert.Equal(("a", run.Id, 1, "worker-1"), (started.JobName, started.RunId, started.Attempt, started.WorkerId));
        JobEvent retrying = events[5];
        Assert.Equal((JobRunOutcome.Failed, 1), (retrying.Outcome, retrying.Attempt));
        JobEvent completed = events[7];
        Assert.Equal((JobRunOutcome.Succeeded, 2, run.Id), (completed.Outcome, completed.Attempt, completed.RunId));
        Assert.Null(events[0].JobName);
        Assert.Equal("a", events[8].JobName);
        Assert.Equal(("a", (Guid?)null), (events[^1].JobName, events[^1].RunId));
    }

    [Fact]
    public async Task ReadAfter_pages_by_position_and_last_position_tracks_the_end()
    {
        Assert.Equal(0, await Events.GetLastPositionAsync(Ct));
        for (int i = 0; i < 5; i++)
        {
            await Store.UpsertDefinitionsAsync([new JobDefinition { Name = $"job-{i}" }], Ct);
        }

        Assert.Equal(5, await Events.GetLastPositionAsync(Ct));
        Assert.Equal([1L, 2L], (await Events.ReadAfterAsync(0, 2, Ct)).Select(e => e.Position));
        Assert.Equal([3L, 4L, 5L], (await Events.ReadAfterAsync(2, 10, Ct)).Select(e => e.Position));
        Assert.Empty(await Events.ReadAfterAsync(5, 10, Ct));
    }

    [Fact]
    public async Task A_failed_change_writes_no_event()
    {
        await Store.UpsertDefinitionsAsync([Recurring("a", OverlapPolicy.Allow)], Ct);
        JobRun run = Run("a");
        await Store.TryEnqueueAsync(run, Ct);
        long position = await Events.GetLastPositionAsync(Ct);

        await Assert.ThrowsAnyAsync<Exception>(() => Store.TryEnqueueAsync(run, Ct)); // duplicate id

        Assert.Equal(position, await Events.GetLastPositionAsync(Ct));
        Assert.Empty(await Events.ReadAfterAsync(position, 10, Ct));
    }

    /// <summary>
    /// The design note's main risk: with concurrent writers, a reader following the log must never
    /// see a position after a hole that is filled later. Many writers change state at once while a
    /// reader follows the log; every committed event must reach the reader exactly once, in order,
    /// and without the reader ever having to wait at a gap.
    /// </summary>
    [Fact]
    public async Task A_reader_following_concurrent_writers_never_sees_a_gap()
    {
        const int Writers = 12;
        const int RunsPerWriter = 10;
        await Store.UpsertDefinitionsAsync(
            [.. Enumerable.Range(0, Writers).Select(w => Recurring($"job-{w}", OverlapPolicy.Allow))], Ct);
        long start = await Events.GetLastPositionAsync(Ct);

        using CancellationTokenSource writersDone = new();
        ConcurrentBag<string> gaps = [];
        List<JobEvent> seen = [];
        Task reader = Task.Run(
            async () =>
            {
                long position = start;
                while (true)
                {
                    bool finished = writersDone.IsCancellationRequested;
                    IReadOnlyList<JobEvent> batch = await Events.ReadAfterAsync(position, 50, Ct);
                    foreach (JobEvent e in batch)
                    {
                        if (e.Position != position + 1)
                        {
                            gaps.Add($"after {position} came {e.Position}");
                        }

                        seen.Add(e);
                        position = e.Position;
                    }

                    if (finished && batch.Count == 0)
                    {
                        return;
                    }
                }
            },
            Ct);

        // Each writer enqueues, claims, and completes its own runs: three events per run.
        await Task.WhenAll(Enumerable.Range(0, Writers).Select(w => Task.Run(
            async () =>
            {
                string job = $"job-{w}";
                for (int i = 0; i < RunsPerWriter; i++)
                {
                    Assert.Equal(EnqueueResult.Enqueued, await Store.TryEnqueueAsync(Run(job), Ct));
                    JobRun claimed = Assert.Single(await Store.ClaimAsync(
                        new RunClaimRequest($"worker-{w}", [JobDefinition.DefaultQueue], [job], 1, Now, Lease), Ct));
                    Assert.True(await Store.CompleteAsync(claimed.Id, claimed.LeaseId!.Value, JobRunOutcome.Succeeded, Ct));
                }
            },
            Ct)));

        await writersDone.CancelAsync();
        await reader;

        Assert.Empty(gaps);
        Assert.Equal(Writers * RunsPerWriter * 3, seen.Count);
        Assert.Equal(seen.Count, seen.Select(e => e.Position).Distinct().Count());
        Assert.Equal(start + seen.Count, await Events.GetLastPositionAsync(Ct));
        Assert.All(
            seen.GroupBy(e => e.RunId),
            g => Assert.Equal([JobEventKind.RunEnqueued, JobEventKind.RunStarted, JobEventKind.RunCompleted], g.Select(e => e.Kind)));
    }

    [Fact]
    public async Task Output_is_sequenced_and_read_per_run()
    {
        Guid runA = Guid.NewGuid();
        Guid runB = Guid.NewGuid();
        await Events.AppendOutputAsync(runA, [Line(runA, "a1"), Line(runA, "a2")], Ct);
        await Events.AppendOutputAsync(runB, [Line(runB, "b1")], Ct);
        await Events.AppendOutputAsync(runA, [Line(Guid.Empty, "a3")], Ct); // the store sets RunId

        IReadOnlyList<JobRunOutput> a = await Events.GetOutputAsync(runA, 0, 10, Ct);
        IReadOnlyList<JobRunOutput> b = await Events.GetOutputAsync(runB, 0, 10, Ct);
        Assert.Equal(["a1", "a2", "a3"], a.Select(o => o.Message));
        Assert.Equal(["b1"], b.Select(o => o.Message));
        Assert.True(a[0].Sequence > 0);
        Assert.True(a[0].Sequence < a[1].Sequence && a[1].Sequence < b[0].Sequence && b[0].Sequence < a[2].Sequence);
        Assert.All(a, o => Assert.Equal(runA, o.RunId));

        Assert.Equal(["a3"], (await Events.GetOutputAsync(runA, a[1].Sequence, 10, Ct)).Select(o => o.Message));
        Assert.Equal(["a1"], (await Events.GetOutputAsync(runA, 0, 1, Ct)).Select(o => o.Message));
        Assert.Empty(await Events.GetOutputAsync(Guid.NewGuid(), 0, 10, Ct));
    }

    [Fact]
    public async Task Output_round_trips_every_field()
    {
        Guid run = Guid.NewGuid();
        JobRunOutput log = Line(run, "Imported 42 rows") with { Attempt = 2, Level = LogLevel.Warning, Category = "Samples.Import" };
        JobRunOutput progress = new()
        {
            RunId = run,
            Attempt = 2,
            Timestamp = Now.AddSeconds(1),
            Kind = JobRunOutputKind.Progress,
            Percent = 42.5,
            Message = "Half way",
        };

        await Events.AppendOutputAsync(run, [log, progress], Ct);

        IReadOnlyList<JobRunOutput> stored = await Events.GetOutputAsync(run, 0, 10, Ct);
        Assert.Equal(log with { Sequence = stored[0].Sequence }, stored[0]);
        Assert.Equal(progress with { Sequence = stored[1].Sequence }, stored[1]);
    }

    [Fact]
    public async Task Purge_removes_events_and_output_by_their_own_cutoffs()
    {
        Guid run = Guid.NewGuid();
        await Store.UpsertDefinitionsAsync([new JobDefinition { Name = "old" }], Ct);
        await Events.AppendOutputAsync(run, [Line(run, "old", Now)], Ct);
        Time.Advance(TimeSpan.FromHours(2));
        await Store.UpsertDefinitionsAsync([new JobDefinition { Name = "new" }], Ct);
        await Events.AppendOutputAsync(run, [Line(run, "new", Time.GetUtcNow())], Ct);

        (int events, int output) = await Events.PurgeAsync(Now.AddHours(1), Now.AddMinutes(-1), Ct);

        Assert.Equal((1, 0), (events, output));
        Assert.Equal([2L], (await Events.ReadAfterAsync(0, 10, Ct)).Select(e => e.Position));
        Assert.Equal(2, (await Events.GetOutputAsync(run, 0, 10, Ct)).Count);

        Assert.Equal((0, 1), await Events.PurgeAsync(Now, Now.AddHours(1), Ct));
        Assert.Equal(["new"], (await Events.GetOutputAsync(run, 0, 10, Ct)).Select(o => o.Message));
        Assert.Equal(2, await Events.GetLastPositionAsync(Ct)); // positions are never reused

        Assert.Equal((1, 1), await Events.PurgeAsync(Now.AddDays(1), Now.AddDays(1), Ct));
        Assert.Equal(2, await Events.GetLastPositionAsync(Ct));
        await Store.UpsertDefinitionsAsync([new JobDefinition { Name = "newer" }], Ct);
        Assert.Equal([3L], (await Events.ReadAfterAsync(0, 10, Ct)).Select(e => e.Position));
    }

    private static JobRunOutput Line(Guid runId, string message, DateTimeOffset? at = null) => new()
    {
        RunId = runId,
        Attempt = 1,
        Timestamp = at ?? Now,
        Kind = JobRunOutputKind.Log,
        Level = LogLevel.Information,
        Message = message,
    };
}
