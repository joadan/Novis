using Novis.Client;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers the typed Novis client.</summary>
public static class NovisClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="INovisClient"/> as a typed <see cref="HttpClient"/> for the API at
    /// <paramref name="baseAddress"/> (where <c>MapNovisApi</c> mapped it, for example
    /// <c>https://jobs.example.com/novis/api/</c>).
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="baseAddress">The API's root.</param>
    /// <returns>The HTTP client builder, to add authentication handlers, resilience, and the like.</returns>
    public static IHttpClientBuilder AddNovisClient(this IServiceCollection services, Uri baseAddress)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (!baseAddress.IsAbsoluteUri)
        {
            throw new ArgumentException("The Novis API's address must be absolute, for example https://jobs.example.com/novis/api/.", nameof(baseAddress));
        }

        return services.AddHttpClient<INovisClient, NovisClient>(http => http.BaseAddress = baseAddress);
    }
}
