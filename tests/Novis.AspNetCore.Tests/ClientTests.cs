using System.Net;

namespace Novis.AspNetCore.Tests;

/// <summary>The typed client against the real endpoints, with real jobs running.</summary>
public sealed class ClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lists_jobs_and_gets_one_or_null()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        IReadOnlyList<JobSummary> jobs = await host.Client.GetJobsAsync(Ct);
        Assert.Equal([FailingJob.Name, ImportJob.Name, NightlyReportJob.Name], jobs.Select(j => j.Definition.Name).Order(StringComparer.Ordinal));

        JobSummary report = Assert.IsType<JobSummary>(await host.Client.GetJobAsync(NightlyReportJob.Name, Ct));
        Assert.Equal("0 0 3 * * *", report.Definition.Cron);
        Assert.Equal("Builds the nightly report.", report.Definition.Description);
        Assert.Equal(new JobSchedule("0 0 3 * * *", null), report.Schedule); // computed on the client from the round-tripped records
        Assert.Equal(NightlyReportJob.Name, report.State.JobName);
        Assert.False(report.IsOrphaned);

        Assert.Null(await host.Client.GetJobAsync("missing", Ct));
    }

    [Fact]
    public async Task Run_now_runs_the_job_and_reports_output_events_and_history()
    {
        await using ApiHost host = await ApiHost.StartAsync();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        List<JobEvent> received = [];
        Task follow = FollowAsync(host, received, stop.Token);
        await Task.Delay(200, Ct); // let the stream connect before the run starts

        TriggerResult trigger = await host.Client.TriggerAsync(ImportJob.Name, Ct);
        Assert.Equal(EnqueueResult.Enqueued, trigger.Result);
        Guid runId = Assert.IsType<Guid>(trigger.RunId);

        JobRun running = await ApiHost.WaitForAsync("the run to start", async () =>
            (await host.Client.GetActiveRunsAsync(ImportJob.Name, Ct)).SingleOrDefault(r => r.Status == JobRunStatus.Running));
        Assert.Equal(runId, running.Id);
        Assert.Equal(JobRunTrigger.Manual, running.Trigger);
        Assert.Null(running.LeaseId); // the fencing token stays on the server

        IReadOnlyList<JobRunOutput> output = await ApiHost.WaitForAsync("the run's output", async () =>
            await host.Client.GetOutputAsync(runId, cancellationToken: Ct) is { Count: >= 2 } lines ? lines : null);
        Assert.Contains(output, o => o.Kind == JobRunOutputKind.Log && o.Message == "Importing 3 files");
        Assert.Contains(output, o => o.Kind == JobRunOutputKind.Progress && o.Percent == 40 && o.Message == "Imported 2 of 5 files");
        Assert.Empty(await host.Client.GetOutputAsync(runId, output.Max(o => o.Sequence), cancellationToken: Ct));

        Assert.Equal(EnqueueResult.AlreadyActive, (await host.Client.TriggerAsync(ImportJob.Name, Ct)).Result);

        host.Gate.Release();
        JobRunRecord record = await ApiHost.WaitForAsync("the run in history", async () =>
            (await host.Client.GetHistoryAsync(new JobHistoryQuery { JobName = ImportJob.Name }, Ct)).Items.SingleOrDefault());
        Assert.Equal((runId, JobRunOutcome.Succeeded, JobRunTrigger.Manual), (record.RunId, record.Outcome, record.Trigger));

        await ApiHost.WaitForAsync("the completion event", () => Task.FromResult(Snapshot(received).Any(e => e.Kind == JobEventKind.RunCompleted) ? (object)true : null));
        await stop.CancelAsync();
        await follow;

        JobEvent[] runEvents = [.. Snapshot(received).Where(e => e.RunId == runId)];
        Assert.Equal([JobEventKind.RunEnqueued, JobEventKind.RunStarted, JobEventKind.RunCompleted], runEvents.Select(e => e.Kind));
        Assert.Equal(JobRunOutcome.Succeeded, runEvents[^1].Outcome);
        Assert.All(runEvents, e => Assert.Equal(ImportJob.Name, e.JobName));
        Assert.Equal(Snapshot(received).Select(e => e.Position).Order(), Snapshot(received).Select(e => e.Position)); // in log order
    }

    [Fact]
    public async Task Subscribing_after_a_position_replays_only_what_came_after_it()
    {
        await using ApiHost host = await ApiHost.StartAsync();
        Assert.True(await host.Client.PauseAsync(NightlyReportJob.Name, Ct));
        Assert.True(await host.Client.ResumeAsync(NightlyReportJob.Name, Ct));
        Assert.True(await host.Client.PauseAsync(NightlyReportJob.Name, Ct));

        // From the start of the log: everything, up to the second pause.
        List<JobEvent> all = await TakeAsync(host, afterPosition: 0, events => events.Count(e => e.Kind == JobEventKind.JobPaused) == 2);
        Assert.Equal(all.Select(e => e.Position).Order(), all.Select(e => e.Position));
        JobEvent firstPause = all.First(e => e.Kind == JobEventKind.JobPaused);

        // After the first pause: only the resume and the second pause.
        List<JobEvent> after = await TakeAsync(host, firstPause.Position, events => events.Any(e => e.Kind == JobEventKind.JobPaused));
        Assert.All(after, e => Assert.True(e.Position > firstPause.Position));
        Assert.Equal([JobEventKind.JobResumed, JobEventKind.JobPaused], after.Where(e => e.JobName == NightlyReportJob.Name).Select(e => e.Kind));
    }

    [Fact]
    public async Task Cancelling_a_running_run_ends_it_as_cancelled()
    {
        await using ApiHost host = await ApiHost.StartAsync();
        Guid runId = (await host.Client.TriggerAsync(ImportJob.Name, Ct)).RunId!.Value;
        await ApiHost.WaitForAsync("the run to start", async () =>
            (await host.Client.GetActiveRunsAsync(cancellationToken: Ct)).SingleOrDefault(r => r.Status == JobRunStatus.Running));

        Assert.True(await host.Client.CancelRunAsync(runId, Ct));

        JobRunRecord record = await ApiHost.WaitForAsync("the cancelled run in history", async () =>
            (await host.Client.GetHistoryAsync(new JobHistoryQuery { Outcome = JobRunOutcome.Cancelled }, Ct)).Items.SingleOrDefault());
        Assert.Equal(runId, record.RunId);
        Assert.False(await host.Client.CancelRunAsync(runId, Ct)); // no longer active
        Assert.False(await host.Client.CancelRunAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Commands_on_an_unknown_job_say_so_without_throwing()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        Assert.Equal(new TriggerResult(EnqueueResult.JobNotFound, null), await host.Client.TriggerAsync("missing", Ct));
        Assert.False(await host.Client.PauseAsync("missing", Ct));
        Assert.False(await host.Client.ResumeAsync("missing", Ct));
        Assert.False(await host.Client.RemoveJobAsync("missing", Ct));
        Assert.Equal(ScheduleStatus.JobNotFound, (await host.Client.SetScheduleAsync("missing", "0 0 4 * * *", null, Ct)).Status);
        Assert.Equal(ScheduleStatus.JobNotFound, (await host.Client.ResetScheduleAsync("missing", Ct)).Status);
    }

    [Fact]
    public async Task Pause_resume_and_remove_change_the_job()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        Assert.True(await host.Client.PauseAsync(NightlyReportJob.Name, Ct));
        Assert.True((await host.Client.GetJobAsync(NightlyReportJob.Name, Ct))!.State.IsPaused);
        Assert.True(await host.Client.ResumeAsync(NightlyReportJob.Name, Ct));
        Assert.False((await host.Client.GetJobAsync(NightlyReportJob.Name, Ct))!.State.IsPaused);

        Assert.True(await host.Client.RemoveJobAsync(FailingJob.Name, Ct));
        Assert.DoesNotContain(await host.Client.GetJobsAsync(Ct), j => j.Definition.Name == FailingJob.Name);
    }

    [Fact]
    public async Task Schedule_changes_are_validated_applied_and_reset()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        ScheduleChangeResult invalid = await host.Client.SetScheduleAsync(NightlyReportJob.Name, "every day", null, Ct);
        Assert.Equal(ScheduleStatus.InvalidCron, invalid.Status);
        Assert.False(string.IsNullOrEmpty(invalid.Message));
        Assert.Equal(ScheduleStatus.UnknownTimeZone, (await host.Client.SetScheduleAsync(NightlyReportJob.Name, null, "Mars/Olympus_Mons", Ct)).Status);
        Assert.Equal(ScheduleStatus.NotRecurring, (await host.Client.SetScheduleAsync(ImportJob.Name, "0 0 4 * * *", null, Ct)).Status);

        Assert.True((await host.Client.SetScheduleAsync(NightlyReportJob.Name, "0 30 4 * * *", "Europe/Stockholm", Ct)).Succeeded);
        JobSummary edited = (await host.Client.GetJobAsync(NightlyReportJob.Name, Ct))!;
        Assert.True(edited.IsScheduleOverridden);
        Assert.Equal(new JobSchedule("0 30 4 * * *", "Europe/Stockholm"), edited.Schedule);

        Assert.True((await host.Client.ResetScheduleAsync(NightlyReportJob.Name, Ct)).Succeeded);
        Assert.False((await host.Client.GetJobAsync(NightlyReportJob.Name, Ct))!.IsScheduleOverridden);
    }

    [Fact]
    public async Task Previews_schedules_and_lists_time_zones()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        SchedulePreview preview = await host.Client.PreviewScheduleAsync("0 0 3 * * *", "Europe/Stockholm", 3, Ct);
        Assert.True(preview.IsValid);
        Assert.Equal(3, preview.Occurrences.Count);
        Assert.All(preview.Occurrences.Zip(preview.Occurrences.Skip(1)), p => Assert.True(p.Second > p.First));

        SchedulePreview invalid = await host.Client.PreviewScheduleAsync("nope", cancellationToken: Ct);
        Assert.Equal(ScheduleStatus.InvalidCron, invalid.Status);
        Assert.Empty(invalid.Occurrences);

        HttpRequestException tooMany = await Assert.ThrowsAsync<HttpRequestException>(() => host.Client.PreviewScheduleAsync("0 0 3 * * *", count: 101, cancellationToken: Ct));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("count must be between 1 and 100", tooMany.Message, StringComparison.Ordinal);

        IReadOnlyList<string> zones = await host.Client.GetTimeZoneIdsAsync(Ct);
        Assert.Contains("UTC", zones);
        Assert.Contains("Europe/Berlin", zones); // on Windows too, mapped from W. Europe Standard Time
    }

    [Fact]
    public async Task History_filters_and_pages_and_rejects_a_bad_token()
    {
        await using ApiHost host = await ApiHost.StartAsync();
        for (int i = 0; i < 3; i++)
        {
            await host.Client.TriggerAsync(FailingJob.Name, Ct);
            await ApiHost.WaitForAsync($"failed run {i + 1}", async () =>
                (await host.Client.GetHistoryAsync(new JobHistoryQuery { JobName = FailingJob.Name }, Ct)).Items.Count > i ? (object)true : null);
        }

        JobHistoryPage first = await host.Client.GetHistoryAsync(new JobHistoryQuery { Outcome = JobRunOutcome.Failed, PageSize = 2 }, Ct);
        JobHistoryPage second = await host.Client.GetHistoryAsync(new JobHistoryQuery { Outcome = JobRunOutcome.Failed, PageSize = 2, ContinuationToken = first.ContinuationToken }, Ct);
        Assert.Equal(2, first.Items.Count);
        Assert.Single(second.Items);
        Assert.Null(second.ContinuationToken);
        Assert.Equal(3, first.Items.Concat(second.Items).Select(r => r.RunId).Distinct().Count());
        Assert.Empty((await host.Client.GetHistoryAsync(new JobHistoryQuery { Outcome = JobRunOutcome.Succeeded }, Ct)).Items);
        Assert.Empty((await host.Client.GetHistoryAsync(new JobHistoryQuery { From = DateTimeOffset.UtcNow.AddMinutes(1) }, Ct)).Items);

        HttpRequestException bad = await Assert.ThrowsAsync<HttpRequestException>(() =>
            host.Client.GetHistoryAsync(new JobHistoryQuery { ContinuationToken = "nope" }, Ct));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public async Task Error_details_follow_the_environment_type_and_message_always_shown(string environment, bool details)
    {
        await using ApiHost host = await ApiHost.StartAsync(environment, api => api.AllowAnonymous = true);
        await host.Client.TriggerAsync(FailingJob.Name, Ct);

        JobRunRecord record = await ApiHost.WaitForAsync("the failed run", async () =>
            (await host.Client.GetHistoryAsync(new JobHistoryQuery { JobName = FailingJob.Name }, Ct)).Items.SingleOrDefault());
        JobError error = Assert.IsType<JobError>(record.Error);
        Assert.Equal(typeof(InvalidOperationException).FullName, error.Type);
        Assert.Equal("The supplier API answered 503.", error.Message);
        Assert.Equal(details, error.Details is not null);

        JobError last = Assert.IsType<JobError>((await host.Client.GetJobAsync(FailingJob.Name, Ct))!.LastRun?.Error);
        Assert.Equal(details, last.Details is not null);
    }

    [Fact]
    public async Task Lists_live_servers()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        JobServer server = Assert.Single(await host.Client.GetServersAsync(Ct));
        Assert.Equal(NovisRoles.All, server.Roles);
        Assert.Contains(ImportJob.Name, server.JobNames);
    }

    private static async Task FollowAsync(ApiHost host, List<JobEvent> into, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (JobEvent jobEvent in host.Client.SubscribeAsync(cancellationToken: cancellationToken))
            {
                lock (into)
                {
                    into.Add(jobEvent);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static JobEvent[] Snapshot(List<JobEvent> events)
    {
        lock (events)
        {
            return [.. events];
        }
    }

    /// <summary>Subscribes after <paramref name="afterPosition"/> and collects events until <paramref name="done"/> says so.</summary>
    private static async Task<List<JobEvent>> TakeAsync(ApiHost host, long afterPosition, Func<List<JobEvent>, bool> done)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        List<JobEvent> events = [];
        await foreach (JobEvent jobEvent in host.Client.SubscribeAsync(afterPosition, timeout.Token))
        {
            events.Add(jobEvent);
            if (done(events))
            {
                break;
            }
        }

        return events;
    }
}
