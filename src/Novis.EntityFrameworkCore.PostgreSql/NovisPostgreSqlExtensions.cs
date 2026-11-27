using System.Diagnostics.CodeAnalysis;

using Novis.EntityFrameworkCore;
using Novis.EntityFrameworkCore.PostgreSql;

using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Novis;

/// <summary>Stores Novis's state in PostgreSQL.</summary>
public static class NovisPostgreSqlExtensions
{
    /// <summary>
    /// Keeps jobs, runs, servers, events, output, and history in PostgreSQL, so several processes
    /// (for example a worker service and an admin app with only the Dashboard role) share them.
    /// Novis uses its own tables in schema <c>novis</c>, its own migrations, and its own migrations
    /// history table, so the database can be shared with the host's own model.
    /// </summary>
    /// <param name="builder">The Novis builder.</param>
    /// <param name="connectionString">The connection string.</param>
    /// <param name="npgsql">Further Npgsql options, for example <c>pg =&gt; pg.EnableRetryOnFailure()</c>.</param>
    /// <param name="configure">Novis's options for the store, such as <see cref="NovisEntityFrameworkCoreOptions.MigrateOnStartup"/>.</param>
    /// <example>
    /// <code>
    /// builder.Services.AddNovis(novis => novis
    ///     .UsePostgreSqlStore(builder.Configuration.GetConnectionString("Novis")!)
    ///     .AddJob&lt;SendDigestJob&gt;());
    /// </code>
    /// </example>
    [RequiresUnreferencedCode(NovisEntityFrameworkCoreRegistration.AotMessage)]
    [RequiresDynamicCode(NovisEntityFrameworkCoreRegistration.AotMessage)]
    public static NovisBuilder UsePostgreSqlStore(
        this NovisBuilder builder,
        string connectionString,
        Action<NpgsqlDbContextOptionsBuilder>? npgsql = null,
        Action<NovisEntityFrameworkCoreOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionString);

        return NovisEntityFrameworkCoreRegistration.UseStore(
            builder,
            db => PostgreSqlNovisDbContext.Configure(db, connectionString, npgsql),
            static options => new PostgreSqlNovisDbContext(options),
            configure);
    }
}
