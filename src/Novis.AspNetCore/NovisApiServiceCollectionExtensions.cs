using Microsoft.Extensions.Options;

using Novis.AspNetCore;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers the Novis HTTP API's settings.</summary>
public static class NovisApiServiceCollectionExtensions
{
    /// <summary>
    /// Configures the Novis HTTP API. Optional: <c>MapNovisApi</c> works with the defaults.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="configure">Changes the defaults.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddNovisApi(this IServiceCollection services, Action<NovisApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        OptionsBuilder<NovisApiOptions> options = services.AddOptions<NovisApiOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        return services;
    }
}
