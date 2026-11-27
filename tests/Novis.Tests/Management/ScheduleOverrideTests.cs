using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Novis.Jobs;
using Novis.Management;
using Novis.Scheduling;
using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis.Tests.Management;

public sealed class ScheduleOverrideTests
{
    private const string Stockholm = "Europe/Stockholm";
    private static readonly DateTimeOffset Start = new(2027, 3, 25, 12, 0, 0, TimeSpan.Zero); // a few days before DST starts

    private readonly FakeTimeProvider _time = new(Start);
    private readonly InMemoryJobStore _store;
    private readonly InMemoryJobHistoryStore _history = new();
    private readonly JobManager _manager;
    private readonly JobMonitor _monitor;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ScheduleOverrideTests()
    {
        _store = new InMemoryJobStore(_time);
        IOptions<NovisSchedulerOptions> options = Options.Create(new NovisSchedulerOptions());
        _manager = new JobManager(_store, options, _time);
        _monitor = new JobMonitor(_store, _history, options, _time);
    }

    // ---- Precedence -----------------------------------------------------------------------

    [Fact]
    public async Task Dashboard_override_beats_configuration_which_beats_the_attribute()
    {
        IConfiguration configuration = Configuration(("Novis:Jobs:WeekdayReportJob:Cron", "0 0 7 * * 1-5"));
        JobDefinition fromConfig = new JobCatalog([JobRegistration.FromAttribute<WeekdayReportJob>()], configuration).Definitions[0];
        Assert.Equal("0 0 7 * * 1-5", fromConfig.Cron);     // configuration over [RecurringJob("0 30 6 * * 1-5")]
        Assert.Equal(Stockholm, fromConfig.TimeZoneId);       // untouched keys keep the attribute's value
        await PublishAsync(fromConfig);

        JobSummary before = await JobAsync("WeekdayReportJob");
        Assert.Equal(new JobSchedule("0 0 7 * * 1-5", Stockholm), before.Schedule);
        Assert.False(before.IsScheduleOverridden);

        Assert.True((await _manager.SetScheduleAsync("WeekdayReportJob", "0 15 8 * * *", null, Ct)).Succeeded);
        JobSummary edited = await JobAsync("WeekdayReportJob");
        Assert.Equal(new JobSchedule("0 15 8 * * *", Stockholm), edited.Schedule);
        Assert.Equal(new JobSchedule("0 0 7 * * 1-5", Stockholm), edited.ConfiguredSchedule);
        Assert.True(edited.IsScheduleOverridden);
        Assert.Equal(Start, edited.State.ScheduleOverride?.SetAt);

        Assert.True((await _manager.ResetScheduleAsync("WeekdayReportJob", Ct)).Succeeded);
        JobSummary reset = await JobAsync("WeekdayReportJob");
        Assert.Equal(before.Schedule, reset.Schedule);
        Assert.False(reset.IsScheduleOverridden);
    }

    [Fact]
    public async Task Time_zone_only_override_keeps_the_job_cron()
    {
        await PublishAsync(Recurring("a", "0 0 9 * * *", Stockholm));

        Assert.True((await _manager.SetScheduleAsync("a", null, "America/New_York", Ct)).Succeeded);

        Assert.Equal(new JobSchedule("0 0 9 * * *", "America/New_York"), (await JobAsync("a")).Schedule);
    }

    // ---- Republishing ---------------------------------------------------------------------

    [Fact]
    public async Task Republishing_definitions_never_clobbers_the_override()
    {
        JobDefinition job = Recurring("a", "0 0 9 * * *");
        await PublishAsync(job);
        await _manager.SetScheduleAsync("a", "0 30 10 * * *", null, Ct);
        await AdvanceAsync("a", Start.AddHours(1));

        // A deploy republishes the definition, even with a different cron in code.
        await _store.UpsertDefinitionsAsync([job with { Cron = "0 0 6 * * *", Description = "new build" }], Ct);

        JobState state = await StateAsync("a");
        Assert.Equal("0 30 10 * * *", state.ScheduleOverride?.Cron);
        Assert.Equal(Start.AddHours(1), state.NextRunAt); // effective schedule unchanged: no reset
        Assert.Equal(new JobSchedule("0 30 10 * * *", null), (await JobAsync("a")).Schedule);
    }

    [Fact]
    public async Task Republishing_a_change_the_override_does_not_cover_resets_NextRunAt()
    {
        JobDefinition job = Recurring("a", "0 0 9 * * *");
        await PublishAsync(job);
        await _manager.SetScheduleAsync("a", null, Stockholm, Ct); // time zone only
        await AdvanceAsync("a", Start.AddHours(1));

        await _store.UpsertDefinitionsAsync([job with { Cron = "0 0 6 * * *" }], Ct);

        Assert.Null((await StateAsync("a")).NextRunAt);
        Assert.Equal(new JobSchedule("0 0 6 * * *", Stockholm), (await JobAsync("a")).Schedule);
    }

    // ---- Changes, events, NextRunAt -------------------------------------------------------

    [Fact]
    public async Task Set_and_reset_reset_NextRunAt_and_write_ScheduleChanged()
    {
        await PublishAsync(Recurring("a", "0 0 9 * * *"));
        long before = await _store.Events.GetLastPositionAsync(Ct);

        await AdvanceAsync("a", Start.AddHours(1));
        await _manager.SetScheduleAsync("a", "0 0 10 * * *", null, Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);

        await AdvanceAsync("a", Start.AddHours(2));
        await _manager.ResetScheduleAsync("a", Ct);
        Assert.Null((await StateAsync("a")).NextRunAt);

        Assert.True((await _manager.ResetScheduleAsync("a", Ct)).Succeeded); // nothing to reset: ok, no event

        IReadOnlyList<JobEvent> events = await _store.Events.ReadAfterAsync(before, 100, Ct);
        Assert.Equal([JobEventKind.ScheduleChanged, JobEventKind.ScheduleChanged], events.Select(e => e.Kind));
        Assert.All(events, e => Assert.Equal("a", e.JobName));
    }

    [Fact]
    public async Task Scheduler_follows_the_override_and_it_can_fix_a_broken_schedule_from_code()
    {
        await PublishAsync(Recurring("a", "not a cron"));
        JobScheduler scheduler = new(_store, _history, _store.Events, Options.Create(new NovisSchedulerOptions()), _time, NullLogger<JobScheduler>.Instance);

        await scheduler.TickAsync(Ct);
        Assert.Null((await StateAsync("a")).NextRunAt); // broken in code: never scheduled

        await _manager.SetScheduleAsync("a", "0 0 9 * * *", Stockholm, Ct);
        await scheduler.TickAsync(Ct);

        Assert.Equal(new DateTimeOffset(2027, 3, 26, 8, 0, 0, TimeSpan.Zero), (await StateAsync("a")).NextRunAt); // 09:00 CET
    }

    // ---- Validation -----------------------------------------------------------------------

    [Fact]
    public async Task Invalid_changes_are_refused_with_a_reason_and_change_nothing()
    {
        await PublishAsync(Recurring("a", "0 0 9 * * *"), new JobDefinition { Name = "manual" });
        long before = await _store.Events.GetLastPositionAsync(Ct);

        await AssertRefused(ScheduleStatus.InvalidCron, _manager.SetScheduleAsync("a", "0 0 9 * *", null, Ct)); // five fields: no seconds
        await AssertRefused(ScheduleStatus.InvalidCron, _manager.SetScheduleAsync("a", "every day", null, Ct));
        await AssertRefused(ScheduleStatus.UnknownTimeZone, _manager.SetScheduleAsync("a", null, "Mars/Olympus_Mons", Ct));
        await AssertRefused(ScheduleStatus.NothingToSet, _manager.SetScheduleAsync("a", " ", null, Ct));
        await AssertRefused(ScheduleStatus.JobNotFound, _manager.SetScheduleAsync("missing", "0 0 9 * * *", null, Ct));
        await AssertRefused(ScheduleStatus.JobNotFound, _manager.ResetScheduleAsync("missing", Ct));
        await AssertRefused(ScheduleStatus.NotRecurring, _manager.SetScheduleAsync("manual", "0 0 9 * * *", null, Ct));

        Assert.Null((await StateAsync("a")).ScheduleOverride);
        Assert.Null((await StateAsync("manual")).ScheduleOverride);
        Assert.Equal(before, await _store.Events.GetLastPositionAsync(Ct));
    }

    // ---- Preview --------------------------------------------------------------------------

    [Fact]
    public void Preview_follows_daylight_saving_in_the_time_zone()
    {
        SchedulePreview preview = _monitor.PreviewSchedule("0 0 9 * * *", Stockholm, 5);

        Assert.True(preview.IsValid);
        Assert.Equal(
            [
                new DateTimeOffset(2027, 3, 26, 8, 0, 0, TimeSpan.Zero), // 09:00 CET (UTC+1)
                new DateTimeOffset(2027, 3, 27, 8, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2027, 3, 28, 7, 0, 0, TimeSpan.Zero), // 09:00 CEST (UTC+2), clocks went forward that night
                new DateTimeOffset(2027, 3, 29, 7, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2027, 3, 30, 7, 0, 0, TimeSpan.Zero),
            ],
            preview.Occurrences);
    }

    [Fact]
    public void Preview_reports_invalid_input_and_limits_the_count()
    {
        Assert.Equal(ScheduleStatus.InvalidCron, _monitor.PreviewSchedule("61 * * * * *", null, 5).Status);
        Assert.Equal(ScheduleStatus.InvalidCron, _monitor.PreviewSchedule("", null, 5).Status);
        Assert.Equal(ScheduleStatus.UnknownTimeZone, _monitor.PreviewSchedule("0 * * * * *", "Nowhere", 5).Status);
        Assert.Empty(_monitor.PreviewSchedule("0 * * * * *", "Nowhere", 5).Occurrences);
        Assert.NotNull(_monitor.PreviewSchedule("0 * * * * *", "Nowhere", 5).Message);
        Assert.Equal(Start.AddMinutes(1), Assert.Single(_monitor.PreviewSchedule("0 * * * * *", null, 1).Occurrences));
        Assert.Throws<ArgumentOutOfRangeException>(() => _monitor.PreviewSchedule("0 * * * * *", null, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _monitor.PreviewSchedule("0 * * * * *", null, 101));
    }

    // ---- Helpers --------------------------------------------------------------------------

    private static JobDefinition Recurring(string name, string cron, string? timeZoneId = null) =>
        new() { Name = name, Cron = cron, TimeZoneId = timeZoneId };

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    /// <summary>Stores the definitions and registers a live worker that runs them.</summary>
    private async Task PublishAsync(params JobDefinition[] definitions)
    {
        await _store.UpsertDefinitionsAsync(definitions, Ct);
        await _store.UpsertServerAsync(
            new JobServer { Id = "worker", Roles = NovisRoles.All, JobNames = [.. definitions.Select(d => d.Name)], StartedAt = Start, LastHeartbeatAt = _time.GetUtcNow() },
            Ct);
    }

    private async Task AdvanceAsync(string job, DateTimeOffset next)
    {
        JobState state = await StateAsync(job);
        Assert.NotEqual(ScheduleAdvanceResult.Conflict, await _store.TryAdvanceAsync(new ScheduleAdvance(job, state.NextRunAt, next, null), Ct));
    }

    private async Task<JobState> StateAsync(string job) =>
        Assert.Single(await _store.GetStatesAsync(Ct), s => s.JobName == job);

    private async Task<JobSummary> JobAsync(string job) =>
        await _monitor.GetJobAsync(job, Ct) ?? throw new InvalidOperationException($"No job {job}.");

    private static async Task AssertRefused(ScheduleStatus expected, Task<ScheduleChangeResult> change)
    {
        ScheduleChangeResult result = await change;
        Assert.Equal(expected, result.Status);
        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrEmpty(result.Message));
    }
}
