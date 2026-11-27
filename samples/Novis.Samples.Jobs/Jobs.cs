using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Novis.Samples.Jobs;

/// <summary>Registers the sample jobs and the queues they use.</summary>
public static class SampleJobs
{
    /// <summary>Adds the jobs; for a process with the Worker role.</summary>
    public static NovisBuilder AddSampleJobs(this NovisBuilder novis)
    {
        novis.Services.Configure<NovisWorkerOptions>(o =>
        {
            o.Queues.Add("mail");
            o.Queues.Add("integrations");
            o.Queues.Add("maintenance");
        });

        return novis
            .AddJob<RefreshExchangeRatesJob>()
            .AddJob<SendDigestEmailsJob>()
            .AddJob<SyncProductCatalogJob>()
            .AddJob<PurgeExpiredSessionsJob>()
            .AddJob<SendSalesReportJob>()
            .AddJob<RebuildSearchIndexJob>();
    }
}

// Sample jobs, kept short so the dashboard has something to show within a minute.

[RecurringJob("*/30 * * * * *", Name = "refresh-exchange-rates", Description = "Fetches currency rates", MaxAttempts = 3, TimeoutSeconds = 120)]
public sealed class RefreshExchangeRatesJob(ILogger<RefreshExchangeRatesJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        const int pairs = 164;
        logger.LogInformation("Starting refresh for {Pairs} currency pairs", pairs);
        for (int done = 0; done < pairs; done += 12)
        {
            await Task.Delay(800, cancellationToken);
            int fetched = Math.Min(done + 12, pairs);
            context.ReportProgress(100.0 * fetched / pairs, $"Fetched {fetched} of {pairs} currency pairs");
            if (fetched % 48 == 0)
            {
                logger.LogInformation("Fetched {Fetched} of {Pairs} pairs", fetched, pairs);
            }
        }

        logger.LogInformation("Rates updated");
    }
}

[RecurringJob("0 * * * * *", Name = "send-digest-emails", Queue = "mail")]
public sealed class SendDigestEmailsJob(ILogger<SendDigestEmailsJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        await Task.Delay(1200, cancellationToken);
        logger.LogInformation("Sent {Count} digest emails", Random.Shared.Next(20, 80));
    }
}

[RecurringJob("*/20 * * * * *", Name = "sync-product-catalog", Queue = "integrations", MaxAttempts = 2)]
public sealed class SyncProductCatalogJob(ILogger<SyncProductCatalogJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Calling supplier API");
        await Task.Delay(2000, cancellationToken);
        if (Random.Shared.NextDouble() < 0.6)
        {
            logger.LogWarning("Supplier API answered 503");
            throw new HttpRequestException("503 Service Unavailable from supplier API");
        }

        logger.LogInformation("Synced {Count} products", Random.Shared.Next(900, 1100));
    }
}

[RecurringJob("*/15 * * * * *", Name = "purge-expired-sessions", Queue = "maintenance")]
public sealed class PurgeExpiredSessionsJob(ILogger<PurgeExpiredSessionsJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        for (int batch = 1; batch <= 5; batch++)
        {
            await Task.Delay(600, cancellationToken);
            context.ReportProgress(batch * 20, $"Deleted batch {batch} of 5");
        }

        logger.LogInformation("Purged expired sessions");
    }
}

// A schedule people tend to change: open it on the dashboard and press Edit schedule.
[RecurringJob("0 0 6 * * 1-5", Name = "send-sales-report", Queue = "mail", TimeZone = "Europe/Stockholm", Description = "Emails yesterday's sales figures")]
public sealed class SendSalesReportJob(ILogger<SendSalesReportJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        await Task.Delay(1500, cancellationToken);
        logger.LogInformation("Sales report sent to {Count} recipients", 12);
    }
}

[Job(Name = "rebuild-search-index", Queue = "maintenance", TimeoutSeconds = 300)]
public sealed class RebuildSearchIndexJob(ILogger<RebuildSearchIndexJob> logger) : IJob
{
    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Rebuilding the search index");
        for (int step = 1; step <= 20; step++)
        {
            await Task.Delay(1000, cancellationToken);
            context.ReportProgress(step * 5, $"Indexed {step * 500:N0} of 10,000 documents");
        }

        logger.LogInformation("Search index rebuilt");
    }
}
