namespace Novis.AspNetCore;

/// <summary>Settings for the Novis HTTP API (<see cref="Microsoft.AspNetCore.Builder.NovisApiEndpointRouteBuilderExtensions.MapNovisApi"/>).</summary>
public sealed class NovisApiOptions
{
    /// <summary>
    /// Whether anonymous callers may use the API. <see langword="null"/> (the default) allows them only
    /// in the Development environment; elsewhere the caller must be authenticated. Set it to
    /// <see langword="true"/> when your own authorization decides instead, for example a policy added
    /// with <c>RequireAuthorization</c> on the group <c>MapNovisApi</c> returns that admits callers
    /// without an identity.
    /// </summary>
    public bool? AllowAnonymous { get; set; }

    /// <summary>
    /// Whether failed runs include full exception details (stack traces). <see langword="null"/> (the
    /// default) includes them only in the Development environment; the exception type and message are
    /// always included.
    /// </summary>
    public bool? ShowErrorDetails { get; set; }
}
