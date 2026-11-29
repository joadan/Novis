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
    public static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;
        NovisApiOptions options = http.RequestServices.GetRequiredService<IOptions<NovisApiOptions>>().Value;
        bool allowed = (options.AllowAnonymous ?? http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
            || http.User.Identity?.IsAuthenticated == true;

        return allowed ? await next(context).ConfigureAwait(false) : await RefuseAsync(http).ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses an anonymous caller: the host's challenge when it has an authentication scheme (a bearer
    /// handler answers 401 with <c>WWW-Authenticate</c>), else a bare 401.
    /// </summary>
    private static async Task<IResult> RefuseAsync(HttpContext context)
    {
        IAuthenticationSchemeProvider? schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
        bool canChallenge = schemes is not null && await schemes.GetDefaultChallengeSchemeAsync().ConfigureAwait(false) is not null;
        return canChallenge ? TypedResults.Challenge() : TypedResults.Unauthorized();
    }
}
