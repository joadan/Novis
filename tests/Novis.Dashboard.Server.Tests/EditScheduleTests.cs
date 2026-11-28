using System.Reflection;

using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;

using Novis.Dashboard.Server.Components;
using Novis.Dashboard.Server.Components.Pages;
using Novis.Dashboard.Server.Components.Shared;

namespace Novis.Dashboard.Server.Tests;

/// <summary>The Edit schedule panel, opened from the job page.</summary>
public sealed class EditScheduleTests : DashboardTestContext
{
    private const string JobName = "send-weekly-report";

    [Theory]
    [InlineData("0 */15 * * * *", "minutes", "Every 15 minutes")]
    [InlineData("0 0 * * * *", "hourly", "Every hour")]
    [InlineData("0 30 6 * * *", "daily", "Every day")]
    [InlineData("0 0 6 * * 1-5", "weekdays", "Weekdays")]
    [InlineData("0 0 9 * * 1", "weekly", "Every week")]
    public void Opens_on_the_preset_the_schedule_matches(string cron, string preset, string label)
    {
        Client.Jobs.Add(Job(JobName, cron: cron, timeZoneId: "Europe/Stockholm"));
        IRenderedComponent<JobPage> page = OpenEditor();

        Assert.Equal("true", Tab(page, "Simple").GetAttribute("aria-selected"));
        Assert.Equal("false", Tab(page, "Cron expression").GetAttribute("aria-selected"));
        IElement radio = page.Find($"#nv-preset-{preset}");
        Assert.True(radio.HasAttribute("checked"));
        Assert.Single(page.FindAll("input[name=nv-preset][checked]"));
        Assert.Contains(label, page.Find($"label[for=nv-preset-{preset}]").TextContent);
        Assert.Equal("Europe/Stockholm", page.Find("#nv-zone").GetAttribute("value"));
        Assert.Equal(cron, Client.Previews[^1].Cron);
    }

    [Fact]
    public void Preset_inputs_open_with_the_schedules_values()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 45 7 * * 3"));
        IRenderedComponent<JobPage> page = OpenEditor();

        Assert.Equal("07:45", page.Find("#nv-time").GetAttribute("value"));
        Assert.Equal("Wednesday", page.Find("#nv-day").GetAttribute("value"));
        Assert.Contains("Wednesday at 07:45", page.Find(".nv-preset-on").TextContent);
    }

    [Fact]
    public void A_schedule_no_preset_matches_opens_on_the_cron_tab()
    {
        Client.Jobs.Add(Job(JobName, cron: "*/30 * * * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();

        Assert.Equal("true", Tab(page, "Cron expression").GetAttribute("aria-selected"));
        Assert.Equal("*/30 * * * * *", page.Find("#nv-cron").GetAttribute("value"));
        Assert.Contains("Every 30 seconds", page.Find("#nv-cron-reading").TextContent);
        Assert.Equal("nv-cron-fields nv-cron-reading", page.Find("#nv-cron").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void Switching_tabs_keeps_the_schedule()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();

        Tab(page, "Cron expression").Click();
        Assert.Equal("0 0 7 * * *", page.Find("#nv-cron").GetAttribute("value"));
        Assert.True(page.Find("#nv-panel-simple").HasAttribute("hidden"));

        page.Find("#nv-cron").Input("0 */20 * * * *");
        Assert.Contains("Every 20 minutes", page.Find("#nv-cron-reading").TextContent);

        Tab(page, "Simple").Click();
        Assert.True(page.Find("#nv-preset-minutes").HasAttribute("checked"));
        Assert.Equal("20", page.Find("#nv-interval").GetAttribute("value"));

        // Arrow keys move between tabs, as in any tab list.
        page.Find("[role=tablist]").KeyDown("ArrowRight");
        Assert.Equal("true", Tab(page, "Cron expression").GetAttribute("aria-selected"));
        Assert.Equal("0", Tab(page, "Cron expression").GetAttribute("tabindex"));
        Assert.Equal("-1", Tab(page, "Simple").GetAttribute("tabindex"));
    }

    [Fact]
    public void A_custom_expression_shown_on_simple_selects_no_preset()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();
        Tab(page, "Cron expression").Click();
        page.Find("#nv-cron").Input("0 0 7 1 * *");
        Tab(page, "Simple").Click();

        Assert.Empty(page.FindAll("input[name=nv-preset][checked]"));
        Assert.Contains("isn't one of these", page.Find(".nv-presets").TextContent);
    }

    [Fact]
    public void Invalid_cron_is_reported_on_its_input_and_not_saved()
    {
        Client.Jobs.Add(Job(JobName, cron: "*/30 * * * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("#nv-cron").Input("0 61 * * * *");

        IElement input = page.Find("#nv-cron");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Contains("is not a valid cron expression", page.Find("#nv-cron-reading .nv-field-error").TextContent);
        Assert.Contains("Fix the schedule above", page.Find(".nv-preview").TextContent);

        page.Find("form").Submit();
        Assert.Empty(Client.Commands);
        Assert.NotEmpty(page.FindAll("[role=dialog]"));
    }

    [Fact]
    public void Unknown_time_zone_is_reported_on_its_input_and_not_saved()
    {
        Client.Jobs.Add(Job(JobName));
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("#nv-zone").Change("Mars/Olympus_Mons");

        IElement zone = page.Find("#nv-zone");
        Assert.Equal("true", zone.GetAttribute("aria-invalid"));
        Assert.Equal("nv-zone-note", zone.GetAttribute("aria-describedby"));
        Assert.Contains("'Mars/Olympus_Mons' is not a known time zone.", page.Find("#nv-zone-note.nv-field-error").TextContent);

        page.Find("form").Submit();
        Assert.Empty(Client.Commands);
    }

    [Fact]
    public void Zone_suggestions_and_daylight_saving_note()
    {
        Client.Jobs.Add(Job(JobName, timeZoneId: "Europe/Stockholm"));
        IRenderedComponent<JobPage> page = OpenEditor();

        Assert.Equal(["America/New_York", "Asia/Tokyo", "Europe/Stockholm", "UTC"], page.FindAll("#nv-zones option").Select(o => o.GetAttribute("value")));
        Assert.Equal("UTC+01:00", page.Find("#nv-zones option[value='Europe/Stockholm']").TextContent);
        Assert.Contains("02:30 runs at 03:00", page.Find("#nv-zone-note").TextContent);

        page.Find("#nv-zone").Change("UTC");
        Assert.Equal("UTC has no daylight saving time.", page.Find("#nv-zone-note").TextContent);
    }

    [Fact]
    public void Preview_follows_the_preset_and_the_time_zone()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();
        // Now is Friday 27 Nov 10:00 UTC.
        Assert.Equal("Tomorrow 07:00", Previewed(page)[0]);

        page.Find("#nv-preset-hourly").Change("Hourly");
        page.Find("#nv-minute").Change("15");
        Assert.Equal(["Today 10:15", "Today 11:15", "Today 12:15", "Today 13:15", "Today 14:15"], Previewed(page));
        Assert.Equal("0 15 * * * *", page.Find(".nv-preset-on .nv-preset-cron").TextContent);

        page.Find("#nv-preset-weekdays").Change("Weekdays");
        page.Find("#nv-time").Change("09:30");
        page.Find("#nv-zone").Change("Asia/Tokyo"); // 19:00 there now
        Assert.Equal(["Mon 30 Nov 09:30", "Tue 1 Dec 09:30", "Wed 2 Dec 09:30", "Thu 3 Dec 09:30", "Fri 4 Dec 09:30"], Previewed(page));
        Assert.Contains("Times in Asia/Tokyo", page.Find(".nv-preview").TextContent);
        Assert.Equal(("0 30 9 * * 1-5", "Asia/Tokyo"), Client.Previews[^1]);
    }

    [Fact]
    public void Save_overrides_the_schedule_closes_and_returns_focus()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("#nv-preset-hourly").Change("Hourly");
        page.Find("#nv-minute").Change("15");
        page.Find("form").Submit();

        Assert.Equal([$"set-schedule {JobName} 0 15 * * * * UTC"], Client.Commands);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=dialog]")));
        Assert.Contains("Schedule saved.", page.Find("[role=status].nv-notice").TextContent);
        Assert.Contains("Every hour at :15", page.Find("#nv-schedule-h").ParentElement!.ParentElement!.TextContent);
        Assert.Contains("edited", page.Find(".nv-source").TextContent);
        Assert.False(page.Find("main").HasAttribute("inert"));
        AssertFocused(page.Instance, "_editButton");
    }

    [Fact]
    public void Saving_the_code_schedule_removes_the_override()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *", scheduleOverride: new JobScheduleOverride { Cron = "0 0 9 * * *", SetAt = Now.AddDays(-1) }));
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("#nv-time").Change("07:00");
        page.Find("form").Submit();

        Assert.Equal([$"reset-schedule {JobName}"], Client.Commands);
        page.WaitForAssertion(() => Assert.Contains("no longer edited", page.Find("[role=status].nv-notice").TextContent));
    }

    [Fact]
    public void Saving_without_changes_writes_nothing()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *"));
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("form").Submit();

        Assert.Empty(Client.Commands);
        Assert.Empty(page.FindAll("[role=dialog]"));
    }

    [Fact]
    public void Save_shows_the_back_ends_refusal()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *"));
        Client.NextScheduleResult = new ScheduleChangeResult(ScheduleStatus.JobNotFound, $"No job named '{JobName}'.");
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("#nv-time").Change("08:00");
        page.Find("form").Submit();

        Assert.Contains($"No job named '{JobName}'.", page.Find("[role=dialog] [role=alert]").TextContent);
    }

    [Fact]
    public void Reset_returns_to_the_code_schedule()
    {
        Client.Jobs.Add(Job(JobName, cron: "0 0 7 * * *", scheduleOverride: new JobScheduleOverride { Cron = "0 0 9 * * *", SetAt = Now.AddHours(-2) }));
        IRenderedComponent<JobPage> page = OpenEditor();

        IElement info = page.Find(".nv-info");
        Assert.Contains("overrides the schedule from code, 0 0 7 * * * · UTC", info.TextContent);
        Assert.Contains("Takes effect from the next occurrence", info.TextContent);
        info.QuerySelectorAll("button").Single(b => b.TextContent == "Reset to code schedule").Click();

        Assert.Equal([$"reset-schedule {JobName}"], Client.Commands);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=dialog]")));
        Assert.Contains("From code", page.Find(".nv-source").TextContent);
    }

    [Fact]
    public void Reset_is_offered_only_for_an_edited_schedule()
    {
        Client.Jobs.Add(Job(JobName));
        IRenderedComponent<JobPage> page = OpenEditor();

        Assert.DoesNotContain("Reset to code schedule", page.Find(".nv-info").TextContent);
    }

    [Fact]
    public void Cancel_closes_without_saving_and_returns_focus_to_the_opener()
    {
        Client.Jobs.Add(Job(JobName));
        IRenderedComponent<JobPage> page = RenderJob();
        IElement editLink = page.Find("button[aria-label='Edit schedule']");
        editLink.Click();

        IElement dialog = page.Find("[role=dialog]");
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.Equal("Edit schedule", page.Find("#" + dialog.GetAttribute("aria-labelledby")).TextContent);
        Assert.True(page.Find("main").HasAttribute("inert"));
        AssertFocused(page.FindComponent<EditScheduleDialog>().Instance, "_simpleTab"); // focus moved into the dialog

        page.Find("#nv-time").Change("08:00");
        page.FindAll(".nv-dialog-foot button").Single(b => b.TextContent == "Cancel").Click();

        Assert.Empty(Client.Commands);
        Assert.Empty(page.FindAll("[role=dialog]"));
        AssertFocused(page.Instance, "_editLink");
    }

    [Fact]
    public void Escape_closes_the_panel()
    {
        Client.Jobs.Add(Job(JobName));
        IRenderedComponent<JobPage> page = OpenEditor();

        page.Find("[role=dialog]").KeyDown("Escape");

        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Empty(Client.Commands);
    }

    [Fact]
    public void Focus_guards_keep_tab_inside_the_panel()
    {
        Client.Jobs.Add(Job(JobName));
        IRenderedComponent<JobPage> page = OpenEditor();
        IReadOnlyList<IElement> guards = page.FindAll(".nv-focus-guard");

        guards[^1].Focus(); // tabbing past Save
        AssertFocused(page.FindComponent<EditScheduleDialog>().Instance, "_closeButton");
        guards[0].Focus(); // shift-tabbing before Close
        AssertFocused(page.FindComponent<EditScheduleDialog>().Instance, "_saveButton");
    }

    [Fact]
    public void Jobs_without_a_schedule_have_no_editor()
    {
        Client.Jobs.Add(Job("rebuild-search-index", cron: null));
        IRenderedComponent<JobPage> page = Render<JobPage>(p => p.Add(x => x.Name, "rebuild-search-index"));

        Assert.DoesNotContain("Edit schedule", page.Markup);
        Assert.Empty(page.FindAll("button[aria-label='Edit schedule']"));
    }

    private IRenderedComponent<JobPage> RenderJob() => Render<JobPage>(p => p.Add(x => x.Name, JobName));

    private IRenderedComponent<JobPage> OpenEditor()
    {
        IRenderedComponent<JobPage> page = RenderJob();
        page.FindAll(".nv-actions button").Single(b => b.TextContent.Contains("Edit schedule", StringComparison.Ordinal)).Click();
        page.WaitForElement("[role=dialog]");
        return page;
    }

    private static IElement Tab(IRenderedComponent<JobPage> page, string name) =>
        page.FindAll("[role=tab]").Single(t => t.TextContent == name);

    private static string[] Previewed(IRenderedComponent<JobPage> page) =>
        [.. page.FindAll(".nv-preview li").Select(li => li.Children[0].TextContent)];

    /// <summary>Asserts that the last focus call went to the element a component captured in <paramref name="field"/>.</summary>
    private void AssertFocused(object component, string field)
    {
        object? captured = component.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(component);
        ElementReference expected = Assert.IsType<ElementReference>(captured);
        JSRuntimeInvocation last = JSInterop.Invocations.Last(i => i.Identifier.EndsWith(".focus", StringComparison.Ordinal));
        Assert.Equal(expected.Id, Assert.IsType<ElementReference>(last.Arguments[0]).Id);
    }
}

public sealed class SchedulePresetTests
{
    [Theory]
    [InlineData("0 * * * * *", "Minutes")]
    [InlineData("0 */5 * * * *", "Minutes")]
    [InlineData("0 7 * * * *", "Hourly")]
    [InlineData("0 30 6 * * *", "Daily")]
    [InlineData("0 0 18 * * 1-5", "Weekdays")]
    [InlineData("0 0 18 * * 0", "Weekly")]
    public void Presets_build_and_recognise_their_cron(string cron, string kind)
    {
        (PresetKind Kind, PresetValues Values)? match = SchedulePresets.Match(cron);

        Assert.Equal(Enum.Parse<PresetKind>(kind), match?.Kind);
        Assert.Equal(cron, SchedulePresets.Cron(match!.Value.Kind, match.Value.Values));
    }

    [Theory]
    [InlineData("*/30 * * * * *")] // seconds
    [InlineData("0 */7 * * * *")]  // doesn't divide the hour
    [InlineData("0 0 7 1 * *")]    // day of month
    [InlineData("0 0 7 * 1 *")]    // month
    [InlineData("0 0 7 * * 1,3")]  // two weekdays
    [InlineData("0 0 25 * * *")]
    [InlineData("not a cron")]
    public void Other_expressions_match_no_preset(string cron) => Assert.Null(SchedulePresets.Match(cron));

    [Fact]
    public void Weekday_names_match_too()
    {
        Assert.Equal(PresetKind.Weekdays, SchedulePresets.Match("0 0 6 * * MON-FRI")?.Kind);
        Assert.Equal(DayOfWeek.Friday, SchedulePresets.Match("0 0 6 * * fri")?.Values.Day);
    }

    [Theory]
    [InlineData(15, "At :00, :15, :30 and :45")]
    [InlineData(30, "At :00 and :30")]
    [InlineData(5, "At :00, :05, :10 and so on")]
    [InlineData(1, "At the start of every minute")]
    public void Interval_details(int minutes, string detail) =>
        Assert.Equal(detail, SchedulePresets.Detail(PresetKind.Minutes, new PresetValues { IntervalMinutes = minutes }));
}
