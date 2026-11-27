using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Novis.Scheduling;

/// <summary>Hosts the Scheduler role: polls <see cref="JobScheduler"/> until the host stops.</summary>
internal sealed partial class JobSchedulerService(
    IServiceProvider services,
    IOptions<NovisOptions> novis,
    IOptions<NovisSchedulerOptions> options,
    TimeProvider time,
    ILogger<JobSchedulerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!novis.Value.Roles.HasFlag(NovisRoles.Scheduler))
        {
            return;
        }

        // Resolved here rather than injected, so a process without the role never validates its options.
        JobScheduler scheduler = services.GetRequiredService<JobScheduler>();
        TimeSpan pollInterval = options.Value.PollInterval;

        while (!stoppingToken.IsCancellationRequested)
        {
            bool moreWork = false;
            try
            {
                moreWork = await scheduler.TickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed poll (for example a store outage) must not stop the scheduler.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPollFailed(logger, ex);
            }

            if (!moreWork)
            {
                try
                {
                    await Task.Delay(pollInterval, time, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    [LoggerMessage(1000, LogLevel.Error, "Scheduler poll failed; retrying after the poll interval.")]
    private static partial void LogPollFailed(ILogger logger, Exception exception);
}
