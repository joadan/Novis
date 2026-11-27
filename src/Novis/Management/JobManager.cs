using Microsoft.Extensions.Options;

using Novis.Scheduling;
using Novis.Storage;

namespace Novis.Management;

/// <summary>The in-process <see cref="IJobManager"/>: each command is one store write (plus its event).</summary>
internal sealed class JobManager(
    IJobStore store,
    IOptions<NovisSchedulerOptions> schedulerOptions,
    TimeProvider time) : IJobManager
{
    public async Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);

        if (await FindDefinitionAsync(jobName, cancellationToken).ConfigureAwait(false) is not { } definition)
        {
            return new TriggerResult(EnqueueResult.JobNotFound, null);
        }

        DateTimeOffset now = time.GetUtcNow();
        IReadOnlyList<JobServer> servers = await store.GetServersAsync(cancellationToken).ConfigureAwait(false);
        if (!Servers.CanRun(servers, jobName, now, schedulerOptions.Value.ServerTimeout))
        {
            return new TriggerResult(EnqueueResult.NoWorker, null);
        }

        JobRun run = new()
        {
            Id = Guid.CreateVersion7(now),
            JobName = jobName,
            Queue = definition.Queue,
            Trigger = JobRunTrigger.Manual,
            ScheduledFor = now,
            EnqueuedAt = now,
            DueAt = now,
        };
        EnqueueResult result = await store.TryEnqueueAsync(run, cancellationToken).ConfigureAwait(false);
        return new TriggerResult(result, result == EnqueueResult.Enqueued ? run.Id : null);
    }

    public Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken) =>
        store.SetPausedAsync(jobName, paused: true, cancellationToken);

    public Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken) =>
        store.SetPausedAsync(jobName, paused: false, cancellationToken);

    public Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken) =>
        store.RequestCancellationAsync(runId, cancellationToken);

    public Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken) =>
        store.DeleteDefinitionAsync(jobName, cancellationToken);

    /// <remarks>The new override replaces any previous one; a <see langword="null"/> part means "the job's own".</remarks>
    public async Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);
        cron = string.IsNullOrWhiteSpace(cron) ? null : cron.Trim();
        timeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? null : timeZoneId.Trim();

        if (cron is null && timeZoneId is null)
        {
            return new ScheduleChangeResult(ScheduleStatus.NothingToSet, "Give a cron expression, a time zone, or both; to go back to the job's own schedule, reset it.");
        }

        (ScheduleStatus status, string? message) = CronSchedules.Validate(cron, timeZoneId);
        if (status != ScheduleStatus.Ok)
        {
            return new ScheduleChangeResult(status, message);
        }

        if (await FindDefinitionAsync(jobName, cancellationToken).ConfigureAwait(false) is not { } definition)
        {
            return JobNotFound(jobName);
        }

        if (definition.Cron is null)
        {
            return new ScheduleChangeResult(ScheduleStatus.NotRecurring, $"Job '{jobName}' has no schedule in code or configuration; it only runs when triggered.");
        }

        JobScheduleOverride scheduleOverride = new() { Cron = cron, TimeZoneId = timeZoneId, SetAt = time.GetUtcNow() };
        return await store.SetScheduleOverrideAsync(jobName, scheduleOverride, cancellationToken).ConfigureAwait(false)
            ? new ScheduleChangeResult(ScheduleStatus.Ok)
            : JobNotFound(jobName);
    }

    public async Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobName);
        return await store.SetScheduleOverrideAsync(jobName, null, cancellationToken).ConfigureAwait(false)
            ? new ScheduleChangeResult(ScheduleStatus.Ok)
            : JobNotFound(jobName);
    }

    private async Task<JobDefinition?> FindDefinitionAsync(string jobName, CancellationToken cancellationToken) =>
        (await store.GetDefinitionsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(d => string.Equals(d.Name, jobName, StringComparison.Ordinal));

    private static ScheduleChangeResult JobNotFound(string jobName) =>
        new(ScheduleStatus.JobNotFound, $"No job is named '{jobName}'.");
}
