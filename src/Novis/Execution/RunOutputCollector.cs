using System.Globalization;

using Microsoft.Extensions.Logging;

using Novis.Storage;

namespace Novis.Execution;

/// <summary>
/// Collects one attempt's live output (log lines and progress), applies the limits from
/// <see cref="NovisWorkerOptions"/>, and writes it to the <see cref="IJobEventStore"/> in batches.
/// </summary>
internal sealed partial class RunOutputCollector(
    JobRun run,
    IJobEventStore events,
    NovisWorkerOptions options,
    TimeProvider time,
    ILogger logger)
{
    private const string MarkerCategory = "Novis";

    private readonly Lock _lock = new();
    private List<JobRunOutput> _buffer = [];
    private JobRunOutput? _progress;
    private int _linesThisFlush;
    private int _linesThisRun;
    private int _droppedThisFlush;
    private int _droppedOverRunLimit;

    public LogLevel MinimumLevel => options.OutputMinimumLevel;

    /// <summary>Adds a log line; called from the run's async flow through <see cref="RunOutputLoggerProvider"/>.</summary>
    public void AddLog(LogLevel level, string category, string message)
    {
        lock (_lock)
        {
            if (_linesThisRun >= options.MaxOutputLinesPerRun)
            {
                _droppedOverRunLimit++;
                return;
            }

            if (_linesThisFlush >= options.MaxOutputLinesPerFlush)
            {
                _droppedThisFlush++;
                return;
            }

            _linesThisRun++;
            _linesThisFlush++;
            _buffer.Add(Entry(JobRunOutputKind.Log) with { Level = level, Category = category, Message = message });
        }
    }

    /// <summary>Records a progress report; only the latest one per flush is written.</summary>
    public void ReportProgress(double? percent, string? message)
    {
        lock (_lock)
        {
            _progress = Entry(JobRunOutputKind.Progress) with { Percent = percent, Message = message };
        }
    }

    /// <summary>Writes output every <see cref="NovisWorkerOptions.OutputFlushInterval"/> until cancelled.</summary>
    public async Task RunFlushLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(options.OutputFlushInterval, time, cancellationToken).ConfigureAwait(false);
                await FlushAsync(final: false).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Writes what's buffered; the final flush also reports lines dropped over the run limit.</summary>
    public async Task FlushAsync(bool final)
    {
        List<JobRunOutput> batch;
        lock (_lock)
        {
            batch = _buffer;
            _buffer = [];
            _linesThisFlush = 0;

            if (_droppedThisFlush > 0)
            {
                batch.Add(Marker(_droppedThisFlush, $"at most {options.MaxOutputLinesPerFlush} per {options.OutputFlushInterval.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s"));
                _droppedThisFlush = 0;
            }

            if (final && _droppedOverRunLimit > 0)
            {
                batch.Add(Marker(_droppedOverRunLimit, $"at most {options.MaxOutputLinesPerRun} per run"));
                _droppedOverRunLimit = 0;
            }

            if (_progress is not null)
            {
                batch.Add(_progress);
                _progress = null;
            }
        }

        if (batch.Count == 0)
        {
            return;
        }

        try
        {
            // Not cancellable: output written during shutdown should still land.
            await events.AppendOutputAsync(run.Id, batch, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Output is best effort; losing a batch must not affect the run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFlushFailed(logger, ex, run.JobName, run.Id, batch.Count);
        }
    }

    private JobRunOutput Entry(JobRunOutputKind kind) => new()
    {
        RunId = run.Id,
        Attempt = run.Attempt,
        Timestamp = time.GetUtcNow(),
        Kind = kind,
    };

    private JobRunOutput Marker(int count, string limit) =>
        Entry(JobRunOutputKind.Log) with
        {
            Level = LogLevel.Warning,
            Category = MarkerCategory,
            Message = string.Create(CultureInfo.InvariantCulture, $"{count} log lines dropped (output limit: {limit})."),
        };

    [LoggerMessage(2400, LogLevel.Warning, "Writing {Count} output entries of run {RunId} (job {JobName}) failed; they are lost.")]
    private static partial void LogFlushFailed(ILogger logger, Exception exception, string jobName, Guid runId, int count);
}
