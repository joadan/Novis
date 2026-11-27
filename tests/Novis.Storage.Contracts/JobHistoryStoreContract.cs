namespace Novis.Storage.Contracts;

/// <summary>The behaviour every <see cref="IJobHistoryStore"/> must have.</summary>
public abstract class JobHistoryStoreContract : StoreContract
{
    [Fact]
    public async Task Record_is_an_upsert_by_run_and_attempt()
    {
        Guid runId = Guid.NewGuid();
        await History.RecordAsync(Record("a", Now, runId, attempt: 1, JobRunOutcome.Abandoned), Ct);
        await History.RecordAsync(Record("a", Now, runId, attempt: 1, JobRunOutcome.Succeeded), Ct);
        await History.RecordAsync(Record("a", Now, runId, attempt: 2), Ct);

        JobHistoryPage page = await History.QueryAsync(new JobHistoryQuery(), Ct);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal(JobRunOutcome.Succeeded, page.Items.Single(r => r.Attempt == 1).Outcome);
    }

    [Fact]
    public async Task Concurrent_records_of_the_same_attempt_keep_one()
    {
        // A worker and the lease recoverer can record the same attempt at once.
        Guid runId = Guid.NewGuid();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(
            () => History.RecordAsync(Record("a", Now, runId, outcome: i % 2 == 0 ? JobRunOutcome.Abandoned : JobRunOutcome.Succeeded), Ct),
            Ct)));

        Assert.Equal(runId, Assert.Single(await QueryAsync(new())).RunId);
    }

    [Fact]
    public async Task Records_round_trip_every_field()
    {
        JobRunRecord record = new()
        {
            RunId = Guid.NewGuid(),
            Attempt = 3,
            JobName = "import",
            Queue = "integrations",
            Trigger = JobRunTrigger.Manual,
            ScheduledFor = Now.AddMinutes(-5),
            StartedAt = Now.AddMinutes(-4),
            CompletedAt = Now,
            Outcome = JobRunOutcome.Failed,
            WillRetry = true,
            WorkerId = "host-1:1234",
            Error = new JobError("System.InvalidOperationException", "Nope ✗", "   at Import()\n   at Run()"),
        };
        JobRunRecord neverStarted = Record("import", Now.AddMinutes(-1)) with { StartedAt = null, Outcome = JobRunOutcome.Cancelled };

        await History.RecordAsync(record, Ct);
        await History.RecordAsync(neverStarted, Ct);

        IReadOnlyList<JobRunRecord> stored = await QueryAsync(new());
        Assert.Equal([record, neverStarted], stored);
    }

    [Fact]
    public async Task Query_filters_by_job_outcome_and_time_range()
    {
        await History.RecordAsync(Record("a", Now.AddMinutes(-2)), Ct);
        await History.RecordAsync(Record("a", Now.AddMinutes(-1), outcome: JobRunOutcome.Failed), Ct);
        await History.RecordAsync(Record("a", Now), Ct);
        await History.RecordAsync(Record("b", Now.AddMinutes(-1)), Ct);

        Assert.Equal(3, (await QueryAsync(new() { JobName = "a" })).Count);
        Assert.Equal("a", Assert.Single(await QueryAsync(new() { Outcome = JobRunOutcome.Failed })).JobName);
        Assert.Empty(await QueryAsync(new() { JobName = "b", Outcome = JobRunOutcome.Failed }));

        IReadOnlyList<JobRunRecord> range = await QueryAsync(new() { From = Now.AddMinutes(-1), To = Now });
        Assert.Equal(2, range.Count);
        Assert.All(range, r => Assert.Equal(Now.AddMinutes(-1), r.CompletedAt));
    }

    [Fact]
    public async Task Query_pages_newest_first_and_stays_stable_when_records_arrive()
    {
        for (int i = 0; i < 5; i++)
        {
            await History.RecordAsync(Record("a", Now.AddMinutes(i)), Ct);
        }

        JobHistoryPage first = await History.QueryAsync(new JobHistoryQuery { PageSize = 2 }, Ct);
        await History.RecordAsync(Record("a", Now.AddMinutes(10)), Ct);
        JobHistoryPage second = await History.QueryAsync(new JobHistoryQuery { PageSize = 2, ContinuationToken = first.ContinuationToken }, Ct);
        JobHistoryPage third = await History.QueryAsync(new JobHistoryQuery { PageSize = 2, ContinuationToken = second.ContinuationToken }, Ct);

        Assert.Equal([Now.AddMinutes(4), Now.AddMinutes(3)], first.Items.Select(r => r.CompletedAt));
        Assert.Equal([Now.AddMinutes(2), Now.AddMinutes(1)], second.Items.Select(r => r.CompletedAt));
        Assert.Equal([Now], third.Items.Select(r => r.CompletedAt));
        Assert.NotNull(first.ContinuationToken);
        Assert.Null(third.ContinuationToken);
    }

    [Fact]
    public async Task Query_pages_through_records_completed_at_the_same_time()
    {
        List<Guid> runs = [];
        for (int i = 0; i < 5; i++)
        {
            JobRunRecord record = Record("a", Now);
            runs.Add(record.RunId);
            await History.RecordAsync(record, Ct);
        }

        List<Guid> paged = [];
        string? token = null;
        do
        {
            JobHistoryPage page = await History.QueryAsync(new JobHistoryQuery { PageSize = 2, ContinuationToken = token, JobName = "a" }, Ct);
            paged.AddRange(page.Items.Select(r => r.RunId));
            token = page.ContinuationToken;
        }
        while (token is not null);

        Assert.Equal(runs.Order(), paged.Order());
    }

    [Fact]
    public async Task Query_has_no_token_when_page_is_exactly_full()
    {
        await History.RecordAsync(Record("a", Now), Ct);
        await History.RecordAsync(Record("a", Now.AddMinutes(1)), Ct);

        Assert.Null((await History.QueryAsync(new JobHistoryQuery { PageSize = 2 }, Ct)).ContinuationToken);
    }

    [Fact]
    public async Task Query_rejects_malformed_token()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => History.QueryAsync(new JobHistoryQuery { ContinuationToken = "nope" }, Ct));
    }

    [Fact]
    public async Task GetLatest_returns_newest_record_per_job()
    {
        Assert.Empty(await History.GetLatestAsync(Ct));
        await History.RecordAsync(Record("a", Now.AddMinutes(-1)), Ct);
        JobRunRecord latestA = Record("a", Now, outcome: JobRunOutcome.Failed);
        await History.RecordAsync(latestA, Ct);
        JobRunRecord onlyB = Record("b", Now.AddMinutes(-5));
        await History.RecordAsync(onlyB, Ct);

        IReadOnlyDictionary<string, JobRunRecord> latest = await History.GetLatestAsync(Ct);

        Assert.Equal(2, latest.Count);
        Assert.Equal(latestA, latest["a"]);
        Assert.Equal(onlyB, latest["b"]);
    }

    [Fact]
    public async Task Purge_deletes_records_completed_before_cutoff()
    {
        await History.RecordAsync(Record("a", Now.AddDays(-31)), Ct);
        await History.RecordAsync(Record("a", Now.AddDays(-30)), Ct);
        await History.RecordAsync(Record("a", Now), Ct);

        Assert.Equal(1, await History.PurgeAsync(Now.AddDays(-30), Ct));
        Assert.Equal(2, (await QueryAsync(new())).Count);
        Assert.Equal(0, await History.PurgeAsync(Now.AddDays(-30), Ct));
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
        (await History.QueryAsync(query, Ct)).Items;
}
