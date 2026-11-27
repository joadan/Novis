using System.Runtime.CompilerServices;
using System.Threading.Channels;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Storage;

namespace Novis.Events;

/// <summary>
/// The store-backed <see cref="IJobEventBus"/>: one poller per process reads the event log every
/// <see cref="NovisOptions.EventPollInterval"/> and fans events out to subscribers. Runs in processes
/// with the Worker or Dashboard role.
/// </summary>
internal sealed partial class JobEventBus(
    IJobEventStore store,
    IOptions<NovisOptions> options,
    TimeProvider time,
    ILogger<JobEventBus> logger) : BackgroundService, IJobEventBus
{
    /// <summary>How long the poller waits for a missing position before skipping it.</summary>
    internal static readonly TimeSpan GapTimeout = TimeSpan.FromSeconds(2);

    internal const int BatchSize = 500;
    internal const int SubscriberCapacity = 10_000;

    private readonly Lock _lock = new();
    private readonly List<Channel<JobEvent>> _subscribers = [];
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _position;

    /// <summary>The position of the last event delivered to subscribers.</summary>
    internal long Position
    {
        get
        {
            lock (_lock)
            {
                return _position;
            }
        }
    }

    /// <summary>Completes once the poller knows where the log ends and delivers new events.</summary>
    internal Task Started => _started.Task;

    public async IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await _started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

        Channel<JobEvent> channel = Channel.CreateBounded<JobEvent>(
            new BoundedChannelOptions(SubscriberCapacity) { SingleReader = true, SingleWriter = true });
        long livePosition;
        lock (_lock)
        {
            _subscribers.Add(channel);
            livePosition = _position;
        }

        try
        {
            // Catch up from the store up to where the live stream starts. The poller has already
            // resolved any gaps up to that position.
            long last = afterPosition ?? livePosition;
            while (last < livePosition)
            {
                IReadOnlyList<JobEvent> batch = await store.ReadAfterAsync(last, BatchSize, cancellationToken).ConfigureAwait(false);
                if (batch.Count == 0)
                {
                    break;
                }

                foreach (JobEvent jobEvent in batch)
                {
                    if (jobEvent.Position > livePosition)
                    {
                        break;
                    }

                    yield return jobEvent;
                    last = jobEvent.Position;
                }

                if (batch[^1].Position >= livePosition)
                {
                    break;
                }
            }

            await foreach (JobEvent jobEvent in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (jobEvent.Position > last)
                {
                    yield return jobEvent;
                    last = jobEvent.Position;
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                _subscribers.Remove(channel);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        NovisOptions novis = options.Value;
        if ((novis.Roles & (NovisRoles.Worker | NovisRoles.Dashboard)) == 0)
        {
            return;
        }

        if (novis.EventPollInterval <= TimeSpan.Zero)
        {
            throw new OptionsValidationException(nameof(NovisOptions.EventPollInterval), typeof(NovisOptions), [$"{nameof(NovisOptions)}.{nameof(NovisOptions.EventPollInterval)} must be positive."]);
        }

        EventLogReader reader = new(store, time, GapTimeout, BatchSize);
        while (!stoppingToken.IsCancellationRequested)
        {
            bool full = false;
            try
            {
                if (!_started.Task.IsCompleted)
                {
                    long start = await store.GetLastPositionAsync(stoppingToken).ConfigureAwait(false);
                    reader.StartAfter(start);
                    lock (_lock)
                    {
                        _position = start;
                    }

                    _started.TrySetResult();
                }
                else
                {
                    IReadOnlyList<JobEvent> events = await reader.ReadAsync(stoppingToken).ConfigureAwait(false);
                    Deliver(events);
                    full = events.Count == BatchSize;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed poll (store outage) is retried after the interval.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPollFailed(logger, ex);
            }

            if (!full)
            {
                try
                {
                    await Task.Delay(novis.EventPollInterval, time, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void Deliver(IReadOnlyList<JobEvent> events)
    {
        if (events.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            for (int i = _subscribers.Count - 1; i >= 0; i--)
            {
                Channel<JobEvent> subscriber = _subscribers[i];
                foreach (JobEvent jobEvent in events)
                {
                    if (!subscriber.Writer.TryWrite(jobEvent))
                    {
                        // Never block the poller on a slow subscriber; it re-subscribes from its last position.
                        subscriber.Writer.TryComplete(new InvalidOperationException(
                            $"The event subscriber fell more than {SubscriberCapacity} events behind; subscribe again after the last position received."));
                        _subscribers.RemoveAt(i);
                        LogSubscriberDropped(logger, SubscriberCapacity);
                        break;
                    }
                }
            }

            _position = events[^1].Position;
        }
    }

    [LoggerMessage(2300, LogLevel.Warning, "Reading the event log failed; retrying after the poll interval.")]
    private static partial void LogPollFailed(ILogger logger, Exception exception);

    [LoggerMessage(2301, LogLevel.Warning, "An event subscriber fell more than {Capacity} events behind and was dropped.")]
    private static partial void LogSubscriberDropped(ILogger logger, int capacity);
}
