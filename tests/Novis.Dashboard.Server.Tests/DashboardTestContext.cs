using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Novis.Dashboard.Server.Components;

namespace Novis.Dashboard.Server.Tests;

/// <summary>A bUnit context with the dashboard's services over a <see cref="FakeDashboardClient"/>, at a fixed UTC time.</summary>
public abstract class DashboardTestContext : BunitContext
{
    internal static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    internal FakeDashboardClient Client { get; } = new();

    internal FakeTimeProvider Time { get; } = new(Now);

    protected DashboardTestContext()
    {
        Services.AddSingleton<IJobDashboardClient>(Client);
        Services.AddSingleton<TimeProvider>(Time);
        Services.AddSingleton(Options.Create(new NovisDashboardOptions { DisplayTimeZone = TimeZoneInfo.Utc }));
        Services.AddScoped<DashboardData>();
        Services.AddScoped<LiveStatus>();
        Services.AddScoped<DialogState>();

        // Not interactive: pages render and handle clicks, but don't start their live loops (deterministic tests).
        Renderer.SetRendererInfo(new RendererInfo("Static", isInteractive: false));
    }

    internal static JobSummary Job(
        string name,
        string? cron = "0 0 7 * * *",
        string? timeZoneId = null,
        bool paused = false,
        bool orphaned = false,
        JobScheduleOverride? scheduleOverride = null,
        DateTimeOffset? nextRunAt = null,
        int maxAttempts = 1) =>
        new(
            new JobDefinition
            {
                Name = name,
                Cron = cron,
                TimeZoneId = timeZoneId,
                Queue = "default",
                Retry = maxAttempts > 1 ? new JobRetryPolicy(maxAttempts, TimeSpan.FromSeconds(10), 2, TimeSpan.FromMinutes(10)) : JobRetryPolicy.None,
            },
            new JobState { JobName = name, IsPaused = paused, NextRunAt = nextRunAt, ScheduleOverride = scheduleOverride },
            LastRun: null,
            IsOrphaned: orphaned);

    internal static JobRunRecord Record(string job, JobRunOutcome outcome, TimeSpan ago, JobError? error = null) => new()
    {
        RunId = Guid.NewGuid(),
        Attempt = 1,
        JobName = job,
        Queue = "default",
        ScheduledFor = Now - ago,
        StartedAt = Now - ago,
        CompletedAt = Now - ago + TimeSpan.FromSeconds(30),
        Outcome = outcome,
        WorkerId = "worker-a",
        Error = error,
    };

    internal static JobRun Running(string job, int attempt = 1) => new()
    {
        Id = Guid.NewGuid(),
        JobName = job,
        Queue = "default",
        ScheduledFor = Now.AddSeconds(-42),
        EnqueuedAt = Now.AddSeconds(-42),
        DueAt = Now.AddSeconds(-42),
        Attempt = attempt,
        Status = JobRunStatus.Running,
        WorkerId = "worker-a",
        LeaseId = Guid.NewGuid(),
        StartedAt = Now.AddSeconds(-42),
    };

    internal static JobServer Worker(string id, NovisRoles roles = NovisRoles.Worker) => new()
    {
        Id = id,
        Roles = roles,
        Queues = ["default"],
        JobNames = [],
        StartedAt = Now.AddHours(-1),
        LastHeartbeatAt = Now.AddSeconds(-3),
    };
}
