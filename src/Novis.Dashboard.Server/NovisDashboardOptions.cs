using Microsoft.AspNetCore.Http;

namespace Novis.Dashboard.Server;

/// <summary>Settings for the Novis dashboard.</summary>
public sealed class NovisDashboardOptions
{
    /// <summary>
    /// The name of an authorization policy a user must satisfy. Takes effect when
    /// <see cref="Authorize"/> isn't set.
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    /// <summary>
    /// Decides whether a request may see the dashboard; overrides <see cref="AuthorizationPolicy"/>.
    /// Runs for every dashboard request, including the live connection.
    /// </summary>
    public Func<HttpContext, ValueTask<bool>>? Authorize { get; set; }

    /// <summary>
    /// Whether anonymous users may see the dashboard when neither <see cref="Authorize"/> nor
    /// <see cref="AuthorizationPolicy"/> is set. <see langword="null"/> (the default) allows them only
    /// in the Development environment; elsewhere any signed-in user may see it.
    /// </summary>
    public bool? AllowAnonymous { get; set; }

    /// <summary>
    /// Whether failed runs show full exception details (stack traces). <see langword="null"/> (the
    /// default) shows them only in the Development environment; the exception type and message are
    /// always shown.
    /// </summary>
    public bool? ShowErrorDetails { get; set; }

    /// <summary>The time zone dates and times are shown in. Defaults to the server's local time zone.</summary>
    public TimeZoneInfo? DisplayTimeZone { get; set; }
}
