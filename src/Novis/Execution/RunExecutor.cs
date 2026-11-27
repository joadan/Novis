using System.Collections.Concurrent;
using System.Diagnostics;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Jobs;
using Novis.Scheduling;
using Novis.Storage;

namespace Novis.Execution;

/// <summary>
/// Executes one claimed attempt: creates the job in its own DI scope, keeps the lease alive while
/// it runs, captures its live output, then records the attempt in history and completes or retries
/// the run.
/// </summary>
internal sealed partial class RunExecutor(
    JobCatalog catalog,
    IJobStore store,
    IJobHistoryStore history,
    IJobEventStore events,
    IServiceScopeFactory scopes,
    IOptions<NovisWorkerOptions> options,
    TimeProvider time,
    ILogger<RunExecutor> logger)
{
    private readonly NovisWorkerOptions _options = options.Value;
    private readonly ConcurrentDictionary<Guid, Action> _cancellers = new();

    /// <summary>
    /// Cancels a run executing in this process, as requested through the event log. The lease
    /// renewal delivers the same request later if this is missed.
    /// </summary>
    /// <returns><see langword="false"/> if the run isn't executing here.</returns>
    public bool TryCancel(Guid runId)
    {
        if (!_cancellers.TryGetValue(runId, out Action? cancel))
        {
            return false;
        }

        cancel();
        return true;
    }

    /// <param name="run">A run claimed by this process (it carries the lease id).</param>
    /// <param name="abortToken">
    /// Signalled when the host's shutdown grace period ends; the job is cancelled and the run is
    /// requeued as a new attempt.
    /// </param>
    public async Task ExecuteAsync(JobRun run, CancellationToken abortToken)
    {
        Guid leaseId = run.LeaseId ?? throw new ArgumentException("The run has not been claimed.", nameof(run));

        if (!catalog.TryGet(run.JobName, out JobRegistration? registration))
        {
            // Claims are filtered by the catalog's job names, so this means the two disagree.
            JobError error = new("Novis.JobNotRegistered", $"Job '{run.JobName}' is not registered in this process.", Details: null);
            await FinishAsync(run, leaseId, JobRunOutcome.Failed, startedAt: null, error, retryAt: null).ConfigureAwait(false);
            return;
        }

        if (run.CancellationRequested)
        {
            await FinishAsync(run, leaseId, JobRunOutcome.Cancelled, startedAt: null, error: null, retryAt: null).ConfigureAwait(false);
            return;
        }

        JobDefinition definition = registration.Definition;
        StopReason stopReason = new();
        using CancellationTokenSource stop = new();
        using CancellationTokenSource timeout = definition.Timeout is { } limit ? new(limit, time) : new();
        using CancellationTokenSource jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(abortToken, stop.Token, timeout.Token);
        using CancellationTokenSource leaseKeeping = new();

        DateTimeOffset startedAt = time.GetUtcNow();
        long startTimestamp = time.GetTimestamp();
        using Activity? activity = NovisInstrumentation.ActivitySource.StartActivity("novis.job.run");
        activity?.SetTag(NovisInstrumentation.JobNameTag, run.JobName);
        activity?.SetTag(NovisInstrumentation.RunIdTag, run.Id);
        activity?.SetTag(NovisInstrumentation.AttemptTag, run.Attempt);

        // Started before the output capture begins, so the flush loop's own logging isn't captured.
        RunOutputCollector? output = _options.CaptureOutput ? new(run, events, _options, time, logger) : null;
        using CancellationTokenSource outputFlushing = new();
        Task flushOutput = output?.RunFlushLoopAsync(outputFlushing.Token) ?? Task.CompletedTask;

        _cancellers[run.Id] = () =>
        {
            if (stopReason.TrySetCancelled())
            {
                LogCancellationRequested(logger, run.JobName, run.Id);
                try
                {
                    stop.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The attempt finished meanwhile.
                }
            }
        };

        Task keepLease = KeepLeaseAsync(run, leaseId, stopReason, stop, leaseKeeping.Token);
        Exception? exception = null;
        try
        {
            await RunJobAsync(registration, run, output, jobCancellation.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any exception from the job is its outcome, not ours to propagate.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            exception = ex;
        }
        finally
        {
            _cancellers.TryRemove(run.Id, out _);
            await leaseKeeping.CancelAsync().ConfigureAwait(false);
            await keepLease.ConfigureAwait(false);
            await outputFlushing.CancelAsync().ConfigureAwait(false);
            await flushOutput.ConfigureAwait(false);
            if (output is not null)
            {
                await output.FlushAsync(final: true).ConfigureAwait(false);
            }
        }

        TimeSpan duration = time.GetElapsedTime(startTimestamp);

        if (stopReason.Value == StopReason.LeaseLost)
        {
            // Someone else owns the run now (the scheduler recovered it); our result must not count.
            LogLeaseLost(logger, run.JobName, run.Id, run.Attempt);
            activity?.SetStatus(ActivityStatusCode.Error, "Lease lost");
            return;
        }

        DateTimeOffset completedAt = time.GetUtcNow();
        (JobRunOutcome outcome, DateTimeOffset? retryAt, JobError? jobError) = exception switch
        {
            null => (JobRunOutcome.Succeeded, (DateTimeOffset?)null, (JobError?)null),
            _ when stopReason.Value == StopReason.Cancelled => (JobRunOutcome.Cancelled, null, null),
            _ when timeout.IsCancellationRequested => (
                JobRunOutcome.TimedOut,
                RetryAt(definition, run.Attempt, completedAt),
                new JobError("Novis.Timeout", $"The run exceeded its timeout of {definition.Timeout}.", exception.ToString())),
            _ when abortToken.IsCancellationRequested => (JobRunOutcome.Cancelled, completedAt, null), // interrupted by shutdown: requeue
            _ => (
                JobRunOutcome.Failed,
                RetryAt(definition, run.Attempt, completedAt),
                new JobError(exception.GetType().FullName ?? exception.GetType().Name, exception.Message, exception.ToString())),
        };

        activity?.SetTag(NovisInstrumentation.OutcomeTag, outcome.ToString());
        if (outcome != JobRunOutcome.Succeeded)
        {
            activity?.SetStatus(ActivityStatusCode.Error, outcome.ToString());
        }

        KeyValuePair<string, object?>[] tags =
        [
            new(NovisInstrumentation.JobNameTag, run.JobName),
            new(NovisInstrumentation.OutcomeTag, outcome.ToString()),
        ];
        NovisInstrumentation.AttemptsCompleted.Add(1, tags);
        NovisInstrumentation.AttemptDuration.Record(duration.TotalSeconds, tags);

        if (exception is not null && outcome is JobRunOutcome.Failed or JobRunOutcome.TimedOut)
        {
            LogAttemptFailed(logger, exception, run.JobName, run.Id, run.Attempt, outcome, retryAt is not null);
        }
        else
        {
            LogAttemptFinished(logger, run.JobName, run.Id, run.Attempt, outcome, duration);
        }

        await FinishAsync(run, leaseId, outcome, startedAt, jobError, retryAt, completedAt).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates and runs the job in its own scope. Log entries written in this async flow, including
    /// from the job's constructor, are captured as run output; the capture ends when this returns.
    /// </summary>
    private async Task RunJobAsync(JobRegistration registration, JobRun run, RunOutputCollector? output, CancellationToken cancellationToken)
    {
        RunOutputLoggerProvider.Scope? capture = output is null ? null : RunOutputLoggerProvider.Capture(output);
        try
        {
            AsyncServiceScope scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                IJob job = registration.Create(scope.ServiceProvider);
                JobContext context = new()
                {
                    JobName = run.JobName,
                    RunId = run.Id,
                    Attempt = run.Attempt,
                    Queue = run.Queue,
                    ScheduledFor = run.ScheduledFor,
                    Trigger = run.Trigger,
                    ProgressSink = output is null ? null : output.ReportProgress,
                };
                await job.ExecuteAsync(context, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            capture?.Dispose();
        }
    }

    private static DateTimeOffset? RetryAt(JobDefinition definition, int attempt, DateTimeOffset now) =>
        RetryBackoff.CanRetry(definition.Retry, attempt) ? now + RetryBackoff.GetDelay(definition.Retry, attempt) : null;

    /// <summary>Records the attempt, then retries the run at <paramref name="retryAt"/> or completes it.</summary>
    private async Task FinishAsync(
        JobRun run,
        Guid leaseId,
        JobRunOutcome outcome,
        DateTimeOffset? startedAt,
        JobError? error,
        DateTimeOffset? retryAt,
        DateTimeOffset? completedAt = null)
    {
        // Not cancellable: the attempt is over and its result should land even during shutdown.
        CancellationToken none = CancellationToken.None;
        try
        {
            await history.RecordAsync(
                new JobRunRecord
                {
                    RunId = run.Id,
                    Attempt = run.Attempt,
                    JobName = run.JobName,
                    Queue = run.Queue,
                    Trigger = run.Trigger,
                    ScheduledFor = run.ScheduledFor,
                    StartedAt = startedAt,
                    CompletedAt = completedAt ?? time.GetUtcNow(),
                    Outcome = outcome,
                    WillRetry = retryAt is not null,
                    WorkerId = run.WorkerId,
                    Error = error,
                },
                none).ConfigureAwait(false);

            bool held = retryAt is { } dueAt
                ? await store.RetryAsync(run.Id, leaseId, dueAt, outcome, none).ConfigureAwait(false)
                : await store.CompleteAsync(run.Id, leaseId, outcome, none).ConfigureAwait(false);
            if (!held)
            {
                LogLeaseLostAtFinish(logger, run.JobName, run.Id, run.Attempt);
            }
        }
#pragma warning disable CA1031 // The lease will expire and the scheduler recovers the run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFinishFailed(logger, ex, run.JobName, run.Id, run.Attempt);
        }
    }

    /// <summary>
    /// Renews the lease every <see cref="NovisWorkerOptions.LeaseRenewalInterval"/> until
    /// <paramref name="cancellationToken"/> is signalled. Cancels the job when cancellation is
    /// requested or the lease is lost. Never throws.
    /// </summary>
    private async Task KeepLeaseAsync(JobRun run, Guid leaseId, StopReason stopReason, CancellationTokenSource stop, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_options.LeaseRenewalInterval, time, cancellationToken).ConfigureAwait(false);

                LeaseStatus status;
                try
                {
                    status = await store.RenewLeaseAsync(run.Id, leaseId, time.GetUtcNow() + _options.LeaseDuration, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // A failed renewal is retried; the lease only lapses after LeaseDuration.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogRenewFailed(logger, ex, run.JobName, run.Id);
                    continue;
                }

                if (status == LeaseStatus.Lost)
                {
                    stopReason.Set(StopReason.LeaseLost);
                    await stop.CancelAsync().ConfigureAwait(false);
                    return;
                }

                if (status == LeaseStatus.CancellationRequested && stopReason.TrySetCancelled())
                {
                    LogCancellationRequested(logger, run.JobName, run.Id);
                    await stop.CancelAsync().ConfigureAwait(false);
                    // Keep renewing while the job winds down, so the run isn't recovered meanwhile.
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Why the worker stopped the job, set from the lease-keeping loop.</summary>
    private sealed class StopReason
    {
        public const int None = 0;
        public const int Cancelled = 1;
        public const int LeaseLost = 2;

        private int _value;

        public int Value => Volatile.Read(ref _value);

        public bool TrySetCancelled() => Interlocked.CompareExchange(ref _value, Cancelled, None) == None;

        public void Set(int value) => Interlocked.Exchange(ref _value, value);
    }

    // ---- Logging --------------------------------------------------------------------------

    [LoggerMessage(2001, LogLevel.Information, "Run {RunId} of job {JobName} (attempt {Attempt}) finished: {Outcome} in {Duration}.")]
    private static partial void LogAttemptFinished(ILogger logger, string jobName, Guid runId, int attempt, JobRunOutcome outcome, TimeSpan duration);

    [LoggerMessage(2002, LogLevel.Error, "Run {RunId} of job {JobName} (attempt {Attempt}) {Outcome}; retrying: {Retry}.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, string jobName, Guid runId, int attempt, JobRunOutcome outcome, bool retry);

    [LoggerMessage(2003, LogLevel.Information, "Cancellation of run {RunId} of job {JobName} was requested.")]
    private static partial void LogCancellationRequested(ILogger logger, string jobName, Guid runId);

    [LoggerMessage(2004, LogLevel.Warning, "Lost the lease on run {RunId} of job {JobName} (attempt {Attempt}); its result is discarded.")]
    private static partial void LogLeaseLost(ILogger logger, string jobName, Guid runId, int attempt);

    [LoggerMessage(2005, LogLevel.Warning, "Lost the lease on run {RunId} of job {JobName} (attempt {Attempt}) while recording its result.")]
    private static partial void LogLeaseLostAtFinish(ILogger logger, string jobName, Guid runId, int attempt);

    [LoggerMessage(2006, LogLevel.Warning, "Renewing the lease on run {RunId} of job {JobName} failed; retrying.")]
    private static partial void LogRenewFailed(ILogger logger, Exception exception, string jobName, Guid runId);

    [LoggerMessage(2007, LogLevel.Error, "Recording the result of run {RunId} of job {JobName} (attempt {Attempt}) failed; the scheduler will recover it when the lease expires.")]
    private static partial void LogFinishFailed(ILogger logger, Exception exception, string jobName, Guid runId, int attempt);
}
