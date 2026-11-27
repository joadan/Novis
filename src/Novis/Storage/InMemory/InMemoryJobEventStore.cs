namespace Novis.Storage.InMemory;

/// <summary>
/// The <see cref="IJobEventStore"/> of an <see cref="InMemoryJobStore"/>: get it from
/// <see cref="InMemoryJobStore.Events"/>. The job store appends state events while holding its own
/// lock, so positions are assigned and become visible in order and readers never see a gap.
/// </summary>
public sealed class InMemoryJobEventStore : IJobEventStore
{
    private readonly Lock _lock = new();
    private readonly List<JobEvent> _events = [];
    private readonly List<JobRunOutput> _output = [];
    private long _lastPosition;
    private long _lastSequence;

    internal InMemoryJobEventStore()
    {
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobEvent>> ReadAfterAsync(long position, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            // Positions only grow, so the list is sorted; find the first event after the position.
            int start = FirstIndexAfter(_events, position, static e => e.Position);
            return Task.FromResult<IReadOnlyList<JobEvent>>(_events.GetRange(start, Math.Min(limit, _events.Count - start)));
        }
    }

    /// <inheritdoc />
    public Task<long> GetLastPositionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            return Task.FromResult(_lastPosition);
        }
    }

    /// <inheritdoc />
    public Task AppendOutputAsync(Guid runId, IReadOnlyList<JobRunOutput> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            foreach (JobRunOutput entry in batch)
            {
                _output.Add(entry with { RunId = runId, Sequence = ++_lastSequence });
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            int start = FirstIndexAfter(_output, afterSequence, static o => o.Sequence);
            return Task.FromResult<IReadOnlyList<JobRunOutput>>(
                [.. _output.Skip(start).Where(o => o.RunId == runId).Take(limit)]);
        }
    }

    /// <inheritdoc />
    public Task<(int Events, int Output)> PurgeAsync(DateTimeOffset eventsBefore, DateTimeOffset outputBefore, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            int events = _events.RemoveAll(e => e.Timestamp < eventsBefore);
            int output = _output.RemoveAll(o => o.Timestamp < outputBefore);
            return Task.FromResult((events, output));
        }
    }

    /// <summary>Appends a state event; called by <see cref="InMemoryJobStore"/> under its own lock.</summary>
    internal void Append(JobEvent jobEvent)
    {
        lock (_lock)
        {
            _events.Add(jobEvent with { Position = ++_lastPosition });
        }
    }

    private static int FirstIndexAfter<T>(List<T> items, long value, Func<T, long> key)
    {
        int low = 0;
        int high = items.Count;
        while (low < high)
        {
            int mid = low + ((high - low) / 2);
            if (key(items[mid]) <= value)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }
}
