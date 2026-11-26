using Novis.Storage.InMemory;

namespace Novis.Tests.Storage;

public sealed class InMemoryJobHistoryStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryJobHistoryStore _store = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Record_is_an_upsert_by_run_and_attempt()
    {
        Guid runId = Guid.NewGuid();
        await _store.RecordAsync(Record("a", Now, runId, attempt: 1, JobRunOutcome.Abandoned), Ct);
        await _store.RecordAsync(Record("a", Now, runId, attempt: 1, JobRunOutcome.Succeeded), Ct);
        await _store.RecordAsync(Record("a", Now, runId, attempt: 2), Ct);

        JobHistoryPage page = await _store.QueryAsync(new JobHistoryQuery(), Ct);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal(JobRunOutcome.Succeeded, page.Items.Single(r => r.Attempt == 1).Outcome);
    }

    [Fact]
    public async Task Query_filters_by_job_outcome_and_time_range()
    {
        await _store.RecordAsync(Record("a", Now.AddMinutes(-2)), Ct);
        await _store.RecordAsync(Record("a", Now.AddMinutes(-1), outcome: JobRunOutcome.Failed), Ct);
        await _store.RecordAsync(Record("a", Now), Ct);
        await _store.RecordAsync(Record("b", Now.AddMinutes(-1)), Ct);

        Assert.Equal(3, (await QueryAsync(new() { JobName = "a" })).Count);
        Assert.Equal("a", Assert.Single(await QueryAsync(new() { Outcome = JobRunOutcome.Failed })).JobName);

        IReadOnlyList<JobRunRecord> range = await QueryAsync(new() { From = Now.AddMinutes(-1), To = Now });
        Assert.Equal(2, range.Count);
        Assert.All(range, r => Assert.Equal(Now.AddMinutes(-1), r.CompletedAt));
    }

    [Fact]
    public async Task Query_pages_newest_first_and_stays_stable_when_records_arrive()
    {
        for (int i = 0; i < 5; i++)
        {
            await _store.RecordAsync(Record("a", Now.AddMinutes(i)), Ct);
        }

        JobHistoryPage first = await _store.QueryAsync(new JobHistoryQuery { PageSize = 2 }, Ct);
        await _store.RecordAsync(Record("a", Now.AddMinutes(10)), Ct);
        JobHistoryPage second = await _store.QueryAsync(new JobHistoryQuery { PageSize = 2, ContinuationToken = first.ContinuationToken }, Ct);
        JobHistoryPage third = await _store.QueryAsync(new JobHistoryQuery { PageSize = 2, ContinuationToken = second.ContinuationToken }, Ct);

        Assert.Equal([Now.AddMinutes(4), Now.AddMinutes(3)], first.Items.Select(r => r.CompletedAt));
        Assert.Equal([Now.AddMinutes(2), Now.AddMinutes(1)], second.Items.Select(r => r.CompletedAt));
        Assert.Equal([Now], third.Items.Select(r => r.CompletedAt));
        Assert.NotNull(first.ContinuationToken);
        Assert.Null(third.ContinuationToken);
    }

    [Fact]
    public async Task Query_has_no_token_when_page_is_exactly_full()
    {
        await _store.RecordAsync(Record("a", Now), Ct);
        await _store.RecordAsync(Record("a", Now.AddMinutes(1)), Ct);

        Assert.Null((await _store.QueryAsync(new JobHistoryQuery { PageSize = 2 }, Ct)).ContinuationToken);
    }

    [Fact]
    public async Task Query_rejects_malformed_token()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => _store.QueryAsync(new JobHistoryQuery { ContinuationToken = "nope" }, Ct));
    }

    [Fact]
    public async Task GetLatest_returns_newest_record_per_job()
    {
        await _store.RecordAsync(Record("a", Now.AddMinutes(-1)), Ct);
        JobRunRecord latestA = Record("a", Now, outcome: JobRunOutcome.Failed);
        await _store.RecordAsync(latestA, Ct);
        JobRunRecord onlyB = Record("b", Now.AddMinutes(-5));
        await _store.RecordAsync(onlyB, Ct);

        IReadOnlyDictionary<string, JobRunRecord> latest = await _store.GetLatestAsync(Ct);

        Assert.Equal(2, latest.Count);
        Assert.Equal(latestA, latest["a"]);
        Assert.Equal(onlyB, latest["b"]);
    }

    [Fact]
    public async Task Purge_deletes_records_completed_before_cutoff()
    {
        await _store.RecordAsync(Record("a", Now.AddDays(-31)), Ct);
        await _store.RecordAsync(Record("a", Now.AddDays(-30)), Ct);
        await _store.RecordAsync(Record("a", Now), Ct);

        Assert.Equal(1, await _store.PurgeAsync(Now.AddDays(-30), Ct));
        Assert.Equal(2, (await QueryAsync(new())).Count);
    }

    private static JobRunRecord Record(
        string jobName,
        DateTimeOffset completedAt,
        Guid? runId = null,
        int attempt = 1,
        JobRunOutcome outcome = JobRunOutcome.Succeeded) => new()
    {
        RunId = runId ?? Guid.NewGuid(),
        Attempt = attempt,
        JobName = jobName,
        Queue = JobDefinition.DefaultQueue,
        ScheduledFor = completedAt,
        StartedAt = completedAt,
        CompletedAt = completedAt,
        Outcome = outcome,
    };

    private async Task<IReadOnlyList<JobRunRecord>> QueryAsync(JobHistoryQuery query) =>
        (await _store.QueryAsync(query, Ct)).Items;
}
