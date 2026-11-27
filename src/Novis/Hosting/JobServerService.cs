using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Jobs;
using Novis.Storage;

namespace Novis.Hosting;

/// <summary>
/// Registers this process as a <see cref="JobServer"/>, refreshes it every
/// <see cref="NovisOptions.HeartbeatInterval"/>, and removes it on shutdown.
/// </summary>
internal sealed partial class JobServerService(
    IJobStore store,
    JobCatalog catalog,
    IOptions<NovisOptions> novis,
    IOptions<NovisWorkerOptions> worker,
    TimeProvider time,
    ILogger<JobServerService> logger) : BackgroundService
{
    private readonly NovisOptions _novis = novis.Value;
    private bool _registered;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_novis.Roles == NovisRoles.None)
        {
            return;
        }

        if (_novis.HeartbeatInterval <= TimeSpan.Zero)
        {
            throw new OptionsValidationException(nameof(NovisOptions.HeartbeatInterval), typeof(NovisOptions), [$"{nameof(NovisOptions)}.{nameof(NovisOptions.HeartbeatInterval)} must be positive."]);
        }

        bool isWorker = _novis.Roles.HasFlag(NovisRoles.Worker);
        JobServer server = new()
        {
            Id = _novis.ServerId,
            HostName = Environment.MachineName,
            Roles = _novis.Roles,
            Queues = isWorker ? [.. worker.Value.Queues] : [],
            JobNames = isWorker ? catalog.Names : [],
            StartedAt = time.GetUtcNow(),
            LastHeartbeatAt = time.GetUtcNow(),
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await store.UpsertServerAsync(server with { LastHeartbeatAt = time.GetUtcNow() }, stoppingToken).ConfigureAwait(false);
                _registered = true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A missed heartbeat is retried; the server only counts as gone after ServerTimeout.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogHeartbeatFailed(logger, ex, _novis.ServerId);
            }

            try
            {
                await Task.Delay(_novis.HeartbeatInterval, time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        if (!_registered)
        {
            return;
        }

        try
        {
            await store.RemoveServerAsync(_novis.ServerId, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // If this fails, the scheduler removes the server once it goes stale.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogUnregisterFailed(logger, ex, _novis.ServerId);
        }
    }

    [LoggerMessage(2200, LogLevel.Warning, "Server heartbeat for {ServerId} failed; retrying.")]
    private static partial void LogHeartbeatFailed(ILogger logger, Exception exception, string serverId);

    [LoggerMessage(2201, LogLevel.Warning, "Removing server {ServerId} on shutdown failed; it will be removed once stale.")]
    private static partial void LogUnregisterFailed(ILogger logger, Exception exception, string serverId);
}
