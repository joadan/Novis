using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

using Novis.AspNetCore;

// In the namespace of MapGet and friends, so MapNovisApi shows up next to them.
#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.AspNetCore.Builder;
#pragma warning restore IDE0130

/// <summary>Maps the Novis HTTP API.</summary>
public static class NovisApiEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the Novis HTTP API under <paramref name="prefix"/>: jobs, runs, history, servers, schedule
    /// previews, commands, and an event stream (server-sent events). Needs Novis registered with
    /// <c>AddNovis</c>; any role mix works, since every command is a write to the store.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Access: anonymous callers are allowed only in Development unless
    /// <see cref="NovisApiOptions.AllowAnonymous"/> says otherwise; elsewhere any authenticated caller
    /// is allowed. Narrow it with the returned group, for example
    /// <c>app.MapNovisApi().RequireAuthorization("ops")</c>.
    /// </para>
    /// <para>
    /// Responses use <see cref="Novis.Http.NovisJsonContext"/>, not the host's JSON options, so the
    /// typed client (<c>Novis.Client</c>) always understands them.
    /// </para>
    /// </remarks>
    /// <param name="endpoints">The app.</param>
    /// <param name="prefix">Where the API is mapped.</param>
    /// <returns>The group the endpoints are in, for authorization, rate limiting, CORS, and the like.</returns>
    public static RouteGroupBuilder MapNovisApi(this IEndpointRouteBuilder endpoints, string prefix = "/novis/api")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        RouteGroupBuilder group = endpoints.MapGroup(prefix);
        group.WithTags("Novis");
        group.AddEndpointFilter(ApiAccess.FilterAsync);
        NovisApiEndpoints.Map(group);
        return group;
    }
}
