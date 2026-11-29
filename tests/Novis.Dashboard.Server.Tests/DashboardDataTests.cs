using Microsoft.Extensions.Time.Testing;

using Novis.Dashboard.Components;

using static Novis.Dashboard.Server.Tests.DashboardTestContext;

namespace Novis.Dashboard.Server.Tests;

/// <summary>
/// How much the overview reads on each refresh: it refreshes every couple of seconds while something
/// runs, which for the WebAssembly dashboard means HTTP requests.
/// </summary>
public sealed class DashboardDataTests
{
    private readonly FakeDashboardClient _client = new();
    private readonly FakeTimeProvider _time = new(Now);

    private DashboardData Data() => new(_client, _time);

    [Fact]
    public async Task Counts_a_day_of_history_once_then_only_what_completed_since()
    {
        _client.Jobs.Add(Job("import"));
        _client.History.Add(Record("import", JobRunOutcome.Succeeded, TimeSpan.FromHours(3)));
        _client.History.Add(Record("import", JobRunOutcome.Failed, TimeSpan.FromHours(2)));
        DashboardData data = Data();

        OverviewModel first = await data.LoadOverviewAsync(TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (first.Succeeded, first.Failed));

        _time.Advance(TimeSpan.FromMinutes(1));
        _client.History.Add(Record("import", JobRunOutcome.Succeeded, TimeSpan.FromSeconds(-20)));
        _client.HistoryQueries.Clear();

        OverviewModel second = await data.LoadOverviewAsync(TestContext.Current.CancellationToken);

        Assert.Equal((2, 1), (second.Succeeded, second.Failed));
        JobHistoryQuery stats = Assert.Single(_client.HistoryQueries, q => q.JobName is null);
        Assert.Equal(Now, stats.From);
        Assert.Null(stats.To);
    }

    [Fact]
    public async Task Recounts_the_whole_day_every_few_minutes()
    {
        _client.Jobs.Add(Job("import"));
        DashboardData data = Data();
        await data.LoadOverviewAsync(TestContext.Current.CancellationToken);

        _time.Advance(DashboardData.StatsRecount);
        _client.HistoryQueries.Clear();
        await data.LoadOverviewAsync(TestContext.Current.CancellationToken);

        Assert.Contains(_client.HistoryQueries, q => q.JobName is null && q.From == _time.GetUtcNow() - DashboardData.StatsWindow);
    }

    [Fact]
    public async Task Reads_a_running_job_s_output_only_after_what_it_read_before()
    {
        JobRun run = Running("import");
        _client.Jobs.Add(Job("import"));
        _client.ActiveRuns.Add(run);
        _client.Output.Add(Progress(run, 1, 10));
        _client.Output.Add(Progress(run, 2, 20));
        DashboardData data = Data();

        OverviewModel first = await data.LoadOverviewAsync(TestContext.Current.CancellationToken);
        Assert.Equal(20, Assert.Single(first.Running).Progress?.Percent);

        _client.Output.Add(new JobRunOutput { Sequence = 3, RunId = run.Id, Attempt = 1, Timestamp = Now, Kind = JobRunOutputKind.Log, Message = "still going" });
        OverviewModel second = await data.LoadOverviewAsync(TestContext.Current.CancellationToken);

        Assert.Equal(20, Assert.Single(second.Running).Progress?.Percent);
        Assert.Equal([0L, 2L], _client.OutputRequests.Where(r => r.RunId == run.Id).Select(r => r.AfterSequence));
    }

    private static JobRunOutput Progress(JobRun run, long sequence, double percent) =>
        new() { Sequence = sequence, RunId = run.Id, Attempt = 1, Timestamp = Now, Kind = JobRunOutputKind.Progress, Percent = percent };
}
