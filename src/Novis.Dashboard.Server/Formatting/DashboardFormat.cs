using System.Globalization;

namespace Novis.Dashboard.Server.Formatting;

/// <summary>Text for times, durations, and counts, in the dashboard's display time zone.</summary>
internal sealed class DashboardFormat(TimeZoneInfo timeZone)
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public TimeZoneInfo TimeZone { get; } = timeZone;

    /// <summary>"in 14 min", "3 s ago", "just now".</summary>
    public static string Relative(DateTimeOffset when, DateTimeOffset now)
    {
        TimeSpan delta = when - now;
        if (delta.Duration() < TimeSpan.FromSeconds(1))
        {
            return "just now";
        }

        string span = Span(delta.Duration());
        return delta > TimeSpan.Zero ? $"in {span}" : $"{span} ago";
    }

    /// <summary>"42 s", "1 min 11 s", "2 h 26 min", "3 d 4 h".</summary>
    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.FromSeconds(1))
        {
            return $"{span.TotalMilliseconds.ToString("0", Culture)} ms";
        }

        if (span < TimeSpan.FromMinutes(1))
        {
            return $"{span.Seconds} s";
        }

        if (span < TimeSpan.FromHours(1))
        {
            return span.Seconds == 0 || span >= TimeSpan.FromMinutes(10) ? $"{span.Minutes} min" : $"{span.Minutes} min {span.Seconds} s";
        }

        if (span < TimeSpan.FromDays(1))
        {
            return span.Minutes == 0 ? $"{span.Hours} h" : $"{span.Hours} h {span.Minutes} min";
        }

        return span.Hours == 0 ? $"{span.Days} d" : $"{span.Days} d {span.Hours} h";
    }

    /// <summary>"Today 09:00", "Yesterday 23:15", "Tomorrow 07:00", or "26 Nov 09:00" ("Thu 26 Nov 09:00" with <paramref name="weekday"/>).</summary>
    public string Day(DateTimeOffset when, DateTimeOffset now, bool seconds = false, bool weekday = false)
    {
        DateTime local = TimeZoneInfo.ConvertTime(when, TimeZone).DateTime;
        DateTime today = TimeZoneInfo.ConvertTime(now, TimeZone).Date;
        string time = local.ToString(seconds ? "HH:mm:ss" : "HH:mm", Culture);
        return (local.Date - today).Days switch
        {
            0 => $"Today {time}",
            -1 => $"Yesterday {time}",
            1 => $"Tomorrow {time}",
            _ => $"{local.ToString(weekday ? "ddd d MMM" : "d MMM", Culture)} {time}",
        };
    }

    /// <summary>"10:00:41.736", for log lines.</summary>
    public string ClockWithMilliseconds(DateTimeOffset when) =>
        TimeZoneInfo.ConvertTime(when, TimeZone).ToString("HH:mm:ss.fff", Culture);

    /// <summary>The display zone's short name, for footnotes.</summary>
    public string ZoneName => TimeZone.Id;

    public static string Count(int value) => value.ToString("#,0", Culture);

    public static string Percent(double fraction) => (fraction * 100).ToString(fraction is > 0.99 and < 1 ? "0.0" : "0.#", Culture) + "%";
}
