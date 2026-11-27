using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Novis.Events;
using Novis.Storage.InMemory;

namespace Novis.Tests.Events;

/// <summary>The store-backed bus in real time, polling an in-memory store every 20 ms.</summary>
public sealed class JobEventBusTests : IAsyncDisposable
{
    private static readonly TimeSpan RealTimeout = TimeSpan.FromSeconds(10);

    private readonly InMemoryJobStore _store = new();
    private readonly JobEventBus _bus;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public JobEventBusTests() =>
        _bus = new JobEventBus(
            _store.Events,
            Options.Create(new NovisOptions { EventPollInterval = TimeSpan.FromMilliseconds(20) }),
            TimeProvider.System,
            NullLogger<JobEventBus>.Instance);

    public async ValueTask DisposeAsync()
    {
        await _bus.StopAsync(CancellationToken.None);
        _bus.Dispose();
    }

    [Fact]
    public async Task New_subscriber_receives_only_events_written_after_it_subscribed()
    {
        await AddJobAsync("before");
        await StartAsync();

        Task<long[]> received = TakeAsync(afterPosition: null, count: 2);
        await WaitForSubscriberAsync();
        await AddJobAsync("after-1");
        await AddJobAsync("after-2");

        Assert.Equal(new long[] { 2L, 3L }, await received.WaitAsync(RealTimeout, Ct));
    }

    [Fact]
    public async Task Subscriber_from_a_position_catches_up_from_the_store_then_continues_live()
    {
        await AddJobAsync("one");
        await AddJobAsync("two");
        await AddJobAsync("three");
        await StartAsync();

        Task<long[]> received = TakeAsync(afterPosition: 1, count: 3);
        await WaitForSubscriberAsync();
        await AddJobAsync("four");

        Assert.Equal(new long[] { 2L, 3L, 4L }, await received.WaitAsync(RealTimeout, Ct));
    }

    private async Task StartAsync()
    {
        await _bus.StartAsync(Ct);
        await _bus.Started.WaitAsync(RealTimeout, Ct);
    }

    private Task AddJobAsync(string name) => _store.UpsertDefinitionsAsync([new JobDefinition { Name = name }], Ct);

    private async Task<long[]> TakeAsync(long? afterPosition, int count)
    {
        List<long> positions = [];
        using CancellationTokenSource done = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        try
        {
            await foreach (JobEvent jobEvent in _bus.SubscribeAsync(afterPosition, done.Token))
            {
                positions.Add(jobEvent.Position);
                if (positions.Count == count)
                {
                    await done.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException) when (positions.Count == count)
        {
        }

        return [.. positions];
    }

    /// <summary>Subscriptions register asynchronously; give the subscriber a moment to attach.</summary>
    private static Task WaitForSubscriberAsync() => Task.Delay(100);
}
