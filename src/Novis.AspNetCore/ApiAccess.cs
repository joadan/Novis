using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Novis.AspNetCore;

/// <summary>
/// The API's default access rule, the same as the dashboard's: anonymous callers only in Development
/// (or per <see cref="NovisApiOptions.AllowAnonymous"/>), otherwise any authenticated caller. A policy
/// the host adds to the group runs first, in the authorization middleware.
/// </summary>
internal static class ApiAccess
{
    public static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        IsAllowed(context.HttpContext) ? await next(context).ConfigureAwait(false) : await RefuseAsync(context.HttpContext).ConfigureAwait(false);

    /// <summary>Whether the caller may use the API (and the WebAssembly dashboard's page).</summary>
    public static bool IsAllowed(HttpContext http)
    {
        NovisApiOptions options = http.RequestServices.GetRequiredService<IOptions<NovisApiOptions>>().Value;
        return (options.AllowAnonymous ?? http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
            || http.User.Identity?.IsAuthenticated == true;
    }

    /// <summary>
    /// Refuses an anonymous caller: the host's challenge when it has an authentication scheme (a bearer
    /// handler answers 401 with <c>WWW-Authenticate</c>), else a bare 401.
    /// </summary>
    public static async Task<IResult> RefuseAsync(HttpContext context)
    {
        IAuthenticationSchemeProvider? schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
        bool canChallenge = schemes is not null && await schemes.GetDefaultChallengeSchemeAsync().ConfigureAwait(false) is not null;
        return canChallenge ? TypedResults.Challenge() : TypedResults.Unauthorized();
    }
}
