using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Novis.Dashboard.Components;

namespace Novis.Dashboard;

/// <summary>What the components need from their host, whichever way the dashboard is hosted.</summary>
/// <param name="DisplayTimeZone">The time zone dates and times are shown in.</param>
internal sealed record DashboardSettings(TimeZoneInfo DisplayTimeZone);

/// <summary>Registers the services the dashboard's components use; each host adds its own <see cref="IJobDashboardClient"/>.</summary>
internal static class DashboardComponentServices
{
    public static IServiceCollection AddDashboardComponents(this IServiceCollection services, Func<IServiceProvider, DashboardSettings> settings)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(settings);
        services.TryAddScoped<DashboardData>();
        services.TryAddScoped<LiveStatus>();
        services.TryAddScoped<DialogState>();
        return services;
    }
}
