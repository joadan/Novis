using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Novis.EntityFrameworkCore.Storage;

namespace Novis.EntityFrameworkCore;

/// <summary>Creates and upgrades Novis's tables.</summary>
public static class NovisDatabaseExtensions
{
    /// <summary>
    /// Applies Novis's pending migrations to the database of the EF Core store (for example
    /// <c>UseSqlServerStore</c>): creates the <c>novis</c> schema and its tables on first use, and
    /// upgrades them after a Novis update. Safe to run from several processes at once.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="cancellationToken">Cancels the migration.</param>
    /// <example>
    /// <code>
    /// IHost host = builder.Build();
    /// await host.Services.MigrateNovisDatabaseAsync();
    /// await host.RunAsync();
    /// </code>
    /// </example>
    public static async Task MigrateNovisDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        await using NovisDbContext db = Factory(services).Create();
        await db.PrepareDatabaseAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the SQL that creates or upgrades Novis's tables, for a database administrator to
    /// review and apply instead of <see cref="MigrateNovisDatabaseAsync"/>. The idempotent script
    /// (the default) checks Novis's migrations history table and applies only what is missing.
    /// </summary>
    /// <exception cref="NotSupportedException">An idempotent script was asked for on SQLite, which EF Core can't write.</exception>
    /// <param name="services">The host's services.</param>
    /// <param name="idempotent">Whether the script may run against a database at any earlier version.</param>
    public static string GetNovisMigrationScript(this IServiceProvider services, bool idempotent = true)
    {
        ArgumentNullException.ThrowIfNull(services);

        using NovisDbContext db = Factory(services).Create();
        return db.GetService<IMigrator>().GenerateScript(
            options: idempotent ? MigrationsSqlGenerationOptions.Idempotent : MigrationsSqlGenerationOptions.Default);
    }

    private static NovisDbContextFactory Factory(IServiceProvider services) =>
        services.GetService<NovisDbContextFactory>()
            ?? throw new InvalidOperationException("Novis isn't using Entity Framework Core: choose an EF Core store in AddNovis, such as UseSqlServerStore.");
}
