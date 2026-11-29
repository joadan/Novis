using Novis.Storage;

namespace Novis.Dashboard.Client;

/// <summary>
/// The <see cref="IJobDashboardClient"/> for a dashboard hosted next to the store: calls the
/// in-process APIs directly. Used by the Blazor Server dashboard and by the docs site's demo, which
/// runs Novis in the browser.
/// </summary>
/// <remarks><c>showErrorDetails</c>: whether failed runs keep their exception details (stack traces).</remarks>
internal sealed class InProcessDashboardClient(
    IJobMonitor monitor,
    IJobManager manager,
    IJobEventBus events,
    IJobEventStore eventStore,
    bool showErrorDetails) : IJobDashboardClient
{
    private readonly bool _showErrorDetails = showErrorDetails;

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

    public Task<IReadOnlyList<string>> GetTimeZoneIdsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(TimeZoneIds.Value);

    public Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken) =>
        manager.SetScheduleAsync(jobName, cron, timeZoneId, cancellationToken);

    public Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken) =>
        manager.ResetScheduleAsync(jobName, cancellationToken);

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

    /// <summary>
    /// The machine's zones as IANA ids. Windows lists its own ids, which map to one IANA id each
    /// (W. Europe Standard Time to Europe/Berlin), so other IANA ids are typed rather than picked there.
    /// </summary>
    private static readonly Lazy<IReadOnlyList<string>> TimeZoneIds = new(static () =>
    {
        SortedSet<string> ids = new(StringComparer.Ordinal) { "UTC" };
        foreach (TimeZoneInfo zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (zone.HasIanaId)
            {
                ids.Add(zone.Id);
            }
            else if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out string? iana))
            {
                ids.Add(iana);
            }
        }

        return [.. ids];
    });

    private static JobRunRecord? Redact(JobRunRecord? record) =>
        record?.Error is { Details: not null } error ? record with { Error = error with { Details = null } } : record;
}
