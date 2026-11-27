using System.Globalization;
using System.Text;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;

using Novis.EntityFrameworkCore.Storage;
using Novis.Storage;

namespace Novis.EntityFrameworkCore.SqlServer;

/// <summary>Novis's context on SQL Server and Azure SQL; its migrations are in this assembly.</summary>
internal sealed class SqlServerNovisDbContext(DbContextOptions options) : NovisDbContext(options)
{
    protected internal override string ExclusiveRunFilter => "[IsExclusive] = 1";

    // The default collations are case-insensitive; job names are case-sensitive.
    protected internal override string? NameCollation => "Latin1_General_100_BIN2";

    /// <summary>Configures the provider for Novis: migrations from this assembly, history in <c>novis.__NovisMigrationsHistory</c>.</summary>
    public static void Configure(DbContextOptionsBuilder builder, string connectionString, Action<SqlServerDbContextOptionsBuilder>? sqlServer) =>
        builder.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsAssembly(typeof(SqlServerNovisDbContext).Assembly.GetName().Name);
            sql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);
            sqlServer?.Invoke(sql);
        });

    /// <remarks>
    /// Two steps, because SQL Server holds <c>UPDLOCK</c> on every row a statement reads, not just
    /// on the rows it returns: one locking query would keep other jobs' runs it scanned past locked
    /// until the claim commits, hiding them from other workers.
    /// <list type="number">
    /// <item>Find candidates with short-lived shared locks, skipping rows other transactions hold
    /// (<c>READPAST</c>; <c>READCOMMITTEDLOCK</c> makes it work with read committed snapshot on).</item>
    /// <item>Lock the candidates by primary key with <c>UPDLOCK, READPAST</c>, keeping those still
    /// pending. A candidate another worker took in between is skipped, so two claimers never get
    /// the same run.</item>
    /// </list>
    /// </remarks>
    public override async Task<List<RunRow>> LockClaimableRunsAsync(RunClaimRequest request, CancellationToken cancellationToken)
    {
        List<object> args = [request.MaxCount, request.Now.UtcDateTime];
        StringBuilder sql = new(
            "SELECT TOP ({0}) [Id] AS [Value] FROM [novis].[Runs] WITH (READCOMMITTEDLOCK, READPAST, ROWLOCK) WHERE [Status] = 0 AND [DueAt] <= {1}");
        sql.Append(" AND [Queue] IN (").Append(Placeholders(args, request.Queues)).Append(')');
        sql.Append(" AND [JobName] IN (").Append(Placeholders(args, request.JobNames)).Append(')');
        sql.Append(" ORDER BY [DueAt], [EnqueuedAt]");

        List<Guid> candidates = await Database.SqlQueryRaw<Guid>(sql.ToString(), [.. args])
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return [];
        }

        args = [];
        // Only placeholders are concatenated; the ids are parameters.
        string lockSql = "SELECT * FROM [novis].[Runs] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [Id] IN ("
            + Placeholders(args, candidates.Select(id => (object)id)) + ") AND [Status] = 0";
        List<RunRow> locked = await Runs.FromSqlRaw(lockSql, [.. args])
            .AsTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. locked.OrderBy(r => r.DueAt).ThenBy(r => r.EnqueuedAt)];
    }

    private static string Placeholders(List<object> args, IEnumerable<object> values)
    {
        List<string> placeholders = [];
        foreach (object value in values)
        {
            placeholders.Add(string.Create(CultureInfo.InvariantCulture, $"{{{args.Count}}}"));
            args.Add(value);
        }

        return string.Join(", ", placeholders);
    }
}

/// <summary>Lets <c>dotnet ef migrations add</c> build the model; the connection is never opened.</summary>
internal sealed class SqlServerDesignTimeFactory : IDesignTimeDbContextFactory<SqlServerNovisDbContext>
{
    public SqlServerNovisDbContext CreateDbContext(string[] args)
    {
        DbContextOptionsBuilder builder = new();
        SqlServerNovisDbContext.Configure(builder, "Server=design-time", null);
        return new SqlServerNovisDbContext(builder.Options);
    }
}
