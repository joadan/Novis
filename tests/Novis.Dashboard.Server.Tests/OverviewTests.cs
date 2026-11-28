using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using Novis.Dashboard.Server.Components.Pages;

namespace Novis.Dashboard.Server.Tests;

public sealed class OverviewTests : DashboardTestContext
{
    [Fact]
    public void Shows_figures_for_the_last_24_hours_and_live_workers()
    {
        Client.Jobs.Add(Job("send-digest-emails"));
        Client.ActiveRuns.Add(Running("send-digest-emails"));
        Client.History.AddRange([
            Record("send-digest-emails", JobRunOutcome.Succeeded, TimeSpan.FromHours(1)),
            Record("send-digest-emails", JobRunOutcome.Succeeded, TimeSpan.FromHours(2)),
            Record("send-digest-emails", JobRunOutcome.Succeeded, TimeSpan.FromHours(3)),
            Record("send-digest-emails", JobRunOutcome.Failed, TimeSpan.FromHours(4)),
            Record("send-digest-emails", JobRunOutcome.Failed, TimeSpan.FromHours(30)), // outside the window
        ]);
        Client.Servers.AddRange([Worker("worker-a"), Worker("admin", NovisRoles.Dashboard)]);

        IRenderedComponent<Overview> page = Render<Overview>();

        string[] figures = [.. page.FindAll(".nv-figure").Select(f => f.TextContent.Squash())];
        Assert.Equal("Running now 1 Nothing queued", figures[0]);
        Assert.Equal("Succeeded in the last 24 hours 3 75% success rate · last 24 h", figures[1]);
        Assert.StartsWith("Failed in the last 24 hours 1", figures[2]);
        Assert.Equal("Workers 1 online Last heartbeat 3 s ago", figures[3]); // the Dashboard-only server isn't a worker
        Assert.Contains("nv-figure-alert", page.FindAll(".nv-figure")[2].ClassName);
    }

    [Fact]
    public void Jobs_table_shows_schedule_in_words_edited_tag_next_run_and_strip()
    {
        Client.Jobs.Add(Job("send-digest-emails", nextRunAt: Now.AddMinutes(14)));
        Client.Jobs.Add(Job("nightly-invoice-export", "0 30 2 * * 1-5", scheduleOverride: new JobScheduleOverride { Cron = "0 30 2 * * 1-5", SetAt = Now }));
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        Client.History.AddRange([
            Record("send-digest-emails", JobRunOutcome.Succeeded, TimeSpan.FromHours(2)),
            Record("send-digest-emails", JobRunOutcome.Failed, TimeSpan.FromHours(1)),
        ]);

        IRenderedComponent<Overview> page = Render<Overview>();

        IElement digest = Row(page, "send-digest-emails");
        Assert.Contains("Every day at 07:00", digest.TextContent);
        Assert.Contains("0 0 7 * * *", digest.TextContent);
        Assert.Contains("in 14 min", digest.TextContent);
        Assert.Equal(["nv-bar-success", "nv-bar-failure"], digest.QuerySelectorAll(".nv-strip span").Select(s => s.ClassName));
        Assert.Equal("Failing", digest.QuerySelector(".nv-pill")!.TextContent);
        Assert.Empty(digest.QuerySelectorAll(".nv-tag"));

        IElement invoices = Row(page, "nightly-invoice-export");
        Assert.Contains("Weekdays at 02:30", invoices.TextContent);
        Assert.Equal("edited", invoices.QuerySelector(".nv-tag")!.TextContent);

        IElement manual = Row(page, "rebuild-search-index");
        Assert.Contains("Runs when triggered", manual.TextContent);
        Assert.Empty(manual.QuerySelectorAll("[role=switch]")); // nothing to pause
    }

    [Fact]
    public void Pause_switch_pauses_scheduling_and_says_so()
    {
        Client.Jobs.Add(Job("send-digest-emails", nextRunAt: Now.AddMinutes(14)));
        IRenderedComponent<Overview> page = Render<Overview>();

        IElement toggle = Row(page, "send-digest-emails").QuerySelector("[role=switch]")!;
        Assert.Equal("true", toggle.GetAttribute("aria-checked"));
        Assert.Equal("Pause scheduling of send-digest-emails", toggle.GetAttribute("aria-label"));
        toggle.Click();

        page.WaitForAssertion(() =>
        {
            IElement row = Row(page, "send-digest-emails");
            Assert.Equal("false", row.QuerySelector("[role=switch]")!.GetAttribute("aria-checked"));
            Assert.Contains("Paused · resumes from next occurrence", row.TextContent);
            Assert.Equal("Paused", row.QuerySelector(".nv-pill")!.TextContent);
        });
        Assert.Equal(["pause send-digest-emails"], Client.Commands);
        Assert.Contains("Paused 1", page.Find(".nv-tabs").TextContent);
    }

    [Fact]
    public void Filter_tabs_and_search_narrow_the_jobs()
    {
        Client.Jobs.AddRange([Job("send-digest-emails"), Job("sync-product-catalog"), Job("purge-sessions", paused: true)]);
        Client.History.Add(Record("sync-product-catalog", JobRunOutcome.Failed, TimeSpan.FromMinutes(5)));
        IRenderedComponent<Overview> page = Render<Overview>();

        page.FindAll(".nv-tabs button")[1].Click(); // Failing
        Assert.Equal(["sync-product-catalog"], JobNames(page));
        page.FindAll(".nv-tabs button")[2].Click(); // Paused
        Assert.Equal(["purge-sessions"], JobNames(page));

        Services.GetRequiredService<NavigationManager>().NavigateTo("?q=SYNC");
        page.FindAll(".nv-tabs button")[0].Click();
        page.WaitForAssertion(() => Assert.Equal(["sync-product-catalog"], JobNames(page)));
    }

    [Fact]
    public void Needs_attention_lists_repeated_failures_and_orphaned_jobs_with_remove()
    {
        Client.Jobs.AddRange([Job("sync-product-catalog"), Job("monthly-reports", orphaned: true), Job("flaky-once")]);
        Client.History.AddRange([
            Record("sync-product-catalog", JobRunOutcome.Failed, TimeSpan.FromMinutes(15), new JobError("System.Net.Http.HttpRequestException", "503 from supplier API", null)),
            Record("sync-product-catalog", JobRunOutcome.TimedOut, TimeSpan.FromMinutes(30)),
            Record("flaky-once", JobRunOutcome.Failed, TimeSpan.FromMinutes(5)), // once is not "repeatedly"
        ]);
        IRenderedComponent<Overview> page = Render<Overview>();

        IReadOnlyList<IElement> items = page.FindAll(".nv-attention");
        Assert.Equal(2, items.Count);
        Assert.Contains("Failed 2 times in a row · HttpRequestException: 503 from supplier API", items[0].TextContent.Squash());
        Assert.Contains("No worker has this job", items[1].TextContent);

        items[1].QuerySelector("button")!.Click();            // Remove job
        page.Find(".nv-attention-paused button").Click();      // confirm: Remove
        page.WaitForAssertion(() => Assert.Equal(["remove monthly-reports"], Client.Commands));
    }

    [Fact]
    public void Running_now_shows_progress_and_links_to_the_job()
    {
        JobRun run = Running("refresh-exchange-rates");
        Client.Jobs.Add(Job("refresh-exchange-rates"));
        Client.ActiveRuns.Add(run);
        Client.Output.Add(new JobRunOutput { Sequence = 1, RunId = run.Id, Attempt = 1, Timestamp = Now, Kind = JobRunOutputKind.Progress, Percent = 68, Message = "Fetched 112 of 164 currency pairs" });

        IRenderedComponent<Overview> page = Render<Overview>();

        IElement item = page.Find("a.nv-running-item");
        Assert.Equal("jobs/refresh-exchange-rates", item.GetAttribute("href"));
        Assert.Contains("Fetched 112 of 164 currency pairs", item.TextContent);
        Assert.Equal("68", item.QuerySelector("[role=progressbar]")!.GetAttribute("aria-valuenow"));
        Assert.Contains("started 42 s ago", item.TextContent);
    }

    private static IElement Row(IRenderedComponent<Overview> page, string job) =>
        page.FindAll("#jobs tbody tr").Single(r => r.QuerySelector(".nv-job-link")?.TextContent == job);

    private static string[] JobNames(IRenderedComponent<Overview> page) =>
        [.. page.FindAll("#jobs tbody .nv-job-link").Select(a => a.TextContent)];
}

internal static class TextExtensions
{
    /// <summary>Collapses whitespace, so markup indentation doesn't matter in assertions.</summary>
    public static string Squash(this string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
