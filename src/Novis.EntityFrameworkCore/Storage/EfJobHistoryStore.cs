using System.Globalization;

using Microsoft.EntityFrameworkCore;

using Novis.Storage;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary><see cref="IJobHistoryStore"/> on EF Core.</summary>
internal sealed class EfJobHistoryStore(StoreDatabase database) : IJobHistoryStore
{
    public Task RecordAsync(JobRunRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        // An upsert: update the attempt's row, or insert it. If another process inserts it first,
        // the insert fails on the unique index and the retry updates instead.
        return database.WriteAsync(
            async (db, _, ct) =>
            {
                HistoryRow? row = await db.History.AsTracking()
                    .FirstOrDefaultAsync(h => h.RunId == record.RunId && h.Attempt == record.Attempt, ct).ConfigureAwait(false);
                if (row is null)
                {
                    row = new HistoryRow();
                    db.History.Add(row);
                }

                row.SetRecord(record);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken,
            retryOnConflict: true);
    }

    /// <remarks>
    /// Records are ordered by <see cref="JobRunRecord.CompletedAt"/>, then by insertion order, both
    /// descending. The continuation token is the sort key of the last record on the page, so pages
    /// stay stable while new records arrive.
    /// </remarks>
    public Task<JobHistoryPage> QueryAsync(JobHistoryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.PageSize, nameof(query));
        PageKey? after = query.ContinuationToken is null ? null : PageKey.Parse(query.ContinuationToken);

        return database.ReadAsync(async db =>
        {
            IQueryable<HistoryRow> rows = db.History;
            if (query.JobName is { } jobName)
            {
                rows = rows.Where(h => h.JobName == jobName);
            }

            if (query.Outcome is { } outcome)
            {
                rows = rows.Where(h => h.Outcome == outcome);
            }

            if (query.From is { } from)
            {
                rows = rows.Where(h => h.CompletedAt >= from);
            }

            if (query.To is { } to)
            {
                rows = rows.Where(h => h.CompletedAt < to);
            }

            if (after is { } key)
            {
                DateTimeOffset completedAt = key.CompletedAt;
                long id = key.Id;
                rows = rows.Where(h => h.CompletedAt < completedAt || (h.CompletedAt == completedAt && h.Id < id));
            }

            List<HistoryRow> page = await rows
                .OrderByDescending(h => h.CompletedAt)
                .ThenByDescending(h => h.Id)
                .Take(query.PageSize + 1)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            string? continuationToken = null;
            if (page.Count > query.PageSize)
            {
                page.RemoveAt(page.Count - 1);
                continuationToken = new PageKey(page[^1].CompletedAt, page[^1].Id).ToString();
            }

            return new JobHistoryPage([.. page.Select(Mapping.ToRecord)], continuationToken);
        });
    }

    /// <remarks>
    /// The id of each job's newest record comes from a top-1 subquery per job name, which the
    /// database answers with one seek on the per-job index; then those records are loaded by id.
    /// (Selecting whole rows per job instead makes EF Core number every record by job, which reads
    /// and sorts all of history.)
    /// </remarks>
    public Task<IReadOnlyDictionary<string, JobRunRecord>> GetLatestAsync(CancellationToken cancellationToken) =>
        database.ReadAsync<IReadOnlyDictionary<string, JobRunRecord>>(async db =>
        {
            List<long> ids = await db.History
                .Select(h => h.JobName)
                .Distinct()
                .Select(name => db.History
                    .Where(h => h.JobName == name)
                    .OrderByDescending(h => h.CompletedAt)
                    .ThenByDescending(h => h.Id)
                    .Select(h => h.Id)
                    .First())
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            return (await db.History.Where(h => ids.Contains(h.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToDictionary(h => h.JobName, Mapping.ToRecord, StringComparer.Ordinal);
        });

    public Task<int> PurgeAsync(DateTimeOffset completedBefore, CancellationToken cancellationToken) =>
        database.ReadAsync(async db =>
        {
            int purged = 0;
            List<long> ids;
            do
            {
                ids = await db.History.Where(h => h.CompletedAt < completedBefore)
                    .OrderBy(h => h.Id).Select(h => h.Id).Take(EfJobEventStore.PurgeBatchSize)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (ids.Count > 0)
                {
                    purged += await db.History.Where(h => ids.Contains(h.Id))
                        .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            while (ids.Count == EfJobEventStore.PurgeBatchSize);

            return purged;
        });

    /// <summary>A record's place in the newest-first order.</summary>
    private readonly record struct PageKey(DateTimeOffset CompletedAt, long Id)
    {
        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{CompletedAt.UtcTicks}.{Id}");

        public static PageKey Parse(string token)
        {
            string[] parts = token.Split('.');
            if (parts.Length != 2
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long id))
            {
                throw new ArgumentException("The continuation token is not valid.", nameof(token));
            }

            return new PageKey(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
    }
}
