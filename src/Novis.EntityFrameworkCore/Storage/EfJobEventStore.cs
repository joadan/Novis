using Microsoft.EntityFrameworkCore;

using Novis.Storage;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>
/// <see cref="IJobEventStore"/> on EF Core. <see cref="EfJobStore"/> writes the events, with
/// positions that become visible in order (see <see cref="StoreDatabase"/>), so a reader following
/// the log never meets a gap except where events were purged.
/// </summary>
internal sealed class EfJobEventStore(StoreDatabase database) : IJobEventStore
{
    /// <summary>Rows deleted per statement when purging, to keep locks and the log small.</summary>
    internal const int PurgeBatchSize = 1000;

    public Task<IReadOnlyList<JobEvent>> ReadAfterAsync(long position, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return database.ReadAsync<IReadOnlyList<JobEvent>>(async db =>
            [.. (await db.Events
                .Where(e => e.Position > position)
                .OrderBy(e => e.Position)
                .Take(limit)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToEvent)]);
    }

    public Task<long> GetLastPositionAsync(CancellationToken cancellationToken) =>
        database.ReadAsync(db => db.Counters
            .Where(c => c.Name == CounterRow.Events)
            .Select(c => c.Value)
            .SingleAsync(cancellationToken));

    public Task AppendOutputAsync(Guid runId, IReadOnlyList<JobRunOutput> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0)
        {
            return Task.CompletedTask;
        }

        return database.ReadAsync(async db =>
        {
            db.Output.AddRange(batch.Select(o => o.ToRow(runId)));
            return await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        });
    }

    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return database.ReadAsync<IReadOnlyList<JobRunOutput>>(async db =>
            [.. (await db.Output
                .Where(o => o.RunId == runId && o.Sequence > afterSequence)
                .OrderBy(o => o.Sequence)
                .Take(limit)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(Mapping.ToOutput)]);
    }

    public Task<(int Events, int Output)> PurgeAsync(DateTimeOffset eventsBefore, DateTimeOffset outputBefore, CancellationToken cancellationToken) =>
        database.ReadAsync(async db =>
        {
            // The counter row keeps the last position, so positions are never reused even when
            // every event is purged.
            int events = 0;
            List<long> positions;
            do
            {
                positions = await db.Events.Where(e => e.Timestamp < eventsBefore)
                    .OrderBy(e => e.Position).Select(e => e.Position).Take(PurgeBatchSize)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (positions.Count > 0)
                {
                    events += await db.Events.Where(e => positions.Contains(e.Position))
                        .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            while (positions.Count == PurgeBatchSize);

            int output = 0;
            List<long> sequences;
            do
            {
                sequences = await db.Output.Where(o => o.Timestamp < outputBefore)
                    .OrderBy(o => o.Sequence).Select(o => o.Sequence).Take(PurgeBatchSize)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (sequences.Count > 0)
                {
                    output += await db.Output.Where(o => sequences.Contains(o.Sequence))
                        .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            while (sequences.Count == PurgeBatchSize);

            return (events, output);
        });
}
