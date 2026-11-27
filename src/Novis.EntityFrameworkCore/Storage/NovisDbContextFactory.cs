using Microsoft.EntityFrameworkCore;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>Creates a provider package's context with the options it configured.</summary>
internal sealed class NovisDbContextFactory
{
    private readonly DbContextOptions _options;
    private readonly Func<DbContextOptions, NovisDbContext> _create;

    /// <param name="configureProvider">Sets the provider, its connection, and Novis's migrations assembly and history table.</param>
    /// <param name="configureDbContext">The host's further configuration (logging, interceptors), if any.</param>
    /// <param name="create">Creates the provider's context.</param>
    public NovisDbContextFactory(
        Action<DbContextOptionsBuilder> configureProvider,
        Action<DbContextOptionsBuilder>? configureDbContext,
        Func<DbContextOptions, NovisDbContext> create)
    {
        ArgumentNullException.ThrowIfNull(configureProvider);
        ArgumentNullException.ThrowIfNull(create);

        DbContextOptionsBuilder builder = new();
        configureProvider(builder);
        configureDbContext?.Invoke(builder);
        builder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);

        _options = builder.Options;
        _create = create;
    }

    /// <summary>Creates a context; the caller disposes it.</summary>
    public NovisDbContext Create() => _create(_options);
}
