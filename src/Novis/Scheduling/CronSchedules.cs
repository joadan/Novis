using System.Collections.Concurrent;

using Cronos;

namespace Novis.Scheduling;

/// <summary>Parses and caches cron expressions and time zones, and computes occurrences.</summary>
internal sealed class CronSchedules
{
    private readonly ConcurrentDictionary<(string Cron, string? TimeZoneId), Schedule> _cache = new();

    /// <summary>
    /// Returns the first occurrence of the job's schedule strictly after <paramref name="after"/>, or
    /// <see langword="null"/> if the expression has no further occurrence.
    /// </summary>
    /// <exception cref="FormatException">The cron expression or time zone is invalid.</exception>
    public DateTimeOffset? GetNextOccurrence(JobDefinition definition, DateTimeOffset after)
    {
        if (definition.Cron is null)
        {
            throw new ArgumentException("The job has no schedule.", nameof(definition));
        }

        Schedule schedule = _cache.GetOrAdd((definition.Cron, definition.TimeZoneId), static key => Schedule.Parse(key.Cron, key.TimeZoneId));
        return schedule.Expression.GetNextOccurrence(after, schedule.TimeZone, inclusive: false);
    }

    private sealed record Schedule(CronExpression Expression, TimeZoneInfo TimeZone)
    {
        public static Schedule Parse(string cron, string? timeZoneId)
        {
            CronExpression expression;
            try
            {
                expression = CronExpression.Parse(cron, CronFormat.IncludeSeconds);
            }
            catch (CronFormatException ex)
            {
                throw new FormatException($"Invalid cron expression '{cron}': {ex.Message}", ex);
            }

            TimeZoneInfo timeZone;
            try
            {
                timeZone = timeZoneId is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                throw new FormatException($"Unknown time zone '{timeZoneId}'.", ex);
            }

            return new Schedule(expression, timeZone);
        }
    }
}
