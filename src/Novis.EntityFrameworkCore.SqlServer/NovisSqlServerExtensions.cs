using System.Diagnostics.CodeAnalysis;

using Microsoft.EntityFrameworkCore.Infrastructure;

using Novis.EntityFrameworkCore;
using Novis.EntityFrameworkCore.SqlServer;

namespace Novis;

/// <summary>Stores Novis's state in SQL Server or Azure SQL.</summary>
public static class NovisSqlServerExtensions
{
    /// <summary>
    /// Keeps jobs, runs, servers, events, output, and history in SQL Server, so several processes
    /// (for example a worker service and an admin app with only the Dashboard role) share them.
    /// Novis uses its own tables in schema <c>novis</c>, its own migrations, and its own migrations
    /// history table, so the database can be shared with the host's own model.
    /// </summary>
    /// <param name="builder">The Novis builder.</param>
    /// <param name="connectionString">The connection string.</param>
    /// <param name="sqlServer">Further SQL Server options, for example <c>sql =&gt; sql.EnableRetryOnFailure()</c>.</param>
    /// <param name="configure">Novis's options for the store, such as <see cref="NovisEntityFrameworkCoreOptions.MigrateOnStartup"/>.</param>
    /// <example>
    /// <code>
    /// builder.Services.AddNovis(novis => novis
    ///     .UseSqlServerStore(builder.Configuration.GetConnectionString("Novis")!)
    ///     .AddJob&lt;SendDigestJob&gt;());
    /// </code>
    /// </example>
    [RequiresUnreferencedCode(NovisEntityFrameworkCoreRegistration.AotMessage)]
    [RequiresDynamicCode(NovisEntityFrameworkCoreRegistration.AotMessage)]
    public static NovisBuilder UseSqlServerStore(
        this NovisBuilder builder,
        string connectionString,
        Action<SqlServerDbContextOptionsBuilder>? sqlServer = null,
        Action<NovisEntityFrameworkCoreOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionString);

        return NovisEntityFrameworkCoreRegistration.UseStore(
            builder,
            db => SqlServerNovisDbContext.Configure(db, connectionString, sqlServer),
            static options => new SqlServerNovisDbContext(options),
            configure);
    }
}
