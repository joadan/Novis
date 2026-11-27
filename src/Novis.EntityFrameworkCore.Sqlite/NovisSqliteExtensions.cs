using System.Diagnostics.CodeAnalysis;

using Microsoft.EntityFrameworkCore.Infrastructure;

using Novis.EntityFrameworkCore;
using Novis.EntityFrameworkCore.Sqlite;

namespace Novis;

/// <summary>Stores Novis's state in SQLite.</summary>
public static class NovisSqliteExtensions
{
    /// <summary>
    /// Keeps jobs, runs, servers, events, output, and history in a SQLite file, so several
    /// processes on one machine share them. Meant for development, tests, and small single-machine
    /// deployments; use SQL Server or PostgreSQL when processes run on several machines. Novis's
    /// tables are prefixed with <c>Novis</c>; it switches the file to write-ahead logging when it
    /// migrates the database.
    /// </summary>
    /// <param name="builder">The Novis builder.</param>
    /// <param name="connectionString">The connection string, for example <c>Data Source=novis.db</c>.</param>
    /// <param name="sqlite">Further SQLite options.</param>
    /// <param name="configure">Novis's options for the store, such as <see cref="NovisEntityFrameworkCoreOptions.MigrateOnStartup"/>.</param>
    [RequiresUnreferencedCode(NovisEntityFrameworkCoreRegistration.AotMessage)]
    [RequiresDynamicCode(NovisEntityFrameworkCoreRegistration.AotMessage)]
    public static NovisBuilder UseSqliteStore(
        this NovisBuilder builder,
        string connectionString,
        Action<SqliteDbContextOptionsBuilder>? sqlite = null,
        Action<NovisEntityFrameworkCoreOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionString);

        return NovisEntityFrameworkCoreRegistration.UseStore(
            builder,
            db => SqliteNovisDbContext.Configure(db, connectionString, sqlite),
            static options => new SqliteNovisDbContext(options),
            configure);
    }
}
