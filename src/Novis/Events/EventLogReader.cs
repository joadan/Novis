using Novis.Storage;

namespace Novis.Events;

/// <summary>
/// Follows the event log in position order on behalf of one poller, handling gaps: with concurrent
/// writers, position N+1 can become visible after N+2. When the next expected position is missing,
/// the reader holds back for <c>gapTimeout</c>; if the position still hasn't appeared by then, it is
/// treated as rolled back or purged and skipped.
/// </summary>
internal sealed class EventLogReader(IJobEventStore store, TimeProvider time, TimeSpan gapTimeout, int batchSize)
{
    private long? _gapAt;
    private long _gapSeenAt;

    /// <summary>The position of the last event returned.</summary>
    public long Position { get; private set; }

    /// <summary>Continues after <paramref name="position"/>.</summary>
    public void StartAfter(long position)
    {
        Position = position;
        _gapAt = null;
    }

    /// <summary>Returns the next events in position order, possibly none while waiting at a gap.</summary>
    public async Task<IReadOnlyList<JobEvent>> ReadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<JobEvent> events = await store.ReadAfterAsync(Position, batchSize, cancellationToken).ConfigureAwait(false);
        List<JobEvent> result = new(events.Count);

        foreach (JobEvent jobEvent in events)
        {
            if (jobEvent.Position <= Position)
            {
                continue; // defensive: a store returned something at or before our position
            }

            long expected = Position + 1;
            if (jobEvent.Position > expected)
            {
                if (_gapAt != expected)
                {
                    // A new gap: wait for the missing position to commit.
                    _gapAt = expected;
                    _gapSeenAt = time.GetTimestamp();
                    break;
                }

                if (time.GetElapsedTime(_gapSeenAt) < gapTimeout)
                {
                    break;
                }

                // Still missing after the timeout: rolled back or purged. Skip it.
            }

            _gapAt = null;
            result.Add(jobEvent);
            Position = jobEvent.Position;
        }

        return result;
    }
}
