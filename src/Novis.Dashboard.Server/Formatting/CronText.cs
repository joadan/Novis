using System.Globalization;

namespace Novis.Dashboard.Server.Formatting;

/// <summary>
/// Describes common six-field cron expressions in plain words ("Every day at 07:00"). Anything it
/// doesn't recognise reads "Custom schedule"; the expression itself is always shown next to it.
/// </summary>
internal static class CronText
{
    private static readonly string[] DayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    public static string Describe(string cron)
    {
        string[] f = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length != 6 || f[4] != "*")
        {
            return "Custom schedule";
        }

        (string sec, string min, string hour, string day, string weekday) = (f[0], f[1], f[2], f[3], f[5]);
        bool everyDay = day is "*" or "?" && weekday is "*" or "?";

        if (everyDay && hour == "*")
        {
            if (min == "*")
            {
                return sec == "*" ? "Every second" : Step(sec) is { } s ? Every(s, "second") : sec == "0" ? "Every minute" : "Custom schedule";
            }

            if (sec == "0")
            {
                if (Step(min) is { } m)
                {
                    return Every(m, "minute");
                }

                if (Number(min) is { } minute)
                {
                    return minute == 0 ? "Every hour, on the hour" : $"Every hour at :{minute:00}";
                }
            }

            return "Custom schedule";
        }

        if (everyDay && Step(hour) is { } h && sec == "0" && Number(min) is { } atMinute)
        {
            return atMinute == 0 ? Every(h, "hour") : $"{Every(h, "hour")} at :{atMinute:00}";
        }

        if (Time(sec, min, hour) is not { } time)
        {
            return "Custom schedule";
        }

        if (everyDay)
        {
            return $"Every day at {time}";
        }

        if (day is "*" or "?")
        {
            return weekday switch
            {
                "1-5" or "MON-FRI" => $"Weekdays at {time}",
                "0,6" or "6,0" or "SAT,SUN" or "SUN,SAT" => $"Weekends at {time}",
                _ when DayOfWeek(weekday) is { } d => $"Every {DayNames[d]} at {time}",
                _ => "Custom schedule",
            };
        }

        return weekday is "*" or "?" && Number(day) is { } dayOfMonth and >= 1 and <= 31
            ? $"Monthly on day {dayOfMonth} at {time}"
            : "Custom schedule";
    }

    private static string Every(int step, string unit) => step == 1 ? $"Every {unit}" : $"Every {step} {unit}s";

    private static int? Step(string field) =>
        field.StartsWith("*/", StringComparison.Ordinal) && Number(field[2..]) is { } n and > 0 ? n : null;

    private static int? Number(string field) =>
        int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    private static string? Time(string sec, string min, string hour)
    {
        if (Number(sec) is not { } s || Number(min) is not { } m || Number(hour) is not { } h || s > 59 || m > 59 || h > 23)
        {
            return null;
        }

        return s == 0 ? $"{h:00}:{m:00}" : $"{h:00}:{m:00}:{s:00}";
    }

    private static int? DayOfWeek(string field)
    {
        if (Number(field) is { } n and >= 0 and <= 7)
        {
            return n % 7;
        }

        int index = Array.FindIndex(DayNames, d => d[..3].Equals(field, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : null;
    }
}
