using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

using Novis.EntityFrameworkCore.Storage;
using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis.EntityFrameworkCore;

/// <summary>
/// Registers the EF Core stores. Called by the provider packages' <c>Use…Store</c> methods
/// (<c>UseSqlServerStore</c>, <c>UsePostgreSqlStore</c>, <c>UseSqliteStore</c>), not by hosts.
/// </summary>
internal static class NovisEntityFrameworkCoreRegistration
{
    /// <summary>The reason the <c>Use…Store</c> methods carry trimming and AOT attributes.</summary>
    public const string AotMessage = "Entity Framework Core is not compatible with trimming and native AOT.";

    public static NovisBuilder UseStore(
        NovisBuilder builder,
        Action<DbContextOptionsBuilder> configureProvider,
        Func<DbContextOptions, NovisDbContext> createContext,
        Action<NovisEntityFrameworkCoreOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        NovisEntityFrameworkCoreOptions options = new();
        configure?.Invoke(options);

        IServiceCollection services = builder.Services;
        services.RemoveAll<InMemoryJobStore>();
        services.RemoveAll<IJobStore>();
        services.RemoveAll<IJobEventStore>();
        services.RemoveAll<IJobHistoryStore>();
        services.RemoveAll<NovisDbContextFactory>();
        services.RemoveAll<StoreDatabase>();

        services.AddSingleton(new NovisDbContextFactory(configureProvider, options.ConfigureDbContext, createContext));
        services.AddSingleton(static sp => new StoreDatabase(
            sp.GetRequiredService<NovisDbContextFactory>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<IJobStore>(static sp => new EfJobStore(sp.GetRequiredService<StoreDatabase>()));
        services.AddSingleton<IJobEventStore>(static sp => new EfJobEventStore(sp.GetRequiredService<StoreDatabase>()));
        services.AddSingleton<IJobHistoryStore>(static sp => new EfJobHistoryStore(sp.GetRequiredService<StoreDatabase>()));

        if (options.MigrateOnStartup)
        {
            // Registered inside AddNovis's configure callback, so before Novis's own hosted
            // services: hosted services start in registration order.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, NovisMigrationService>());
        }

        return builder;
    }
}
