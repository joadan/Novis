using System.Globalization;

namespace Novis.Storage.InMemory;

/// <summary>
/// An <see cref="IJobHistoryStore"/> that keeps records in process memory. Nothing is removed except
/// by <see cref="PurgeAsync"/>, so long-running hosts should purge on a schedule.
/// </summary>
public sealed class InMemoryJobHistoryStore : IJobHistoryStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid RunId, int Attempt), JobRunRecord> _records = [];

    /// <inheritdoc />
    public Task RecordAsync(JobRunRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            _records[(record.RunId, record.Attempt)] = record;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Records are ordered by <see cref="JobRunRecord.CompletedAt"/>, then <see cref="JobRunRecord.RunId"/>
    /// and <see cref="JobRunRecord.Attempt"/>, all descending. The continuation token is the sort key of
    /// the last record on the page, so pages stay stable while new records arrive.
    /// </remarks>
    public Task<JobHistoryPage> QueryAsync(JobHistoryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.PageSize, nameof(query));
        SortKey? after = query.ContinuationToken is null ? null : SortKey.Parse(query.ContinuationToken);
        cancellationToken.ThrowIfCancellationRequested();

        List<JobRunRecord> page;
        lock (_lock)
        {
            page = [.. _records.Values
                .Where(r => (query.JobName is null || r.JobName == query.JobName)
                    && (query.Outcome is null || r.Outcome == query.Outcome)
                    && (query.From is null || r.CompletedAt >= query.From)
                    && (query.To is null || r.CompletedAt < query.To)
                    && (after is null || SortKey.Of(r).CompareTo(after.Value) > 0))
                .OrderBy(SortKey.Of)
                .Take(query.PageSize + 1)];
        }

        string? continuationToken = null;
        if (page.Count > query.PageSize)
        {
            page.RemoveAt(page.Count - 1);
            continuationToken = SortKey.Of(page[^1]).ToString();
        }

        return Task.FromResult(new JobHistoryPage(page, continuationToken));
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, JobRunRecord>> GetLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            Dictionary<string, JobRunRecord> latest = _records.Values
                .GroupBy(r => r.JobName, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.MinBy(SortKey.Of)!, StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyDictionary<string, JobRunRecord>>(latest);
        }
    }

    /// <inheritdoc />
    public Task<int> PurgeAsync(DateTimeOffset completedBefore, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            List<(Guid, int)> keys = [.. _records.Where(e => e.Value.CompletedAt < completedBefore).Select(e => e.Key)];
            foreach ((Guid, int) key in keys)
            {
                _records.Remove(key);
            }

            return Task.FromResult(keys.Count);
        }
    }

    /// <summary>Newest-first ordering key; smaller sorts first.</summary>
    private readonly record struct SortKey(long CompletedAtUtcTicks, Guid RunId, int Attempt) : IComparable<SortKey>
    {
        public static SortKey Of(JobRunRecord record) => new(record.CompletedAt.UtcTicks, record.RunId, record.Attempt);

        public int CompareTo(SortKey other)
        {
            int result = other.CompletedAtUtcTicks.CompareTo(CompletedAtUtcTicks);
            if (result == 0)
            {
                result = other.RunId.CompareTo(RunId);
            }

            if (result == 0)
            {
                result = other.Attempt.CompareTo(Attempt);
            }

            return result;
        }

        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{CompletedAtUtcTicks}.{RunId:N}.{Attempt}");

        public static SortKey Parse(string token)
        {
            string[] parts = token.Split('.');
            if (parts.Length != 3
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
                || !Guid.TryParseExact(parts[1], "N", out Guid runId)
                || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int attempt))
            {
                throw new ArgumentException("The continuation token is not valid.", nameof(token));
            }

            return new SortKey(ticks, runId, attempt);
        }
    }
}
