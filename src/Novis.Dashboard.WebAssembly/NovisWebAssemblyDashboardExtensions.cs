using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using Novis.AspNetCore;
using Novis.Dashboard.WebAssembly.Hosting;

namespace Novis.Dashboard.WebAssembly;

/// <summary>Serves the Novis dashboard as a Blazor WebAssembly app from an ASP.NET Core app.</summary>
public static class NovisWebAssemblyDashboardExtensions
{
    /// <summary>
    /// Adds what the dashboard needs: the Novis HTTP API's options and this process's Dashboard role,
    /// which runs the event poller behind the dashboard's live updates. Call <c>AddNovis</c> with the
    /// same store as the workers too.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="configure">Changes the API's defaults, such as who may use it.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddNovisDashboard(this IServiceCollection services, Action<NovisApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.PostConfigure<NovisOptions>(static o => o.Roles |= NovisRoles.Dashboard);
        return services.AddNovisApi(configure);
    }

    /// <summary>
    /// Serves the dashboard under <paramref name="basePath"/>, with the Novis HTTP API it runs on at
    /// <c>{basePath}/api</c>. The dashboard runs in the browser and reads and acts only through that
    /// API, so the host needs no Blazor setup, only <c>AddNovis</c> with the store the workers use and
    /// <see cref="AddNovisDashboard"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Access: the same rule as the API (<see cref="NovisApiOptions"/>): anonymous callers only in
    /// Development unless <see cref="NovisApiOptions.AllowAnonymous"/> says otherwise, elsewhere any
    /// authenticated caller. Narrow it with the returned group, for example
    /// <c>app.MapNovisDashboard().RequireAuthorization("ops")</c>; it covers the page, the app's files
    /// and the API.
    /// </para>
    /// <para>
    /// The app's files are embedded in this package and served with an ETag; a browser revalidates
    /// them on each load and downloads them again only after an upgrade.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// builder.Services.AddNovis(novis => novis.UseSqlServerStore(connectionString));
    /// builder.Services.AddNovisDashboard();
    /// // ...
    /// app.MapNovisDashboard("/novis").RequireAuthorization("ops");
    /// </code>
    /// </example>
    /// <param name="endpoints">The app.</param>
    /// <param name="basePath">Where the dashboard lives, such as <c>/novis</c>.</param>
    /// <returns>The group the dashboard and its API are in, for authorization, rate limiting and the like.</returns>
    public static RouteGroupBuilder MapNovisDashboard(this IEndpointRouteBuilder endpoints, string basePath = "/novis")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        string prefix = basePath.TrimEnd('/');
        if (prefix.Length == 0 || prefix[0] != '/')
        {
            throw new ArgumentException("The dashboard needs a base path such as /novis.", nameof(basePath));
        }

        DashboardAppFiles files = DashboardAppFiles.Instance;
        RouteGroupBuilder group = endpoints.MapGroup(prefix);
        group.WithTags("Novis");
        group.MapNovisApi("/api");

        // Everything else is the app: a file it published, or its page for any other path, where
        // the app's router takes over. A RequestDelegate, not a lambda with parameters, so no
        // reflection (the package stays trim-safe); endpoint filters don't run for it, so the page
        // checks the API's access rule itself. The other files hold no data and are served to anyone.
        group.MapMethods("/{**path}", [HttpMethods.Get, HttpMethods.Head], async context =>
        {
            string path = context.GetRouteValue("path") as string ?? "";
            if (path.Length == 0 && !(context.Request.Path.Value ?? "").EndsWith('/'))
            {
                // The page's relative URLs need the trailing slash.
                context.Response.Redirect($"{context.Request.PathBase}{context.Request.Path}/{context.Request.QueryString}");
                return;
            }

            if (files.TryGet(path, out AppFile? file) && path != DashboardAppFiles.IndexPath)
            {
                await file.WriteAsync(context).ConfigureAwait(false);
            }
            else if (Path.HasExtension(path) || path.StartsWith("api/", StringComparison.Ordinal) || path == "api")
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
            else if (!ApiAccess.IsAllowed(context))
            {
                await (await ApiAccess.RefuseAsync(context).ConfigureAwait(false)).ExecuteAsync(context).ConfigureAwait(false);
            }
            else
            {
                await files.Index($"{context.Request.PathBase}{prefix}/").WriteAsync(context).ConfigureAwait(false);
            }
        }).ExcludeFromDescription();

        return group;
    }
}
