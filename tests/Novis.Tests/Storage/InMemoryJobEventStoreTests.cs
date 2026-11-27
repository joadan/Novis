using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis.Tests.Storage;

public sealed class InMemoryJobEventStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly InMemoryJobStore _store;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public InMemoryJobEventStoreTests() => _store = new InMemoryJobStore(_time);

    private InMemoryJobEventStore Events => _store.Events;

    [Fact]
    public async Task Every_state_change_appends_one_event_and_no_ops_append_none()
    {
        JobDefinition job = new() { Name = "a", Cron = "0 * * * * *" };
        await _store.UpsertDefinitionsAsync([job], Ct);
        await _store.UpsertDefinitionsAsync([job], Ct);                                   // unchanged: none
        await _store.UpsertDefinitionsAsync([job with { Description = "changed" }], Ct);

        JobRun run = Run();
        await _store.TryEnqueueAsync(run, Ct);
        JobRun claimed = Assert.Single(await Claim());
        await _store.RenewLeaseAsync(run.Id, claimed.LeaseId!.Value, Now + Lease, Ct);  // none
        await _store.RequestCancellationAsync(run.Id, Ct);
        await _store.RequestCancellationAsync(run.Id, Ct);                               // already requested: none
        await _store.RetryAsync(run.Id, claimed.LeaseId.Value, Now, JobRunOutcome.Failed, Ct);
        JobRun second = Assert.Single(await Claim());
        await _store.CompleteAsync(run.Id, second.LeaseId!.Value, JobRunOutcome.Succeeded, Ct);

        await _store.SetPausedAsync("a", true, Ct);
        await _store.SetPausedAsync("a", true, Ct);                                      // unchanged: none
        await _store.SetPausedAsync("a", false, Ct);
        await _store.TryAdvanceAsync(new ScheduleAdvance("a", null, Now.AddMinutes(1), null), Ct); // no run: none
        await _store.TryAdvanceAsync(new ScheduleAdvance("a", Now.AddMinutes(1), Now.AddMinutes(2), Run()), Ct);

        JobServer server = new() { Id = "s1", Roles = NovisRoles.All, StartedAt = Now, LastHeartbeatAt = Now };
        await _store.UpsertServerAsync(server, Ct);
        await _store.UpsertServerAsync(server with { LastHeartbeatAt = Now.AddSeconds(15) }, Ct); // heartbeat: none
        await _store.RemoveServerAsync("s1", Ct);
        await _store.UpsertServerAsync(server with { Id = "s2", LastHeartbeatAt = Now.AddHours(-1) }, Ct);
        await _store.RemoveStaleServersAsync(Now, Ct);
        await _store.DeleteDefinitionAsync("a", Ct);

        IReadOnlyList<JobEvent> events = await Events.ReadAfterAsync(0, 100, Ct);
        Assert.Equal(
            [
                JobEventKind.DefinitionsChanged, JobEventKind.DefinitionsChanged,
                JobEventKind.RunEnqueued, JobEventKind.RunStarted, JobEventKind.RunCancellationRequested,
                JobEventKind.RunRetrying, JobEventKind.RunStarted, JobEventKind.RunCompleted,
                JobEventKind.JobPaused, JobEventKind.JobResumed, JobEventKind.RunEnqueued,
                JobEventKind.ServersChanged, JobEventKind.ServersChanged, JobEventKind.ServersChanged, JobEventKind.ServersChanged,
                JobEventKind.JobRemoved,
            ],
            events.Select(e => e.Kind));
        Assert.Equal(Enumerable.Range(1, events.Count).Select(i => (long)i), events.Select(e => e.Position));
        Assert.All(events, e => Assert.Equal(Now, e.Timestamp));

        JobEvent started = events[3];
        Assert.Equal(("a", run.Id, 1, "worker-1"), (started.JobName, started.RunId, started.Attempt, started.WorkerId));
        JobEvent retrying = events[5];
        Assert.Equal((JobRunOutcome.Failed, 1), (retrying.Outcome, retrying.Attempt));
        JobEvent completed = events[7];
        Assert.Equal((JobRunOutcome.Succeeded, 2), (completed.Outcome, completed.Attempt));
        Assert.Null(events[0].JobName);
    }

    [Fact]
    public async Task ReadAfter_pages_by_position_and_last_position_tracks_the_end()
    {
        Assert.Equal(0, await Events.GetLastPositionAsync(Ct));
        for (int i = 0; i < 5; i++)
        {
            await _store.UpsertDefinitionsAsync([new JobDefinition { Name = $"job-{i}" }], Ct);
        }

        Assert.Equal(5, await Events.GetLastPositionAsync(Ct));
        Assert.Equal([1L, 2L], (await Events.ReadAfterAsync(0, 2, Ct)).Select(e => e.Position));
        Assert.Equal([3L, 4L, 5L], (await Events.ReadAfterAsync(2, 10, Ct)).Select(e => e.Position));
        Assert.Empty(await Events.ReadAfterAsync(5, 10, Ct));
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
        Assert.Equal(["a1", "a2", "a3"], a.Select(o => o.Message));
        Assert.Equal([1L, 2L, 4L], a.Select(o => o.Sequence));
        Assert.All(a, o => Assert.Equal(runA, o.RunId));

        Assert.Equal(["a3"], (await Events.GetOutputAsync(runA, 2, 10, Ct)).Select(o => o.Message));
        Assert.Equal(["a1"], (await Events.GetOutputAsync(runA, 0, 1, Ct)).Select(o => o.Message));
        Assert.Equal(["b1"], (await Events.GetOutputAsync(runB, 0, 10, Ct)).Select(o => o.Message));
    }

    [Fact]
    public async Task Purge_removes_events_and_output_by_their_own_cutoffs()
    {
        Guid run = Guid.NewGuid();
        await _store.UpsertDefinitionsAsync([new JobDefinition { Name = "old" }], Ct);
        await Events.AppendOutputAsync(run, [Line(run, "old", Now)], Ct);
        _time.Advance(TimeSpan.FromHours(2));
        await _store.UpsertDefinitionsAsync([new JobDefinition { Name = "new" }], Ct);
        await Events.AppendOutputAsync(run, [Line(run, "new", _time.GetUtcNow())], Ct);

        (int events, int output) = await Events.PurgeAsync(Now.AddHours(1), Now.AddMinutes(-1), Ct);

        Assert.Equal((1, 0), (events, output));
        Assert.Equal([2L], (await Events.ReadAfterAsync(0, 10, Ct)).Select(e => e.Position));
        Assert.Equal(2, (await Events.GetOutputAsync(run, 0, 10, Ct)).Count);

        Assert.Equal((0, 1), await Events.PurgeAsync(Now, Now.AddHours(1), Ct));
        Assert.Equal(["new"], (await Events.GetOutputAsync(run, 0, 10, Ct)).Select(o => o.Message));
        Assert.Equal(2, await Events.GetLastPositionAsync(Ct)); // positions are never reused
    }

    private static JobRun Run() => new()
    {
        Id = Guid.CreateVersion7(),
        JobName = "a",
        Queue = JobDefinition.DefaultQueue,
        ScheduledFor = Now,
        EnqueuedAt = Now,
        DueAt = Now,
    };

    private Task<IReadOnlyList<JobRun>> Claim() =>
        _store.ClaimAsync(new RunClaimRequest("worker-1", [JobDefinition.DefaultQueue], ["a"], 1, Now, Lease), Ct);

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
