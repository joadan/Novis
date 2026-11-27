using System.Collections.Concurrent;

using Cronos;

namespace Novis.Scheduling;

/// <summary>
/// Parses (and caches) cron expressions and time zones, and computes occurrences. The one place
/// schedules are evaluated, so the scheduler, validation, and previews always agree.
/// </summary>
internal static class CronSchedules
{
    private static readonly ConcurrentDictionary<(string Cron, string? TimeZoneId), Parsed> Cache = new();

    /// <summary>
    /// Returns the first occurrence strictly after <paramref name="after"/>, or
    /// <see langword="null"/> if the expression has no further occurrence.
    /// </summary>
    /// <exception cref="FormatException">The cron expression or time zone is invalid.</exception>
    public static DateTimeOffset? GetNextOccurrence(JobSchedule schedule, DateTimeOffset after)
    {
        Parsed parsed = Parse(schedule);
        return parsed.Expression.GetNextOccurrence(after, parsed.TimeZone, inclusive: false);
    }

    /// <summary>Returns up to <paramref name="count"/> occurrences strictly after <paramref name="after"/>.</summary>
    /// <exception cref="FormatException">The cron expression or time zone is invalid.</exception>
    public static IReadOnlyList<DateTimeOffset> GetOccurrences(JobSchedule schedule, DateTimeOffset after, int count)
    {
        List<DateTimeOffset> occurrences = new(count);
        DateTimeOffset from = after;
        while (occurrences.Count < count && GetNextOccurrence(schedule, from) is { } next)
        {
            occurrences.Add(next);
            from = next;
        }

        return occurrences;
    }

    /// <summary>Checks a cron expression (if given) and a time zone (if given).</summary>
    /// <returns><see cref="ScheduleStatus.Ok"/>, <see cref="ScheduleStatus.InvalidCron"/>, or <see cref="ScheduleStatus.UnknownTimeZone"/>, with a message.</returns>
    public static (ScheduleStatus Status, string? Message) Validate(string? cron, string? timeZoneId)
    {
        if (cron is not null)
        {
            try
            {
                CronExpression.Parse(cron, CronFormat.IncludeSeconds);
            }
            catch (CronFormatException ex)
            {
                return (ScheduleStatus.InvalidCron, $"'{cron}' is not a valid cron expression with seconds (second minute hour day month weekday): {ex.Message}");
            }
        }

        if (timeZoneId is not null && !TryFindTimeZone(timeZoneId, out _))
        {
            return (ScheduleStatus.UnknownTimeZone, $"'{timeZoneId}' is not a known time zone.");
        }

        return (ScheduleStatus.Ok, null);
    }

    private static Parsed Parse(JobSchedule schedule) =>
        Cache.GetOrAdd((schedule.Cron, schedule.TimeZoneId), static key =>
        {
            CronExpression expression;
            try
            {
                expression = CronExpression.Parse(key.Cron, CronFormat.IncludeSeconds);
            }
            catch (CronFormatException ex)
            {
                throw new FormatException($"Invalid cron expression '{key.Cron}': {ex.Message}", ex);
            }

            if (!TryFindTimeZone(key.TimeZoneId, out TimeZoneInfo? timeZone))
            {
                throw new FormatException($"Unknown time zone '{key.TimeZoneId}'.");
            }

            return new Parsed(expression, timeZone);
        });

    private static bool TryFindTimeZone(string? timeZoneId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TimeZoneInfo? timeZone)
    {
        if (timeZoneId is null)
        {
            timeZone = TimeZoneInfo.Utc;
            return true;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out timeZone);
    }

    private sealed record Parsed(CronExpression Expression, TimeZoneInfo TimeZone);
}
