using System.Globalization;

using Microsoft.Extensions.Configuration;

using Novis.Scheduling;

namespace Novis.Jobs;

/// <summary>
/// Applies configuration overrides to a job's definition: section <c>Novis:Jobs:&lt;job name&gt;</c>
/// with the attribute's keys (<c>Cron</c>, <c>TimeZone</c>, <c>Queue</c>, <c>Description</c>,
/// <c>Overlap</c>, <c>Misfire</c>, <c>MaxAttempts</c>, <c>TimeoutSeconds</c>). Read key by key, without
/// the reflection-based binder, so it stays AOT-safe. Invalid values fail at startup.
/// </summary>
internal static class JobConfiguration
{
    public const string SectionPath = "Novis:Jobs";

    /// <exception cref="InvalidOperationException">A configured value is invalid.</exception>
    public static JobDefinition Apply(JobDefinition definition, IConfiguration? configuration)
    {
        IConfigurationSection? section = configuration?.GetSection(SectionPath).GetSection(definition.Name);
        if (section is null || !section.Exists())
        {
            return definition;
        }

        JobDefinition result = definition with
        {
            Cron = section["Cron"] ?? definition.Cron,
            TimeZoneId = section["TimeZone"] ?? definition.TimeZoneId,
            Queue = section["Queue"] ?? definition.Queue,
            Description = section["Description"] ?? definition.Description,
            Overlap = ParseEnum(section, "Overlap", definition.Overlap),
            Misfire = ParseEnum(section, "Misfire", definition.Misfire),
        };

        if (ParseInt(section, "MaxAttempts") is { } maxAttempts)
        {
            if (maxAttempts < 1)
            {
                throw Invalid(section, "MaxAttempts", "must be at least 1");
            }

            result = result with
            {
                Retry = maxAttempts == 1
                    ? JobRetryPolicy.None
                    : definition.Retry == JobRetryPolicy.None
                        ? new JobRetryPolicy(maxAttempts, JobRegistration.DefaultRetryInitialDelay, JobRegistration.DefaultRetryBackoffMultiplier, JobRegistration.DefaultRetryMaxDelay)
                        : definition.Retry with { MaxAttempts = maxAttempts },
            };
        }

        if (ParseInt(section, "TimeoutSeconds") is { } timeoutSeconds)
        {
            result = result with { Timeout = timeoutSeconds > 0 ? TimeSpan.FromSeconds(timeoutSeconds) : null };
        }

        (ScheduleStatus status, string? message) = CronSchedules.Validate(
            section["Cron"] is null ? null : result.Cron,
            section["TimeZone"] is null ? null : result.TimeZoneId);
        if (status != ScheduleStatus.Ok)
        {
            throw new InvalidOperationException($"Configuration {section.Path}: {message}");
        }

        return result;
    }

    private static TEnum ParseEnum<TEnum>(IConfigurationSection section, string key, TEnum fallback)
        where TEnum : struct, Enum
    {
        string? value = section[key];
        if (value is null)
        {
            return fallback;
        }

        return Enum.TryParse(value, ignoreCase: true, out TEnum parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw Invalid(section, key, $"must be one of {string.Join(", ", Enum.GetNames<TEnum>())}");
    }

    private static int? ParseInt(IConfigurationSection section, string key)
    {
        string? value = section[key];
        if (value is null)
        {
            return null;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : throw Invalid(section, key, "must be a whole number");
    }

    private static InvalidOperationException Invalid(IConfigurationSection section, string key, string problem) =>
        new($"Configuration {section.Path}:{key} = '{section[key]}' {problem}.");
}
