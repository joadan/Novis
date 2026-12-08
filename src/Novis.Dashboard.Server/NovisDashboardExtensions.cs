using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Dashboard.Client;
using Novis.Dashboard.Server.Components;
using Novis.Dashboard.Server.Hosting;
using Novis.Storage;

namespace Novis.Dashboard.Server;

/// <summary>Adds the Novis dashboard to an ASP.NET Core app.</summary>
public static class NovisDashboardExtensions
{
    /// <summary>
    /// Adds the dashboard's services and turns on this process's Dashboard role (which runs the event
    /// poller behind live updates). Call <c>AddNovis</c> with the same store as the workers too.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddNovis(novis => novis.UseInMemoryStore());
    /// builder.Services.Configure&lt;NovisOptions&gt;(o => o.Roles = NovisRoles.Dashboard);
    /// builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "Admins");
    /// // ...
    /// app.MapNovisDashboard("/novis");
    /// </code>
    /// </example>
    public static IServiceCollection AddNovisDashboard(this IServiceCollection services, Action<NovisDashboardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        OptionsBuilder<NovisDashboardOptions> options = services.AddOptions<NovisDashboardOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        services.PostConfigure<NovisOptions>(static o => o.Roles |= NovisRoles.Dashboard);
        services.AddRazorComponents().AddInteractiveServerComponents();
        services.AddDashboardComponents(static sp =>
            new DashboardSettings(sp.GetRequiredService<IOptions<NovisDashboardOptions>>().Value.DisplayTimeZone ?? TimeZoneInfo.Local));
        services.TryAddScoped<IJobDashboardClient>(static sp => new InProcessDashboardClient(
            sp.GetRequiredService<IJobMonitor>(),
            sp.GetRequiredService<IJobManager>(),
            sp.GetRequiredService<IJobEventBus>(),
            sp.GetRequiredService<IJobEventStore>(),
            sp.GetRequiredService<IOptions<NovisDashboardOptions>>().Value.ShowErrorDetails
                ?? sp.GetRequiredService<IHostEnvironment>().IsDevelopment()));
        return services;
    }

    /// <summary>
    /// Serves the dashboard under <paramref name="basePath"/> as its own Blazor Server app (its own
    /// pages, styles, and live connection), behind the authorization in <see cref="NovisDashboardOptions"/>.
    /// Call it after <c>UseAuthentication</c>/<c>UseAuthorization</c> if the host adds them itself.
    /// </summary>
    /// <param name="app">The host app.</param>
    /// <param name="basePath">Where the dashboard lives, such as <c>/novis</c>.</param>
    public static IApplicationBuilder MapNovisDashboard(this IApplicationBuilder app, string basePath = "/novis")
    {
        ArgumentNullException.ThrowIfNull(app);
        PathString path = new(basePath.TrimEnd('/'));
        if (!path.HasValue)
        {
            throw new ArgumentException("The dashboard needs a base path such as /novis.", nameof(basePath));
        }

        // Blazor's framework script comes from the host's static web assets manifest. Without one
        // (a host not built with the Web SDK) the pages still render, but can't go live.
        IHostEnvironment hostEnvironment = app.ApplicationServices.GetRequiredService<IHostEnvironment>();
        bool hasStaticAssets = File.Exists(Path.Combine(AppContext.BaseDirectory, $"{hostEnvironment.ApplicationName}.staticwebassets.endpoints.json"));
        if (!hasStaticAssets)
        {
            DashboardLog.NoStaticAssets(app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger("Novis.Dashboard.Server"), hostEnvironment.ApplicationName);
        }

        return app.Map(path, dashboard =>
        {
            // In a WebApplication the host's routing runs before this branch and may already have
            // picked one of its own endpoints for this path (a 405, or a page that wants an
            // antiforgery token for _blazor/negotiate). UseRouting below keeps an endpoint that is
            // already set, so clear it and let the dashboard's own routing match.
            dashboard.Use(static (context, next) =>
            {
                context.SetEndpoint(null);
                context.Request.RouteValues.Clear();
                return next(context);
            });

            dashboard.Use(static async (context, next) =>
            {
                NovisDashboardOptions options = context.RequestServices.GetRequiredService<IOptions<NovisDashboardOptions>>().Value;
                IHostEnvironment environment = context.RequestServices.GetRequiredService<IHostEnvironment>();
                if (await DashboardAuthorization.IsAllowedAsync(context, options, environment).ConfigureAwait(false))
                {
                    await next(context).ConfigureAwait(false);
                }
                else
                {
                    await DashboardAuthorization.RefuseAsync(context).ConfigureAwait(false);
                }
            });

            dashboard.UseRouting();
            dashboard.UseAntiforgery();
            dashboard.UseEndpoints(endpoints =>
            {
                endpoints.MapGet(DashboardAssets.StylesheetPath, DashboardAssets.ServeStylesheetAsync);
                if (hasStaticAssets)
                {
                    endpoints.MapStaticAssets();
                }

                // The pages live in the shared components assembly.
                endpoints.MapRazorComponents<NovisDashboardApp>()
                    .AddAdditionalAssemblies(typeof(IJobDashboardClient).Assembly)
                    .AddInteractiveServerRenderMode();
            });
        });
    }
}

internal static partial class DashboardLog
{
    [LoggerMessage(3000, LogLevel.Warning, "No static web assets manifest found for {ApplicationName}, so the Novis dashboard can't load Blazor's script and its pages won't update live. Build the host with the Web SDK (Microsoft.NET.Sdk.Web) and RequiresAspNetWebAssets=true, which the Novis.Dashboard.Server package sets.")]
    public static partial void NoStaticAssets(ILogger logger, string applicationName);
}
