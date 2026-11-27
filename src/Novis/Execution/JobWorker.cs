using System.Collections.Concurrent;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Jobs;
using Novis.Storage;

namespace Novis.Execution;

/// <summary>
/// The Worker role: publishes this process's job definitions, then claims runs while it has free
/// capacity and executes each with <see cref="RunExecutor"/>.
/// </summary>
/// <remarks>
/// On shutdown the worker stops claiming and lets running attempts finish until the host's shutdown
/// timeout ends; then their cancellation token is signalled and they are requeued.
/// </remarks>
internal sealed partial class JobWorker : BackgroundService
{
    private readonly RunExecutor _executor;
    private readonly IJobEventBus _events;
    private readonly JobCatalog _catalog;
    private readonly IJobStore _store;
    private readonly NovisOptions _novis;
    private readonly NovisWorkerOptions _options;
    private readonly string[] _queues;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _abort = new();
    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    public JobWorker(
        RunExecutor executor,
        IJobEventBus events,
        JobCatalog catalog,
        IJobStore store,
        IOptions<NovisOptions> novis,
        IOptions<NovisWorkerOptions> options,
        TimeProvider time,
        ILogger<JobWorker> logger)
    {
        _executor = executor;
        _events = events;
        _catalog = catalog;
        _store = store;
        _novis = novis.Value;
        _options = options.Value;
        _time = time;
        _logger = logger;
        Validate(_options);
        _queues = [.. _options.Queues];
        _slots = new SemaphoreSlim(_options.MaxConcurrency, _options.MaxConcurrency);
    }

    /// <summary>The number of attempts executing now.</summary>
    internal int RunningCount => _running.Count;

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // The host's shutdown timeout ends the grace period for running attempts.
        await using CancellationTokenRegistration abortAtTimeout = cancellationToken.Register(static state => ((CancellationTokenSource)state!).Cancel(), _abort);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        _abort.Dispose();
        _slots.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_novis.Roles.HasFlag(NovisRoles.Worker))
        {
            return;
        }

        if (_catalog.Names.Count == 0)
        {
            LogNoJobs(_logger);
            return;
        }

        // Cancellation events keep flowing during the shutdown grace period, until running attempts end.
        using CancellationTokenSource watching = CancellationTokenSource.CreateLinkedTokenSource(_abort.Token);
        Task watch = WatchCancellationsAsync(watching.Token);
        try
        {
            if (await PublishDefinitionsAsync(stoppingToken).ConfigureAwait(false))
            {
                await ClaimLoopAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Task[] running = [.. _running.Values];
            if (running.Length > 0)
            {
                LogWaitingForRuns(_logger, running.Length);
                await Task.WhenAll(running).ConfigureAwait(false);
            }

            await watching.CancelAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Follows the event log for cancellation requests aimed at runs executing here (about
    /// <see cref="NovisOptions.EventPollInterval"/> instead of a lease renewal). Never throws.
    /// </summary>
    private async Task WatchCancellationsAsync(CancellationToken cancellationToken)
    {
        long? after = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await foreach (JobEvent jobEvent in _events.SubscribeAsync(after, cancellationToken).ConfigureAwait(false))
                {
                    after = jobEvent.Position;
                    if (jobEvent is { Kind: JobEventKind.RunCancellationRequested, RunId: { } runId })
                    {
                        _executor.TryCancel(runId);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A dropped subscription is resumed from the last position seen.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogWatchFailed(_logger, ex);
                try
                {
                    await Task.Delay(_options.PollInterval, _time, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <returns><see langword="false"/> if the host stopped first.</returns>
    private async Task<bool> PublishDefinitionsAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await _store.UpsertDefinitionsAsync(_catalog.Definitions, stoppingToken).ConfigureAwait(false);
                LogDefinitionsPublished(_logger, _catalog.Names.Count);
                return true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return false;
            }
#pragma warning disable CA1031 // A store outage at startup is retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPublishFailed(_logger, ex);
            }

            if (!await DelayAsync(_options.PollInterval, stoppingToken).ConfigureAwait(false))
            {
                return false;
            }
        }
    }

    private async Task ClaimLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Wait for one free slot, then take whatever else is free.
            try
            {
                await _slots.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            int reserved = 1;
            while (reserved < _options.MaxConcurrency && _slots.Wait(0))
            {
                reserved++;
            }

            IReadOnlyList<JobRun> claimed = [];
            try
            {
                claimed = await _store.ClaimAsync(
                    new RunClaimRequest(_novis.ServerId, _queues, _catalog.Names, reserved, _time.GetUtcNow(), _options.LeaseDuration),
                    stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _slots.Release(reserved);
                return;
            }
#pragma warning disable CA1031 // A failed claim is retried after the poll interval.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogClaimFailed(_logger, ex);
            }

            if (claimed.Count < reserved)
            {
                _slots.Release(reserved - claimed.Count);
            }

            foreach (JobRun run in claimed)
            {
                Start(run);
            }

            if (claimed.Count < reserved && !await DelayAsync(_options.PollInterval, stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private void Start(JobRun run)
    {
        // Register before starting, so a fast run can't remove itself before it's added.
        Task<Task> outer = new(() => ExecuteAndReleaseAsync(run));
        _running[run.Id] = outer.Unwrap();
        outer.Start(TaskScheduler.Default);
    }

    private async Task ExecuteAndReleaseAsync(JobRun run)
    {
        try
        {
            await _executor.ExecuteAsync(run, _abort.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The executor handles job failures; this is a last line of defence.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogExecutionFailed(_logger, ex, run.JobName, run.Id);
        }
        finally
        {
            _running.TryRemove(run.Id, out _);
            _slots.Release();
        }
    }

    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, _time, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    internal static void Validate(NovisWorkerOptions options)
    {
        List<string> failures = [];
        if (options.Queues.Count == 0)
        {
            failures.Add($"{nameof(NovisWorkerOptions)}.{nameof(options.Queues)} must not be empty.");
        }

        if (options.MaxConcurrency <= 0)
        {
            failures.Add($"{nameof(NovisWorkerOptions)}.{nameof(options.MaxConcurrency)} must be positive.");
        }

        if (options.PollInterval <= TimeSpan.Zero)
        {
            failures.Add($"{nameof(NovisWorkerOptions)}.{nameof(options.PollInterval)} must be positive.");
        }

        if (options.OutputFlushInterval <= TimeSpan.Zero || options.MaxOutputLinesPerFlush <= 0 || options.MaxOutputLinesPerRun <= 0)
        {
            failures.Add($"{nameof(NovisWorkerOptions)}.{nameof(options.OutputFlushInterval)}, {nameof(options.MaxOutputLinesPerFlush)} and {nameof(options.MaxOutputLinesPerRun)} must be positive.");
        }

        if (options.LeaseRenewalInterval <= TimeSpan.Zero || options.LeaseRenewalInterval >= options.LeaseDuration)
        {
            failures.Add($"{nameof(NovisWorkerOptions)}.{nameof(options.LeaseRenewalInterval)} must be positive and shorter than {nameof(options.LeaseDuration)}.");
        }

        if (failures.Count > 0)
        {
            throw new OptionsValidationException(nameof(NovisWorkerOptions), typeof(NovisWorkerOptions), failures);
        }
    }

    // ---- Logging --------------------------------------------------------------------------

    [LoggerMessage(2100, LogLevel.Information, "Published {Count} job definitions.")]
    private static partial void LogDefinitionsPublished(ILogger logger, int count);

    [LoggerMessage(2101, LogLevel.Error, "Publishing job definitions failed; retrying.")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception);

    [LoggerMessage(2102, LogLevel.Error, "Claiming runs failed; retrying after the poll interval.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception);

    [LoggerMessage(2103, LogLevel.Error, "Executing run {RunId} of job {JobName} failed unexpectedly.")]
    private static partial void LogExecutionFailed(ILogger logger, Exception exception, string jobName, Guid runId);

    [LoggerMessage(2104, LogLevel.Warning, "The Worker role is enabled but no jobs are registered; the worker is idle.")]
    private static partial void LogNoJobs(ILogger logger);

    [LoggerMessage(2105, LogLevel.Information, "Waiting for {Count} running attempts to finish before stopping.")]
    private static partial void LogWaitingForRuns(ILogger logger, int count);

    [LoggerMessage(2106, LogLevel.Warning, "Following the event log for cancellations failed; resuming. Lease renewal still delivers cancellations meanwhile.")]
    private static partial void LogWatchFailed(ILogger logger, Exception exception);
}
