using Microsoft.Extensions.Logging;

namespace Novis.Execution;

/// <summary>
/// Captures log entries written while a job runs as that run's live output. The run's collector
/// flows with the job's async execution (an <see cref="AsyncLocal{T}"/>), so any logger the job uses,
/// its own or a library's, is captured, while entries still go to the host's other providers.
/// </summary>
/// <remarks>
/// The host's logging filters apply as for any provider (alias <c>NovisRunOutput</c>): with a
/// global minimum of <c>Warning</c>, only warnings and above reach the run output.
/// </remarks>
[ProviderAlias("NovisRunOutput")]
internal sealed class RunOutputLoggerProvider : ILoggerProvider
{
    private static readonly AsyncLocal<RunOutputCollector?> CurrentCollector = new();

    /// <summary>Routes log entries in the current async flow to <paramref name="collector"/> until disposed.</summary>
    public static Scope Capture(RunOutputCollector collector)
    {
        RunOutputCollector? previous = CurrentCollector.Value;
        CurrentCollector.Value = collector;
        return new Scope(previous);
    }

    public ILogger CreateLogger(string categoryName) => new RunOutputLogger(categoryName);

    public void Dispose()
    {
    }

    internal readonly struct Scope(RunOutputCollector? previous) : IDisposable
    {
        public void Dispose() => CurrentCollector.Value = previous;
    }

    private sealed class RunOutputLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && CurrentCollector.Value is { } collector && logLevel >= collector.MinimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel) || CurrentCollector.Value is not { } collector)
            {
                return;
            }

            string message = formatter(state, exception);
            if (exception is not null)
            {
                message = string.IsNullOrEmpty(message) ? exception.ToString() : message + Environment.NewLine + exception;
            }

            collector.AddLog(logLevel, category, message);
        }
    }
}
