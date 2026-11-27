using Novis.Jobs;

namespace Novis.Tests.Jobs;

public sealed class JobRegistrationTests
{
    [Fact]
    public void Recurring_attribute_becomes_a_full_definition()
    {
        JobDefinition definition = JobRegistration.FromAttribute<WeekdayReportJob>().Definition;

        Assert.Equal(nameof(WeekdayReportJob), definition.Name);
        Assert.Equal("0 30 6 * * 1-5", definition.Cron);
        Assert.Equal("Europe/Stockholm", definition.TimeZoneId);
        Assert.Equal("reports", definition.Queue);
        Assert.Equal("Weekday report", definition.Description);
        Assert.Equal(OverlapPolicy.Allow, definition.Overlap);
        Assert.Equal(MisfirePolicy.Skip, definition.Misfire);
        Assert.Equal(new JobRetryPolicy(4, TimeSpan.FromSeconds(10), 2, TimeSpan.FromMinutes(10)), definition.Retry);
        Assert.Equal(TimeSpan.FromSeconds(90), definition.Timeout);
        Assert.Equal(typeof(WeekdayReportJob).FullName, definition.JobType);
    }

    [Fact]
    public void Job_attribute_has_no_schedule_and_defaults()
    {
        JobDefinition definition = JobRegistration.FromAttribute<ClashingNameJob>().Definition;

        Assert.Equal("probe", definition.Name);
        Assert.Null(definition.Cron);
        Assert.Equal(JobDefinition.DefaultQueue, definition.Queue);
        Assert.Equal(JobRetryPolicy.None, definition.Retry);
        Assert.Null(definition.Timeout);
    }

    [Fact]
    public void Class_without_attribute_is_rejected() =>
        Assert.Throws<InvalidOperationException>(JobRegistration.FromAttribute<UnmarkedJob>);

    [Fact]
    public void Catalog_rejects_duplicate_names()
    {
        InvalidOperationException clash = Assert.Throws<InvalidOperationException>(
            () => new JobCatalog([JobRegistration.FromAttribute<ProbeJob>(), JobRegistration.FromAttribute<ClashingNameJob>()]));
        Assert.Contains("share the name 'probe'", clash.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(
            () => new JobCatalog([JobRegistration.FromAttribute<ProbeJob>(), JobRegistration.FromAttribute<ProbeJob>()]));
    }

    [Fact]
    public void Catalog_lists_names_and_definitions_sorted()
    {
        JobCatalog catalog = new([JobRegistration.FromAttribute<WeekdayReportJob>(), JobRegistration.FromAttribute<EverySecondJob>()]);

        Assert.Equal(["WeekdayReportJob", "every-second"], catalog.Names);
        Assert.Equal(catalog.Names, catalog.Definitions.Select(d => d.Name));
    }
}
