using System.Text.Json;
using System.Text.Json.Serialization;

namespace Novis.Http;

/// <summary>
/// The JSON contract of the Novis HTTP API, shared by the endpoints (<c>Novis.AspNetCore</c>) and the
/// typed client (<c>Novis.Client</c>): web defaults (camelCase), enums as strings, source-generated so
/// both sides work trimmed and with Native AOT. The endpoints write with this context whatever the
/// host's own JSON options are, so a host's naming policy can't break the client.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(JobSummary))]
[JsonSerializable(typeof(IReadOnlyList<JobSummary>))]
[JsonSerializable(typeof(IReadOnlyList<JobRun>))]
[JsonSerializable(typeof(JobHistoryPage))]
[JsonSerializable(typeof(IReadOnlyList<JobServer>))]
[JsonSerializable(typeof(IReadOnlyList<JobRunOutput>))]
[JsonSerializable(typeof(SchedulePreview))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(TriggerResult))]
[JsonSerializable(typeof(ScheduleChangeResult))]
[JsonSerializable(typeof(ScheduleChangeRequest))]
[JsonSerializable(typeof(JobEvent))]
public sealed partial class NovisJsonContext : JsonSerializerContext;

/// <summary>The body of <c>PUT jobs/{name}/schedule</c>; see <see cref="IJobManager.SetScheduleAsync"/>.</summary>
/// <param name="Cron">A six-field cron expression with seconds, or <see langword="null"/> to keep the job's own.</param>
/// <param name="TimeZoneId">An IANA time zone id, or <see langword="null"/> to keep the job's own.</param>
public sealed record ScheduleChangeRequest(string? Cron, string? TimeZoneId);
