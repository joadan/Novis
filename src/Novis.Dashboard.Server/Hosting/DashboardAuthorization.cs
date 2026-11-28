using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Novis.Dashboard.Server.Hosting;

/// <summary>
/// Decides who may see the dashboard: <see cref="NovisDashboardOptions.Authorize"/>, else
/// <see cref="NovisDashboardOptions.AuthorizationPolicy"/>, else anonymous only in Development (or per
/// <see cref="NovisDashboardOptions.AllowAnonymous"/>) and any signed-in user otherwise.
/// </summary>
internal static class DashboardAuthorization
{
    public static async ValueTask<bool> IsAllowedAsync(HttpContext context, NovisDashboardOptions options, IHostEnvironment environment)
    {
        if (options.Authorize is { } authorize)
        {
            return await authorize(context).ConfigureAwait(false);
        }

        if (options.AuthorizationPolicy is { } policy)
        {
            IAuthorizationService authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            return (await authorization.AuthorizeAsync(context.User, policy).ConfigureAwait(false)).Succeeded;
        }

        return (options.AllowAnonymous ?? environment.IsDevelopment()) || context.User.Identity?.IsAuthenticated == true;
    }

    /// <summary>Refuses a request: a challenge (sign-in) for anonymous users when the host has a scheme, else 401/403.</summary>
    public static async Task RefuseAsync(HttpContext context)
    {
        bool signedIn = context.User.Identity?.IsAuthenticated == true;
        IAuthenticationSchemeProvider? schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
        if (schemes is not null && await schemes.GetDefaultChallengeSchemeAsync().ConfigureAwait(false) is not null)
        {
            await (signedIn ? context.ForbidAsync() : context.ChallengeAsync()).ConfigureAwait(false);
            return;
        }

        context.Response.StatusCode = signedIn ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
    }
}
