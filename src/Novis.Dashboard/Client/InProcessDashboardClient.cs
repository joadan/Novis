using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Novis.Storage;

namespace Novis.Dashboard.Client;

/// <summary>
/// The <see cref="IJobDashboardClient"/> for a dashboard hosted next to the store: calls the
/// in-process APIs directly and applies the error-detail setting.
/// </summary>
internal sealed class InProcessDashboardClient(
    IJobMonitor monitor,
    IJobManager manager,
    IJobEventBus events,
    IJobEventStore eventStore,
    IOptions<NovisDashboardOptions> options,
    IHostEnvironment environment) : IJobDashboardClient
{
    private readonly bool _showErrorDetails = options.Value.ShowErrorDetails ?? environment.IsDevelopment();

    public async Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<JobSummary> jobs = await monitor.GetJobsAsync(cancellationToken).ConfigureAwait(false);
        return _showErrorDetails ? jobs : [.. jobs.Select(j => j with { LastRun = Redact(j.LastRun) })];
    }

    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken) =>
        monitor.GetActiveRunsAsync(jobName, cancellationToken);

    public async Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken)
    {
        JobHistoryPage page = await monitor.GetHistoryAsync(query, cancellationToken).ConfigureAwait(false);
        return _showErrorDetails ? page : page with { Items = [.. page.Items.Select(r => Redact(r)!)] };
    }

    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken) =>
        monitor.GetServersAsync(cancellationToken);

    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken) =>
        eventStore.GetOutputAsync(runId, afterSequence, limit, cancellationToken);

    public Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId, int count, CancellationToken cancellationToken) =>
        Task.FromResult(monitor.PreviewSchedule(cron, timeZoneId, count));

    public Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken) =>
        manager.TriggerAsync(jobName, cancellationToken);

    public Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken) =>
        manager.PauseAsync(jobName, cancellationToken);

    public Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken) =>
        manager.ResumeAsync(jobName, cancellationToken);

    public Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken) =>
        manager.CancelRunAsync(runId, cancellationToken);

    public Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken) =>
        manager.RemoveJobAsync(jobName, cancellationToken);

    public IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, CancellationToken cancellationToken) =>
        events.SubscribeAsync(afterPosition, cancellationToken);

    private static JobRunRecord? Redact(JobRunRecord? record) =>
        record?.Error is { Details: not null } error ? record with { Error = error with { Details = null } } : record;
}
