using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>
/// Runs the stores' operations: reads on a fresh context, and writes in a transaction that also
/// appends their state events.
/// </summary>
/// <remarks>
/// <para>
/// <b>Event positions.</b> A write transaction takes its positions as its last step before
/// committing, by incrementing the <c>events</c> counter row. That row stays locked until the
/// transaction commits, so the next writer gets the next position only after this one's events are
/// visible: positions become visible in order, and a reader never sees a gap (a rolled-back write
/// rolls its increment back too). The cost is that event-writing commits are serialized on one row,
/// for the few milliseconds between the increment and the commit.
/// </para>
/// <para>
/// <b>Lock order.</b> Every write locks rows in the same order (job, then its runs, then the
/// counter), so two Novis writes never deadlock each other.
/// </para>
/// </remarks>
internal sealed class StoreDatabase(NovisDbContextFactory factory, TimeProvider time)
{
    private const int MaxConflictAttempts = 5;

    public NovisDbContextFactory Factory => factory;

    /// <summary>Runs a read on a fresh context.</summary>
    public async Task<T> ReadAsync<T>(Func<NovisDbContext, Task<T>> read)
    {
        await using NovisDbContext db = factory.Create();
        return await read(db).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="write"/> in a transaction, appends the events it emitted, and commits.
    /// With <paramref name="retryOnConflict"/>, a failed insert (another process inserted the same
    /// key first) runs the whole write again, which then finds the row.
    /// </summary>
    public async Task<T> WriteAsync<T>(
        Func<NovisDbContext, EventBuffer, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken,
        bool retryOnConflict = false)
    {
        for (int attempt = 1; ; attempt++)
        {
            await using NovisDbContext db = factory.Create();
            try
            {
                // The execution strategy retries transient failures if the host enabled that.
                IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
                return await strategy.ExecuteAsync(
                    async ct =>
                    {
                        db.ChangeTracker.Clear();
                        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                        EventBuffer events = new(time);
                        T result = await write(db, events, ct).ConfigureAwait(false);
                        await events.FlushAsync(db, ct).ConfigureAwait(false);
                        await transaction.CommitAsync(ct).ConfigureAwait(false);
                        return result;
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (retryOnConflict && attempt < MaxConflictAttempts)
            {
                // Inserted concurrently by another process; try again.
            }
        }
    }
}

/// <summary>The events a write emits, appended just before it commits.</summary>
internal sealed class EventBuffer(TimeProvider time)
{
    private readonly List<EventRow> _events = [];

    public void Add(JobEventKind kind, string? jobName = null, RunRow? run = null, string? workerId = null, JobRunOutcome? outcome = null) =>
        _events.Add(new EventRow
        {
            Kind = kind,
            Timestamp = time.GetUtcNow(),
            JobName = jobName ?? run?.JobName,
            RunId = run?.Id,
            Attempt = run?.Attempt,
            WorkerId = workerId,
            Outcome = outcome,
        });

    public async Task FlushAsync(NovisDbContext db, CancellationToken cancellationToken)
    {
        if (_events.Count == 0)
        {
            return;
        }

        // Take the positions last: the counter row stays locked from here until commit.
        IQueryable<CounterRow> counter = db.Counters.Where(c => c.Name == CounterRow.Events);
        int count = _events.Count;
        await counter.ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, c => c.Value + count), cancellationToken).ConfigureAwait(false);
        long last = await counter.Select(c => c.Value).SingleAsync(cancellationToken).ConfigureAwait(false);

        long position = last - count;
        foreach (EventRow row in _events)
        {
            row.Position = ++position;
        }

        db.Events.AddRange(_events);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
