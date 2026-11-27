using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;

using Novis.EntityFrameworkCore.Storage;
using Novis.Storage;

namespace Novis.EntityFrameworkCore.Sqlite;

/// <summary>
/// Novis's context on SQLite; its migrations are in this assembly. SQLite has one writer at a time,
/// and EF Core starts transactions with <c>BEGIN IMMEDIATE</c>, so each of Novis's write transactions
/// runs alone and plain queries are enough where the server providers need row locks.
/// </summary>
internal sealed class SqliteNovisDbContext(DbContextOptions options) : NovisDbContext(options)
{
    // SQLite has no schemas; the prefix keeps Novis's tables apart from the host's.
    protected internal override string? TableSchema => null;

    protected internal override string TablePrefix => "Novis";

    protected internal override string ExclusiveRunFilter => "\"IsExclusive\" = 1";

    /// <summary>Configures the provider for Novis: migrations from this assembly, history in <c>__NovisMigrationsHistory</c>.</summary>
    public static void Configure(DbContextOptionsBuilder builder, string connectionString, Action<SqliteDbContextOptionsBuilder>? sqlite) =>
        builder.UseSqlite(connectionString, lite =>
        {
            lite.MigrationsAssembly(typeof(SqliteNovisDbContext).Assembly.GetName().Name);
            lite.MigrationsHistoryTable(MigrationsHistoryTable);
            sqlite?.Invoke(lite);
        });

    public override Task<List<RunRow>> LockClaimableRunsAsync(RunClaimRequest request, CancellationToken cancellationToken) =>
        Runs.AsTracking()
            .Where(r => r.Status == JobRunStatus.Pending
                && r.DueAt <= request.Now
                && request.Queues.Contains(r.Queue)
                && request.JobNames.Contains(r.JobName))
            .OrderBy(r => r.DueAt)
            .ThenBy(r => r.EnqueuedAt)
            .Take(request.MaxCount)
            .ToListAsync(cancellationToken);

    /// <summary>Write-ahead logging, so readers in other processes don't block the writer or each other.</summary>
    public override Task PrepareDatabaseAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
}

/// <summary>Lets <c>dotnet ef migrations add</c> build the model; the database is never opened.</summary>
internal sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteNovisDbContext>
{
    public SqliteNovisDbContext CreateDbContext(string[] args)
    {
        DbContextOptionsBuilder builder = new();
        SqliteNovisDbContext.Configure(builder, "Data Source=design-time.db", null);
        return new SqliteNovisDbContext(builder.Options);
    }
}
