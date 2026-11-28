using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;

using Microsoft.Extensions.Logging;

using Novis.Dashboard.Server.Components;
using Novis.Dashboard.Server.Components.Pages;

namespace Novis.Dashboard.Server.Tests;

public sealed class JobPageTests : DashboardTestContext
{
    [Fact]
    public void Paused_job_explains_what_pausing_means_and_resumes()
    {
        Client.Jobs.Add(Job("refresh-exchange-rates", paused: true));
        IRenderedComponent<JobPage> page = RenderJob("refresh-exchange-rates");

        IElement banner = page.Find(".nv-alert-paused");
        Assert.Contains("Scheduling is paused.", banner.TextContent);
        Assert.Contains("missed occurrences are skipped", banner.TextContent);
        Assert.Contains("Run now still works", banner.TextContent);
        Assert.Contains("Paused · resumes from the next occurrence", page.Markup);

        banner.QuerySelector("button")!.Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".nv-alert-paused")));
        Assert.Equal(["resume refresh-exchange-rates"], Client.Commands);
        Assert.Contains("Pause scheduling", page.Find(".nv-actions").TextContent);
    }

    [Theory]
    [InlineData(EnqueueResult.Enqueued, "Run queued.")]
    [InlineData(EnqueueResult.NoWorker, "No worker can run this job right now.")]
    [InlineData(EnqueueResult.AlreadyActive, "A run is already queued or running")]
    public void Run_now_reports_what_happened(EnqueueResult result, string message)
    {
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        Client.TriggerResult = result;
        IRenderedComponent<JobPage> page = RenderJob("rebuild-search-index");

        page.FindAll(".nv-actions button").Single(b => b.TextContent.Contains("Run now", StringComparison.Ordinal)).Click();

        page.WaitForAssertion(() => Assert.Contains(message, page.Find("[role=status].nv-notice").TextContent));
        Assert.Equal(["trigger rebuild-search-index"], Client.Commands);
        Assert.DoesNotContain("Pause scheduling", page.Markup); // a job without a schedule has nothing to pause
    }

    [Fact]
    public async Task Run_queued_notice_goes_once_the_run_starts()
    {
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        IRenderedComponent<JobPage> page = RenderLiveJob("rebuild-search-index");

        ClickRunNow(page);
        page.WaitForAssertion(() => Assert.Equal("Run queued.", page.Find(".nv-notice").TextContent));

        // While the run waits, the notice is still true.
        await TickAsync(page, () => Assert.NotEmpty(page.FindAll("[aria-label='Queued run']")));
        Assert.Equal("Run queued.", page.Find(".nv-notice").TextContent);

        // A worker claims it: the live card takes over and the notice goes.
        JobRun queued = Assert.Single(Client.ActiveRuns);
        Client.ActiveRuns[0] = queued with { Status = JobRunStatus.Running, Attempt = 1, WorkerId = "worker-a", StartedAt = Now };
        Client.Publish(Event(JobEventKind.RunStarted, queued));

        await TickAsync(page, () => Assert.NotEmpty(page.FindAll(".nv-live-card")));
        Assert.Empty(page.FindAll(".nv-notice"));
    }

    [Fact]
    public async Task Run_queued_notice_goes_when_the_run_finished_unseen()
    {
        // A short run can start and finish between two reloads; the page never sees it running.
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        IRenderedComponent<JobPage> page = RenderLiveJob("rebuild-search-index");

        ClickRunNow(page);
        page.WaitForAssertion(() => Assert.Equal("Run queued.", page.Find(".nv-notice").TextContent));

        JobRun queued = Assert.Single(Client.ActiveRuns);
        Client.ActiveRuns.Clear();
        Client.History.Add(Record("rebuild-search-index", JobRunOutcome.Succeeded, TimeSpan.Zero) with { RunId = queued.Id });
        Client.Publish(Event(JobEventKind.RunCompleted, queued));

        await TickAsync(page, () => Assert.Empty(page.FindAll(".nv-notice")));
        Assert.Single(page.FindAll(".nv-runs-table tbody tr"));
    }

    [Fact]
    public async Task Other_notices_stay_when_the_queued_run_moves_on()
    {
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        IRenderedComponent<JobPage> page = RenderLiveJob("rebuild-search-index");

        ClickRunNow(page);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[aria-label='Queued run'] button")));
        page.Find("[aria-label='Queued run'] button").Click();
        page.WaitForAssertion(() => Assert.Equal("Cancellation requested.", page.Find(".nv-notice").TextContent));

        JobRun queued = Assert.Single(Client.ActiveRuns);
        Client.ActiveRuns.Clear();
        Client.Publish(Event(JobEventKind.RunCompleted, queued));

        await TickAsync(page, () => Assert.Empty(page.FindAll("[aria-label='Queued run']")));
        Assert.Equal("Cancellation requested.", page.Find(".nv-notice").TextContent);
    }

    [Fact]
    public void Run_without_reported_progress_shows_an_indeterminate_stripe_without_a_value()
    {
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        Client.ActiveRuns.Add(Running("rebuild-search-index"));

        IRenderedComponent<JobPage> page = RenderJob("rebuild-search-index");

        IElement bar = page.Find(".nv-live-card [role=progressbar]");
        Assert.Contains("nv-indeterminate", bar.ClassList);
        Assert.False(bar.HasAttribute("aria-valuenow"));
        Assert.Equal("No progress reported yet", bar.GetAttribute("aria-valuetext"));
        Assert.NotNull(bar.QuerySelector(".nv-progress-stripe"));
        Assert.Null(bar.QuerySelector(".nv-progress-fill"));
        Assert.Empty(page.FindAll(".nv-progress-value"));
        Assert.DoesNotContain("–", page.Find(".nv-live-card").TextContent);
    }

    [Fact]
    public void Reported_progress_shows_a_filled_bar_with_its_percentage()
    {
        JobRun run = Running("rebuild-search-index");
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        Client.ActiveRuns.Add(run);
        Client.Output.Add(new JobRunOutput { Sequence = 1, RunId = run.Id, Attempt = 1, Timestamp = Now, Kind = JobRunOutputKind.Progress, Percent = 37.6 });

        IRenderedComponent<JobPage> page = RenderJob("rebuild-search-index");

        IElement bar = page.Find(".nv-live-card [role=progressbar]");
        Assert.DoesNotContain("nv-indeterminate", bar.ClassList);
        Assert.Equal("38", bar.GetAttribute("aria-valuenow"));
        Assert.Equal("width: 37.6%", bar.QuerySelector(".nv-progress-fill")!.GetAttribute("style"));
        Assert.Equal("37%", page.Find(".nv-progress-value").TextContent);
    }

    [Fact]
    public void Running_attempt_shows_progress_output_and_can_be_cancelled()
    {
        JobRun run = Running("refresh-exchange-rates", attempt: 2);
        Client.Jobs.Add(Job("refresh-exchange-rates", maxAttempts: 3));
        Client.ActiveRuns.Add(run);
        Client.Output.AddRange([
            Line(run, 1, "From the first attempt", attempt: 1),
            Line(run, 2, "Starting refresh for 164 currency pairs"),
            Line(run, 3, "Rate provider slow (2.1 s)", LogLevel.Warning),
            new JobRunOutput { Sequence = 4, RunId = run.Id, Attempt = 2, Timestamp = Now, Kind = JobRunOutputKind.Progress, Percent = 68, Message = "Fetched 112 of 164 currency pairs" },
        ]);

        IRenderedComponent<JobPage> page = RenderJob("refresh-exchange-rates");

        IElement card = page.Find(".nv-live-card");
        Assert.Contains("attempt 2 of 3 · worker-a", card.TextContent.Squash());
        Assert.Contains("· 42 s", card.TextContent);
        Assert.Contains("Fetched 112 of 164 currency pairs", card.TextContent);
        Assert.Equal(
            [("INF", "Starting refresh for 164 currency pairs"), ("WRN", "Rate provider slow (2.1 s)")],
            page.FindAll(".nv-log-line").Select(l => (l.Children[1].TextContent, l.Children[2].TextContent)));
        Assert.Equal("10:00:00.000", page.Find(".nv-log-time").TextContent);

        card.QuerySelectorAll("button").Single(b => b.TextContent.Contains("Cancel run", StringComparison.Ordinal)).Click();
        page.WaitForAssertion(() => Assert.Equal([$"cancel {run.Id}"], Client.Commands));
    }

    [Fact]
    public void Shows_last_error_with_details_only_when_the_client_returns_them()
    {
        Client.Jobs.Add(Job("sync-product-catalog"));
        Client.History.Add(Record("sync-product-catalog", JobRunOutcome.Failed, TimeSpan.FromMinutes(5),
            new JobError("System.Net.Http.HttpRequestException", "503 from supplier API", "   at Supplier.Sync()")));
        Client.History.Add(Record("sync-product-catalog", JobRunOutcome.Failed, TimeSpan.FromMinutes(25),
            new JobError("System.Net.Http.HttpRequestException", "older", null)));

        IRenderedComponent<JobPage> page = RenderJob("sync-product-catalog");

        IElement error = page.Find(".nv-error-box");
        Assert.Contains("HttpRequestException", error.TextContent);
        Assert.Contains("503 from supplier API", error.TextContent);
        Assert.Equal("   at Supplier.Sync()", error.QuerySelector("pre")!.TextContent);
        Assert.Equal(2, page.FindAll(".nv-runs-table tbody tr").Count);
    }

    [Fact]
    public void Side_column_shows_schedule_source_next_runs_and_policies()
    {
        Client.Jobs.Add(Job("refresh-exchange-rates", "0 0 * * * *", maxAttempts: 3));
        Client.NextRuns.AddRange([Now.AddMinutes(60), Now.AddMinutes(120), Now.AddMinutes(180)]);
        Client.History.AddRange([
            Record("refresh-exchange-rates", JobRunOutcome.Succeeded, TimeSpan.FromHours(1)),
            Record("refresh-exchange-rates", JobRunOutcome.Succeeded, TimeSpan.FromHours(2)),
        ]);

        IRenderedComponent<JobPage> page = RenderJob("refresh-exchange-rates");

        Assert.Equal("Every hour, on the hour", page.Find(".nv-schedule-text").TextContent);
        Assert.Contains("From code: [RecurringJob]", page.Find(".nv-source").TextContent.Squash());
        Assert.Equal(
            [("Today 11:00", "in 1 h"), ("Today 12:00", "in 2 h"), ("Today 13:00", "in 3 h")],
            page.FindAll(".nv-next-list li").Select(li => (li.Children[0].TextContent, li.Children[1].TextContent)));
        Assert.Contains("3 attempts, 10 s → 10 min", page.Find(".nv-policies").TextContent);
        Assert.Contains("median 30 s", page.Markup);
    }

    [Fact]
    public void Unknown_job_says_so()
    {
        IRenderedComponent<JobPage> page = RenderJob("missing");

        Assert.Contains("There's no job with this name", page.Markup);
    }

    private IRenderedComponent<JobPage> RenderJob(string name) =>
        Render<JobPage>(parameters => parameters.Add(p => p.Name, name));

    /// <summary>Renders the page interactive, so it follows events and ticks with <see cref="DashboardTestContext.Time"/>.</summary>
    private IRenderedComponent<JobPage> RenderLiveJob(string name)
    {
        Renderer.SetRendererInfo(new RendererInfo("Server", isInteractive: true));
        return RenderJob(name);
    }

    private static void ClickRunNow(IRenderedComponent<JobPage> page) =>
        page.FindAll(".nv-actions button").Single(b => b.TextContent.Contains("Run now", StringComparison.Ordinal)).Click();

    /// <summary>
    /// Moves the clock one second at a time (the page's tick) until <paramref name="assertion"/> passes.
    /// An event marks the page for a reload on the next tick; without one it reloads only every 2 s.
    /// </summary>
    private async Task TickAsync(IRenderedComponent<JobPage> page, Action assertion)
    {
        for (int i = 0; i < 50; i++)
        {
            Time.Advance(LivePage.Tick);
            await Task.Delay(20, Xunit.TestContext.Current.CancellationToken);
            try
            {
                page.WaitForAssertion(assertion, TimeSpan.FromMilliseconds(100));
                return;
            }
            catch (Bunit.Extensions.WaitForHelpers.WaitForFailedException)
            {
            }
        }

        assertion();
    }

    private static JobEvent Event(JobEventKind kind, JobRun run) => new()
    {
        Position = 1,
        Kind = kind,
        Timestamp = Now,
        JobName = run.JobName,
        RunId = run.Id,
    };

    private static JobRunOutput Line(JobRun run, long sequence, string message, LogLevel level = LogLevel.Information, int attempt = 2) => new()
    {
        Sequence = sequence,
        RunId = run.Id,
        Attempt = attempt,
        Timestamp = Now,
        Kind = JobRunOutputKind.Log,
        Level = level,
        Category = "Shop.Jobs",
        Message = message,
    };
}
