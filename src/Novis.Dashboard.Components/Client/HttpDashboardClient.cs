using Novis.Client;

namespace Novis.Dashboard.Client;

/// <summary>
/// The <see cref="IJobDashboardClient"/> for a dashboard that runs apart from the store, such as the
/// WebAssembly dashboard in the browser: every call goes to the Novis HTTP API through
/// <see cref="INovisClient"/>. The API applies the error-detail setting itself.
/// </summary>
internal sealed class HttpDashboardClient(INovisClient client) : IJobDashboardClient
{
    public Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken) =>
        client.GetJobsAsync(cancellationToken);

    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken) =>
        client.GetActiveRunsAsync(jobName, cancellationToken);

    public Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken) =>
        client.GetHistoryAsync(query, cancellationToken);

    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken) =>
        client.GetServersAsync(cancellationToken);

    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken) =>
        client.GetOutputAsync(runId, afterSequence, limit, cancellationToken);

    public Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId, int count, CancellationToken cancellationToken) =>
        client.PreviewScheduleAsync(cron, timeZoneId, count, cancellationToken);

    public Task<IReadOnlyList<string>> GetTimeZoneIdsAsync(CancellationToken cancellationToken) =>
        client.GetTimeZoneIdsAsync(cancellationToken);

    public Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken) =>
        client.SetScheduleAsync(jobName, cron, timeZoneId, cancellationToken);

    public Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken) =>
        client.ResetScheduleAsync(jobName, cancellationToken);

    public Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken) =>
        client.TriggerAsync(jobName, cancellationToken);

    public Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken) =>
        client.PauseAsync(jobName, cancellationToken);

    public Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken) =>
        client.ResumeAsync(jobName, cancellationToken);

    public Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken) =>
        client.CancelRunAsync(runId, cancellationToken);

    public Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken) =>
        client.RemoveJobAsync(jobName, cancellationToken);

    public IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, CancellationToken cancellationToken) =>
        client.SubscribeAsync(afterPosition, cancellationToken);
}
