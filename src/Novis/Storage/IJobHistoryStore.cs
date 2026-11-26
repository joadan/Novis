namespace Novis.Storage;

/// <summary>Stores finished attempts. Kept separate from <see cref="IJobStore"/> so history can live elsewhere and be pruned independently.</summary>
public interface IJobHistoryStore
{
    /// <summary>
    /// Inserts or replaces a record by <see cref="JobRunRecord.RunId"/> and
    /// <see cref="JobRunRecord.Attempt"/>. Idempotent, because a worker can crash between recording an
    /// attempt and completing the run in <see cref="IJobStore"/>.
    /// </summary>
    Task RecordAsync(JobRunRecord record, CancellationToken cancellationToken);

    /// <summary>Returns a page of records, newest first.</summary>
    Task<JobHistoryPage> QueryAsync(JobHistoryQuery query, CancellationToken cancellationToken);

    /// <summary>Returns the newest record of each job, keyed by job name.</summary>
    Task<IReadOnlyDictionary<string, JobRunRecord>> GetLatestAsync(CancellationToken cancellationToken);

    /// <summary>Deletes records completed before <paramref name="completedBefore"/>.</summary>
    /// <returns>The number of records deleted.</returns>
    Task<int> PurgeAsync(DateTimeOffset completedBefore, CancellationToken cancellationToken);
}
