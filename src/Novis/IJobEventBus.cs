namespace Novis;

/// <summary>
/// Streams the store's event log to subscribers in this process, for the dashboard's live updates
/// (SSE) and for workers reacting to commands. One poller per process reads the log; events are
/// written by the store together with the state change they describe.
/// </summary>
/// <remarks>
/// Events tell readers <em>what changed</em>; details come from the store. A subscriber that falls
/// further behind than the event retention should reload its view from <see cref="IJobMonitor"/>.
/// </remarks>
public interface IJobEventBus
{
    /// <summary>
    /// Streams events in position order until <paramref name="cancellationToken"/> is signalled.
    /// </summary>
    /// <param name="afterPosition">
    /// Start after this <see cref="JobEvent.Position"/> (for example an SSE <c>Last-Event-ID</c>),
    /// catching up from the store first; <see langword="null"/> to receive only new events.
    /// </param>
    /// <param name="cancellationToken">Ends the stream.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown from the stream if this subscriber fell so far behind that its buffer overflowed;
    /// subscribe again after the last position received.
    /// </exception>
    IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, CancellationToken cancellationToken);
}

/// <summary>An entry in the store's event log: a state change of a job, run, or server.</summary>
public sealed record JobEvent
{
    /// <summary>The event's place in the log; increases with every event, starting at 1.</summary>
    public required long Position { get; init; }

    /// <summary>What happened.</summary>
    public required JobEventKind Kind { get; init; }

    /// <summary>When it happened.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>The job concerned; <see langword="null"/> for <see cref="JobEventKind.DefinitionsChanged"/> and <see cref="JobEventKind.ServersChanged"/>.</summary>
    public string? JobName { get; init; }

    /// <summary>The run concerned, for run events.</summary>
    public Guid? RunId { get; init; }

    /// <summary>The attempt concerned, for run events.</summary>
    public int? Attempt { get; init; }

    /// <summary>The worker concerned, for <see cref="JobEventKind.RunStarted"/>.</summary>
    public string? WorkerId { get; init; }

    /// <summary>The attempt's outcome, for <see cref="JobEventKind.RunCompleted"/> and <see cref="JobEventKind.RunRetrying"/>.</summary>
    public JobRunOutcome? Outcome { get; init; }
}

/// <summary>What a <see cref="JobEvent"/> reports.</summary>
public enum JobEventKind
{
    /// <summary>Job definitions were added or changed.</summary>
    DefinitionsChanged = 0,

    /// <summary>A job was paused.</summary>
    JobPaused = 1,

    /// <summary>A job was resumed.</summary>
    JobResumed = 2,

    /// <summary>A run was placed on its queue (scheduled or triggered).</summary>
    RunEnqueued = 3,

    /// <summary>A worker claimed a run and started an attempt.</summary>
    RunStarted = 4,

    /// <summary>A run's last attempt ended and the run left the queue; see <see cref="JobEvent.Outcome"/>.</summary>
    RunCompleted = 5,

    /// <summary>Cancellation of a run was requested.</summary>
    RunCancellationRequested = 6,

    /// <summary>A job was removed through <see cref="IJobManager.RemoveJobAsync"/>.</summary>
    JobRemoved = 7,

    /// <summary>A server registered, shut down, or was removed as stale.</summary>
    ServersChanged = 8,

    /// <summary>An attempt ended (see <see cref="JobEvent.Outcome"/>) and the run is queued for another attempt.</summary>
    RunRetrying = 9,

    /// <summary>A job's schedule was overridden or reset in the dashboard; see <see cref="JobState.ScheduleOverride"/>.</summary>
    ScheduleChanged = 10,
}
