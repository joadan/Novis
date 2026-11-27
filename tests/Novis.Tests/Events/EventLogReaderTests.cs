using Microsoft.Extensions.Time.Testing;

using Novis.Events;
using Novis.Storage;

namespace Novis.Tests.Events;

/// <summary>
/// The reader contract every store adapter relies on: with concurrent writers, positions can become
/// visible out of order. These tests simulate that with a log where positions are committed later.
/// </summary>
public sealed class EventLogReaderTests
{
    private static readonly TimeSpan GapTimeout = TimeSpan.FromSeconds(2);

    private readonly FakeTimeProvider _time = new();
    private readonly OutOfOrderLog _log = new();
    private readonly EventLogReader _reader;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public EventLogReaderTests() => _reader = new EventLogReader(_log, _time, GapTimeout, batchSize: 100);

    [Fact]
    public async Task Reads_in_order_and_holds_back_at_a_gap_until_it_fills()
    {
        _log.Commit(1, 2, 4, 5); // 3 is still in flight

        Assert.Equal(new long[] { 1L, 2L }, await ReadAsync());
        Assert.Empty(await ReadAsync());
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(await ReadAsync());

        _log.Commit(3);
        Assert.Equal(new long[] { 3L, 4L, 5L }, await ReadAsync());
        Assert.Equal(5, _reader.Position);
    }

    [Fact]
    public async Task Skips_a_gap_that_persists_past_the_timeout()
    {
        _log.Commit(1, 3); // 2 rolled back and never appears

        Assert.Equal(new long[] { 1L }, await ReadAsync());
        _time.Advance(GapTimeout - TimeSpan.FromMilliseconds(1));
        Assert.Empty(await ReadAsync());
        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(new long[] { 3L }, await ReadAsync());
    }

    [Fact]
    public async Task Each_new_gap_gets_its_own_timeout()
    {
        _log.Commit(1, 3, 5);

        Assert.Equal(new long[] { 1L }, await ReadAsync());
        _time.Advance(GapTimeout);
        Assert.Equal(new long[] { 3L }, await ReadAsync()); // gap at 2 skipped; a new gap at 4 starts waiting
        Assert.Empty(await ReadAsync());

        _log.Commit(4);
        Assert.Equal(new long[] { 4L, 5L }, await ReadAsync());
    }

    [Fact]
    public async Task Starting_after_a_position_reads_only_later_events()
    {
        _log.Commit(1, 2, 3);
        _reader.StartAfter(2);

        Assert.Equal(new long[] { 3L }, await ReadAsync());
    }

    private async Task<long[]> ReadAsync() => [.. (await _reader.ReadAsync(Ct)).Select(e => e.Position)];

    /// <summary>A log whose positions are committed (become visible) in any order.</summary>
    private sealed class OutOfOrderLog : IJobEventStore
    {
        private readonly SortedDictionary<long, JobEvent> _visible = [];

        public void Commit(params long[] positions)
        {
            foreach (long position in positions)
            {
                _visible[position] = new JobEvent { Position = position, Kind = JobEventKind.DefinitionsChanged, Timestamp = DateTimeOffset.UnixEpoch };
            }
        }

        public Task<IReadOnlyList<JobEvent>> ReadAfterAsync(long position, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JobEvent>>([.. _visible.Values.Where(e => e.Position > position).Take(limit)]);

        public Task<long> GetLastPositionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_visible.Count == 0 ? 0 : _visible.Keys.Max());

        public Task AppendOutputAsync(Guid runId, IReadOnlyList<JobRunOutput> batch, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(int Events, int Output)> PurgeAsync(DateTimeOffset eventsBefore, DateTimeOffset outputBefore, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
