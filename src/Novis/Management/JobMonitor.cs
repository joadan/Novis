using Microsoft.Extensions.Options;

using Novis.Scheduling;
using Novis.Storage;

namespace Novis.Management;

/// <summary>The in-process <see cref="IJobMonitor"/>: reads the stores, computes nothing it doesn't have to.</summary>
internal sealed class JobMonitor(
    IJobStore store,
    IJobHistoryStore history,
    IOptions<NovisSchedulerOptions> schedulerOptions,
    TimeProvider time) : IJobMonitor
{
    internal const int MaxPreviewCount = 100;

    public async Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<JobDefinition> definitions = await store.GetDefinitionsAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, JobState> states = (await store.GetStatesAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.JobName, StringComparer.Ordinal);
        IReadOnlyDictionary<string, JobRunRecord> latest = await history.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<JobServer> servers = await store.GetServersAsync(cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = time.GetUtcNow();
        TimeSpan serverTimeout = schedulerOptions.Value.ServerTimeout;

        return
        [
            .. definitions
                .Where(d => states.ContainsKey(d.Name))
                .OrderBy(d => d.Name, StringComparer.Ordinal)
                .Select(d => new JobSummary(
                    d,
                    states[d.Name],
                    latest.GetValueOrDefault(d.Name),
                    IsOrphaned: !Servers.CanRun(servers, d.Name, now, serverTimeout))),
        ];
    }

    public async Task<JobSummary?> GetJobAsync(string jobName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);
        return (await GetJobsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(j => string.Equals(j.Definition.Name, jobName, StringComparison.Ordinal));
    }

    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken) =>
        store.GetActiveRunsAsync(jobName, cancellationToken);

    public Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken) =>
        history.QueryAsync(query, cancellationToken);

    public async Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        TimeSpan serverTimeout = schedulerOptions.Value.ServerTimeout;
        return [.. (await store.GetServersAsync(cancellationToken).ConfigureAwait(false)).Where(s => Servers.IsLive(s, now, serverTimeout))];
    }

    public SchedulePreview PreviewSchedule(string cron, string? timeZoneId, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxPreviewCount);

        if (string.IsNullOrWhiteSpace(cron))
        {
            return new SchedulePreview(ScheduleStatus.InvalidCron, "A cron expression is required.", []);
        }

        timeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? null : timeZoneId.Trim();
        (ScheduleStatus status, string? message) = CronSchedules.Validate(cron.Trim(), timeZoneId);
        return status == ScheduleStatus.Ok
            ? new SchedulePreview(ScheduleStatus.Ok, null, CronSchedules.GetOccurrences(new JobSchedule(cron.Trim(), timeZoneId), time.GetUtcNow(), count))
            : new SchedulePreview(status, message, []);
    }
}
