using System.Globalization;

namespace Novis.Dashboard.Server.Components;

/// <summary>The schedule editor's presets.</summary>
internal enum PresetKind
{
    Minutes,
    Hourly,
    Daily,
    Weekdays,
    Weekly,
}

/// <summary>
/// The values a preset takes: the interval for <see cref="PresetKind.Minutes"/>, the minute past the
/// hour for <see cref="PresetKind.Hourly"/>, the time of day for the rest, and the weekday for
/// <see cref="PresetKind.Weekly"/>. Each preset keeps its own while another is selected.
/// </summary>
internal sealed record PresetValues
{
    public int IntervalMinutes { get; init; } = 15;

    public int MinuteOfHour { get; init; }

    public TimeOnly Time { get; init; } = new(6, 0);

    public DayOfWeek Day { get; init; } = DayOfWeek.Monday;
}

/// <summary>
/// Builds the presets' cron expressions (six fields, with seconds) and recognises them again, so the
/// editor can open on the preset a schedule already uses.
/// </summary>
internal static class SchedulePresets
{
    /// <summary>Intervals that divide the hour, so runs stay evenly spaced across the full hour.</summary>
    public static readonly int[] Intervals = [1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30];

    public static readonly PresetKind[] All = [PresetKind.Minutes, PresetKind.Hourly, PresetKind.Daily, PresetKind.Weekdays, PresetKind.Weekly];

    /// <summary>Monday first, the way a week reads in a picker.</summary>
    public static readonly DayOfWeek[] Days =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string Cron(PresetKind kind, PresetValues values) => kind switch
    {
        PresetKind.Minutes => values.IntervalMinutes <= 1 ? "0 * * * * *" : $"0 */{values.IntervalMinutes} * * * *",
        PresetKind.Hourly => $"0 {values.MinuteOfHour} * * * *",
        PresetKind.Daily => $"0 {values.Time.Minute} {values.Time.Hour} * * *",
        PresetKind.Weekdays => $"0 {values.Time.Minute} {values.Time.Hour} * * 1-5",
        _ => $"0 {values.Time.Minute} {values.Time.Hour} * * {(int)values.Day}",
    };

    public static string Label(PresetKind kind, PresetValues values) => kind switch
    {
        PresetKind.Minutes => values.IntervalMinutes <= 1 ? "Every minute" : $"Every {values.IntervalMinutes} minutes",
        PresetKind.Hourly => "Every hour",
        PresetKind.Daily => "Every day",
        PresetKind.Weekdays => "Weekdays",
        _ => "Every week",
    };

    public static string Detail(PresetKind kind, PresetValues values) => kind switch
    {
        PresetKind.Minutes => MinutesDetail(values.IntervalMinutes),
        PresetKind.Hourly => values.MinuteOfHour == 0 ? "On the hour" : $"At :{values.MinuteOfHour:00} past the hour",
        PresetKind.Daily => $"At {Clock(values.Time)}",
        PresetKind.Weekdays => $"Monday to Friday at {Clock(values.Time)}",
        _ => $"{values.Day} at {Clock(values.Time)}",
    };

    public static string Clock(TimeOnly time) => time.ToString("HH:mm", Culture);

    /// <summary>
    /// The preset that produces <paramref name="cron"/> and its values, or <see langword="null"/>
    /// when no preset does (the editor then opens on the Cron expression tab).
    /// </summary>
    public static (PresetKind Kind, PresetValues Values)? Match(string? cron)
    {
        string[] f = (cron ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length != 6 || f[0] != "0" || f[3] != "*" || f[4] != "*")
        {
            return null;
        }

        (string min, string hour, string weekday) = (f[1], f[2], f[5]);
        if (hour == "*" && weekday == "*")
        {
            if (min == "*")
            {
                return (PresetKind.Minutes, new PresetValues { IntervalMinutes = 1 });
            }

            if (min.StartsWith("*/", StringComparison.Ordinal) && Number(min[2..]) is { } step && Intervals.Contains(step))
            {
                return (PresetKind.Minutes, new PresetValues { IntervalMinutes = step });
            }

            return Number(min) is { } minute and <= 59 ? (PresetKind.Hourly, new PresetValues { MinuteOfHour = minute }) : null;
        }

        if (Number(min) is not { } m || m > 59 || Number(hour) is not { } h || h > 23)
        {
            return null;
        }

        PresetValues values = new() { Time = new TimeOnly(h, m) };
        if (weekday == "*")
        {
            return (PresetKind.Daily, values);
        }

        if (weekday is "1-5" or "MON-FRI")
        {
            return (PresetKind.Weekdays, values);
        }

        return Weekday(weekday) is { } day ? (PresetKind.Weekly, values with { Day = day }) : null;
    }

    private static string MinutesDetail(int interval)
    {
        if (interval <= 1)
        {
            return "At the start of every minute";
        }

        int count = 60 / interval;
        if (count > 4)
        {
            return $"At :00, :{interval:00}, :{2 * interval:00} and so on";
        }

        string[] marks = [.. Enumerable.Range(0, count).Select(i => $":{i * interval:00}")];
        return $"At {string.Join(", ", marks[..^1])} and {marks[^1]}";
    }

    private static int? Number(string field) =>
        field.Length is > 0 and <= 2 && int.TryParse(field, NumberStyles.None, Culture, out int n) ? n : null;

    private static DayOfWeek? Weekday(string field)
    {
        if (Number(field) is { } n and <= 7)
        {
            return (DayOfWeek)(n % 7);
        }

        foreach (DayOfWeek day in Days)
        {
            if (day.ToString()[..3].Equals(field, StringComparison.OrdinalIgnoreCase))
            {
                return day;
            }
        }

        return null;
    }
}
