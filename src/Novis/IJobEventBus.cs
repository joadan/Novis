namespace Novis;

/// <summary>
/// Publishes notifications about jobs and runs, for the dashboard's live updates and SSE.
/// Events are hints, not the source of truth: delivery is best effort, so subscribers that miss
/// events re-read state through <see cref="IJobMonitor"/>.
/// </summary>
/// <remarks>The default implementation is in-process; a cross-process one can come later.</remarks>
public interface IJobEventBus
{
    /// <summary>Publishes an event to current subscribers. Must not block on slow subscribers.</summary>
    ValueTask PublishAsync(JobEvent jobEvent, CancellationToken cancellationToken);

    /// <summary>Streams events published from now until <paramref name="cancellationToken"/> is signalled.</summary>
    IAsyncEnumerable<JobEvent> SubscribeAsync(CancellationToken cancellationToken);
}

/// <summary>A notification about a job or run.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="JobName">The job concerned; <see langword="null"/> for <see cref="JobEventKind.DefinitionsChanged"/> and <see cref="JobEventKind.ServersChanged"/>.</param>
/// <param name="RunId">The run concerned, for run events.</param>
/// <param name="Outcome">The attempt's outcome, for <see cref="JobEventKind.RunCompleted"/>.</param>
/// <param name="Timestamp">When it happened.</param>
public sealed record JobEvent(
    JobEventKind Kind,
    string? JobName,
    Guid? RunId,
    JobRunOutcome? Outcome,
    DateTimeOffset Timestamp);

/// <summary>What a <see cref="JobEvent"/> reports.</summary>
public enum JobEventKind
{
    /// <summary>Job definitions were published or changed.</summary>
    DefinitionsChanged = 0,

    /// <summary>A job was paused.</summary>
    JobPaused = 1,

    /// <summary>A job was resumed.</summary>
    JobResumed = 2,

    /// <summary>A run was placed on its queue.</summary>
    RunEnqueued = 3,

    /// <summary>A worker started an attempt.</summary>
    RunStarted = 4,

    /// <summary>An attempt finished; see <see cref="JobEvent.Outcome"/>.</summary>
    RunCompleted = 5,

    /// <summary>Cancellation of a run was requested.</summary>
    RunCancellationRequested = 6,

    /// <summary>A job was removed through <see cref="IJobManager.RemoveJobAsync"/>.</summary>
    JobRemoved = 7,

    /// <summary>A server registered, shut down, or was removed as stale.</summary>
    ServersChanged = 8,
}
