namespace Novis;

/// <summary>Filters and pages run history.</summary>
public sealed record JobHistoryQuery
{
    /// <summary>Only records of this job.</summary>
    public string? JobName { get; init; }

    /// <summary>Only records with this outcome.</summary>
    public JobRunOutcome? Outcome { get; init; }

    /// <summary>Only records completed at or after this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only records completed before this time.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>The maximum number of records per page.</summary>
    public int PageSize { get; init; } = 50;

    /// <summary>The <see cref="JobHistoryPage.ContinuationToken"/> of the previous page; <see langword="null"/> for the first.</summary>
    public string? ContinuationToken { get; init; }
}

/// <summary>A page of run history, newest first.</summary>
/// <param name="Items">The records on this page.</param>
/// <param name="ContinuationToken">Opaque token for the next page; <see langword="null"/> on the last page.</param>
public sealed record JobHistoryPage(IReadOnlyList<JobRunRecord> Items, string? ContinuationToken);
