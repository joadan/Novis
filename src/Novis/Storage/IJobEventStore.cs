namespace Novis.Storage;

/// <summary>
/// The read side of the event log that <see cref="IJobStore"/> writes, plus the store for runs' live
/// output. An adapter ships both interfaces over the same storage, so every state change and its
/// event commit together.
/// </summary>
/// <remarks>
/// <para>
/// <b>Positions and gaps.</b> Positions increase with every event. With concurrent writers a
/// database may commit a higher position before a lower one, so a read can see position 7 while 6
/// appears only later, or never (a rolled-back transaction, or an event purged meanwhile). Readers
/// therefore must not treat a gap as final at once: Novis's poller holds back at a gap for a short
/// time and only then skips it. Adapters whose positions are assigned and committed in order (such
/// as the in-memory store) never produce gaps.
/// </para>
/// <para>Stores never read a clock for decisions; event and purge times come from callers or the store's time provider.</para>
/// </remarks>
public interface IJobEventStore
{
    /// <summary>Returns up to <paramref name="limit"/> events after <paramref name="position"/>, in position order.</summary>
    Task<IReadOnlyList<JobEvent>> ReadAfterAsync(long position, int limit, CancellationToken cancellationToken);

    /// <summary>Returns the highest position written so far, or 0 if the log is empty.</summary>
    Task<long> GetLastPositionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Appends live output of a run. Not atomic with any state change; losing a batch on a crash is
    /// acceptable. The store assigns <see cref="JobRunOutput.Sequence"/>.
    /// </summary>
    Task AppendOutputAsync(Guid runId, IReadOnlyList<JobRunOutput> batch, CancellationToken cancellationToken);

    /// <summary>
    /// Returns up to <paramref name="limit"/> output entries of a run after
    /// <paramref name="afterSequence"/>, in sequence order. A run page polls this to follow a run.
    /// </summary>
    Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken);

    /// <summary>Deletes events older than <paramref name="eventsBefore"/> and output older than <paramref name="outputBefore"/>.</summary>
    /// <returns>The number of events and output entries deleted.</returns>
    Task<(int Events, int Output)> PurgeAsync(DateTimeOffset eventsBefore, DateTimeOffset outputBefore, CancellationToken cancellationToken);
}
