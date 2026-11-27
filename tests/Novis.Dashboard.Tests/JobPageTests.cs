using AngleSharp.Dom;

using Bunit;

using Microsoft.Extensions.Logging;

using Novis.Dashboard.Components.Pages;

namespace Novis.Dashboard.Tests;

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
