using Microsoft.Extensions.Time.Testing;

namespace Novis.Storage.Contracts;

/// <summary>The three stores of one adapter, sharing one storage.</summary>
/// <param name="Jobs">The job store; writes the event log.</param>
/// <param name="Events">The event log and run output written alongside <paramref name="Jobs"/>.</param>
/// <param name="History">The history store.</param>
public sealed record StoreSet(IJobStore Jobs, IJobEventStore Events, IJobHistoryStore History);

/// <summary>
/// Base of the contract suites. A store's test project derives each suite once and returns empty
/// stores from <see cref="CreateStoresAsync"/>; every test gets fresh, empty stores.
/// </summary>
public abstract class StoreContract : IAsyncLifetime
{
    /// <summary>The time the tests start at, and the default for every time they pass.</summary>
    protected static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The lease duration the tests claim with.</summary>
    protected static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private StoreSet? _stores;

    /// <summary>The clock the stores timestamp events with.</summary>
    protected FakeTimeProvider Time { get; } = new(Now);

    /// <summary>The job store under test.</summary>
    protected IJobStore Store => Stores.Jobs;

    /// <summary>The event store under test.</summary>
    protected IJobEventStore Events => Stores.Events;

    /// <summary>The history store under test.</summary>
    protected IJobHistoryStore History => Stores.History;

    /// <summary>The test's cancellation token.</summary>
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private StoreSet Stores => _stores ?? throw new InvalidOperationException("The stores are created in InitializeAsync.");

    /// <summary>Returns empty stores that timestamp events with <paramref name="time"/>.</summary>
    protected abstract ValueTask<StoreSet> CreateStoresAsync(TimeProvider time);

    /// <inheritdoc />
    public virtual async ValueTask InitializeAsync() => _stores = await CreateStoresAsync(Time);

    /// <inheritdoc />
    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    // ---- Shared helpers -------------------------------------------------------------------

    /// <summary>A recurring job every five minutes.</summary>
    protected static JobDefinition Recurring(string name, OverlapPolicy overlap = OverlapPolicy.Skip, string queue = JobDefinition.DefaultQueue) =>
        new() { Name = name, Cron = "0 */5 * * * *", Overlap = overlap, Queue = queue };

    /// <summary>A job without a schedule.</summary>
    protected static JobDefinition Manual(string name) => new() { Name = name };

    /// <summary>A pending run with a new id.</summary>
    protected static JobRun Run(string jobName, DateTimeOffset? scheduledFor = null, DateTimeOffset? dueAt = null, string queue = JobDefinition.DefaultQueue) => new()
    {
        Id = Guid.CreateVersion7(),
        JobName = jobName,
        Queue = queue,
        ScheduledFor = scheduledFor ?? Now,
        EnqueuedAt = Now,
        DueAt = dueAt ?? Now,
    };

    /// <summary>Claims runs of job "a" (by default) from the default queue.</summary>
    protected Task<IReadOnlyList<JobRun>> ClaimAsync(
        string workerId = "worker-1",
        IReadOnlyList<string>? jobNames = null,
        int maxCount = 10,
        DateTimeOffset? now = null) =>
        Store.ClaimAsync(
            new RunClaimRequest(workerId, [JobDefinition.DefaultQueue], jobNames ?? ["a"], maxCount, now ?? Now, Lease),
            Ct);

    /// <summary>Advances a job's schedule.</summary>
    protected Task<ScheduleAdvanceResult> AdvanceAsync(string job, DateTimeOffset? expected, DateTimeOffset? next, JobRun? run = null) =>
        Store.TryAdvanceAsync(new ScheduleAdvance(job, expected, next, run), Ct);

    /// <summary>Returns one job's state.</summary>
    protected async Task<JobState> StateAsync(string job) =>
        Assert.Single(await Store.GetStatesAsync(Ct), s => s.JobName == job);
}
