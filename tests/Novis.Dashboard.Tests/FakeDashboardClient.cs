using System.Runtime.CompilerServices;

namespace Novis.Dashboard.Tests;

/// <summary>An <see cref="IJobDashboardClient"/> over in-memory lists that records the commands it gets.</summary>
internal sealed class FakeDashboardClient : IJobDashboardClient
{
    public List<JobSummary> Jobs { get; } = [];
    public List<JobRun> ActiveRuns { get; } = [];
    public List<JobRunRecord> History { get; } = [];
    public List<JobServer> Servers { get; } = [];
    public List<JobRunOutput> Output { get; } = [];
    public List<DateTimeOffset> NextRuns { get; } = [];
    public List<string> Commands { get; } = [];
    public EnqueueResult TriggerResult { get; set; } = EnqueueResult.Enqueued;

    public Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<JobSummary>>([.. Jobs]);

    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobRun>>([.. ActiveRuns.Where(r => jobName is null || r.JobName == jobName)]);

    public Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(new JobHistoryPage(
            [.. History
                .Where(r => (query.JobName is null || r.JobName == query.JobName) && (query.From is null || r.CompletedAt >= query.From))
                .OrderByDescending(r => r.CompletedAt)
                .Take(query.PageSize)],
            null));

    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<JobServer>>([.. Servers]);

    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobRunOutput>>([.. Output.Where(o => o.RunId == runId && o.Sequence > afterSequence).Take(limit)]);

    public Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId, int count, CancellationToken cancellationToken) =>
        Task.FromResult(new SchedulePreview(ScheduleStatus.Ok, null, [.. NextRuns.Take(count)]));

    public Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken)
    {
        Commands.Add($"trigger {jobName}");
        return Task.FromResult(new TriggerResult(TriggerResult, TriggerResult == EnqueueResult.Enqueued ? Guid.NewGuid() : null));
    }

    public Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken) => SetPaused(jobName, true);

    public Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken) => SetPaused(jobName, false);

    public Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken)
    {
        Commands.Add($"cancel {runId}");
        return Task.FromResult(true);
    }

    public Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken)
    {
        Commands.Add($"remove {jobName}");
        Jobs.RemoveAll(j => j.Definition.Name == jobName);
        return Task.FromResult(true);
    }

    public async IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        yield break;
    }

    private Task<bool> SetPaused(string jobName, bool paused)
    {
        Commands.Add($"{(paused ? "pause" : "resume")} {jobName}");
        int index = Jobs.FindIndex(j => j.Definition.Name == jobName);
        Jobs[index] = Jobs[index] with { State = Jobs[index].State with { IsPaused = paused } };
        return Task.FromResult(true);
    }
}
