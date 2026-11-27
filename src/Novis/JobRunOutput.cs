using Microsoft.Extensions.Logging;

namespace Novis;

/// <summary>
/// A line of a run's live output: a log entry captured from the job, or a progress report.
/// Kept briefly (see <see cref="NovisSchedulerOptions.OutputRetention"/>), separate from history.
/// </summary>
public sealed record JobRunOutput
{
    /// <summary>Order of the entry among all output; assigned by the store, 0 before that.</summary>
    public long Sequence { get; init; }

    /// <summary>The run that produced the entry.</summary>
    public required Guid RunId { get; init; }

    /// <summary>The attempt that produced the entry.</summary>
    public required int Attempt { get; init; }

    /// <summary>When the entry was produced.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Whether this is a log line or a progress report.</summary>
    public required JobRunOutputKind Kind { get; init; }

    /// <summary>The log level, for <see cref="JobRunOutputKind.Log"/>.</summary>
    public LogLevel? Level { get; init; }

    /// <summary>The logger category, for <see cref="JobRunOutputKind.Log"/>.</summary>
    public string? Category { get; init; }

    /// <summary>The formatted log message, or the progress message.</summary>
    public string? Message { get; init; }

    /// <summary>The progress in percent (0–100), for <see cref="JobRunOutputKind.Progress"/>.</summary>
    public double? Percent { get; init; }
}

/// <summary>What a <see cref="JobRunOutput"/> entry is.</summary>
public enum JobRunOutputKind
{
    /// <summary>A log entry written by the job through <see cref="ILogger"/>.</summary>
    Log = 0,

    /// <summary>A report from <see cref="JobContext.ReportProgress"/>.</summary>
    Progress = 1,
}
