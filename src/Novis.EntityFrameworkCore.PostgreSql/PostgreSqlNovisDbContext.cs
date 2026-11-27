using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

using Novis.EntityFrameworkCore.Storage;
using Novis.Storage;

using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Novis.EntityFrameworkCore.PostgreSql;

/// <summary>Novis's context on PostgreSQL; its migrations are in this assembly.</summary>
internal sealed class PostgreSqlNovisDbContext(DbContextOptions options) : NovisDbContext(options)
{
    protected internal override string ExclusiveRunFilter => "\"IsExclusive\"";

    // Byte order, like the in-memory store's ordinal comparison.
    protected internal override string? NameCollation => "C";

    /// <summary>Configures the provider for Novis: migrations from this assembly, history in <c>novis.__NovisMigrationsHistory</c>.</summary>
    public static void Configure(DbContextOptionsBuilder builder, string connectionString, Action<NpgsqlDbContextOptionsBuilder>? npgsql) =>
        builder.UseNpgsql(connectionString, pg =>
        {
            pg.MigrationsAssembly(typeof(PostgreSqlNovisDbContext).Assembly.GetName().Name);
            pg.MigrationsHistoryTable(MigrationsHistoryTable, Schema);
            npgsql?.Invoke(pg);
        });

    /// <remarks><c>FOR UPDATE SKIP LOCKED</c>: rows another claimer holds are skipped, and ours stay locked until commit.</remarks>
    public override Task<List<RunRow>> LockClaimableRunsAsync(RunClaimRequest request, CancellationToken cancellationToken) =>
        Runs.FromSqlRaw(
                """
                SELECT * FROM novis."Runs"
                WHERE "Status" = 0 AND "DueAt" <= {0} AND "Queue" = ANY({1}) AND "JobName" = ANY({2})
                ORDER BY "DueAt", "EnqueuedAt"
                LIMIT {3}
                FOR UPDATE SKIP LOCKED
                """,
                request.Now.UtcDateTime,
                request.Queues.ToArray(),
                request.JobNames.ToArray(),
                request.MaxCount)
            .AsTracking()
            .ToListAsync(cancellationToken);
}

/// <summary>Lets <c>dotnet ef migrations add</c> build the model; the connection is never opened.</summary>
internal sealed class PostgreSqlDesignTimeFactory : IDesignTimeDbContextFactory<PostgreSqlNovisDbContext>
{
    public PostgreSqlNovisDbContext CreateDbContext(string[] args)
    {
        DbContextOptionsBuilder builder = new();
        PostgreSqlNovisDbContext.Configure(builder, "Host=design-time", null);
        return new PostgreSqlNovisDbContext(builder.Options);
    }
}
