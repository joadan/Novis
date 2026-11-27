namespace Novis;

/// <summary>
/// A unit of work run by Novis. Implementations are resolved from a fresh DI scope for every run
/// and are discovered at compile time through <see cref="RecurringJobAttribute"/>.
/// </summary>
public interface IJob
{
    /// <summary>Runs the job once.</summary>
    /// <param name="context">Information about the run being executed.</param>
    /// <param name="cancellationToken">
    /// Signalled when the run's timeout elapses, when cancellation is requested through
    /// <see cref="IJobManager.CancelRunAsync"/>, when the worker loses the run's lease, or when the
    /// host is shutting down and its shutdown timeout runs out (until then, a running job may finish;
    /// if it is cut off, the run is requeued).
    /// </param>
    Task ExecuteAsync(JobContext context, CancellationToken cancellationToken);
}
