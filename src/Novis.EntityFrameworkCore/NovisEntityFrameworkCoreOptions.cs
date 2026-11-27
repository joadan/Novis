using Microsoft.EntityFrameworkCore;

namespace Novis.EntityFrameworkCore;

/// <summary>
/// Options for the EF Core stores, set when choosing one, for example
/// <c>UseSqlServerStore(connectionString, configure: o =&gt; o.MigrateOnStartup = true)</c>.
/// </summary>
public sealed class NovisEntityFrameworkCoreOptions
{
    /// <summary>
    /// Creates or upgrades Novis's tables when the host starts, before any Novis role runs.
    /// Off by default: in production, apply migrations as part of deployment instead (see
    /// <see cref="NovisDatabaseExtensions.MigrateNovisDatabaseAsync"/>). Several processes starting
    /// at once are safe; EF Core takes a migration lock.
    /// </summary>
    public bool MigrateOnStartup { get; set; }

    /// <summary>
    /// Further configuration of Novis's <c>DbContext</c>, applied after the provider: logging,
    /// interceptors, and the like. Novis's context logs nothing unless a logger factory is set here.
    /// </summary>
    public Action<DbContextOptionsBuilder>? ConfigureDbContext { get; set; }
}
