using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Novis.EntityFrameworkCore.Storage;
using Novis.Storage;
using Novis.Storage.Contracts;

namespace Novis.EntityFrameworkCore.Tests;

/// <summary>Novis's shipped migrations, per provider.</summary>
public abstract class MigrationTests(TestDatabase database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Shipped_migrations_match_the_model_and_are_all_applied()
    {
        await database.CreateStoresAsync(TimeProvider.System); // skips when the provider can't run
        await using ServiceProvider services = database.Services(TimeProvider.System);
        await using NovisDbContext db = services.GetRequiredService<NovisDbContextFactory>().Create();

        // A model change without a migration fails here: add one (see the package README).
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(Ct), m => m.EndsWith("_Initial", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_migration_script_creates_the_tables_and_is_idempotent_by_default()
    {
        await database.CreateStoresAsync(TimeProvider.System);
        await using ServiceProvider services = database.Services(TimeProvider.System);

        string plain = services.GetNovisMigrationScript(idempotent: false);
        Assert.Contains("Runs", plain, StringComparison.Ordinal);
        Assert.Contains("__NovisMigrationsHistory", plain, StringComparison.Ordinal);

        if (SupportsIdempotentScripts)
        {
            Assert.NotEqual(plain, services.GetNovisMigrationScript());
        }
        else
        {
            Assert.Throws<NotSupportedException>(() => services.GetNovisMigrationScript());
        }
    }

    /// <summary>EF Core can't write idempotent scripts for SQLite.</summary>
    protected virtual bool SupportsIdempotentScripts => true;

    [Fact]
    public async Task Migrating_an_up_to_date_database_changes_nothing()
    {
        StoreSet stores = await database.CreateStoresAsync(TimeProvider.System);
        await stores.Jobs.UpsertDefinitionsAsync([new JobDefinition { Name = "kept" }], Ct);

        await using ServiceProvider services = database.Services(TimeProvider.System);
        await services.MigrateNovisDatabaseAsync(Ct);

        Assert.Equal("kept", Assert.Single(await stores.Jobs.GetDefinitionsAsync(Ct)).Name);
        Assert.Equal(1, await stores.Events.GetLastPositionAsync(Ct));
    }
}

public sealed class SqliteMigrationTests(SqliteDatabase database) : MigrationTests(database), IClassFixture<SqliteDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected override bool SupportsIdempotentScripts => false;

    [Fact]
    public async Task Hosts_starting_together_with_MigrateOnStartup_create_the_database_once()
    {
        string path = Path.Combine(Path.GetTempPath(), $"novis_test_{Guid.NewGuid():N}.db");
        string connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        try
        {
            IHost[] hosts = [.. Enumerable.Range(0, 3).Select(_ =>
            {
                HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
                builder.Services.AddNovis(novis => novis.UseSqliteStore(connectionString, configure: o => o.MigrateOnStartup = true));
                builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Dashboard);
                return builder.Build();
            })];

            await Task.WhenAll(hosts.Select(h => h.StartAsync(Ct)));

            // Each registers itself, which needs the tables.
            IJobStore store = hosts[0].Services.GetRequiredService<IJobStore>();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            while ((await store.GetServersAsync(Ct)).Count < 3)
            {
                await Task.Delay(50, timeout.Token);
            }

            await using NovisDbContext db = hosts[0].Services.GetRequiredService<NovisDbContextFactory>().Create();
            Assert.Equal("wal", (await db.Database.SqlQueryRaw<string>("PRAGMA journal_mode").ToListAsync(Ct)).Single(), ignoreCase: true);

            foreach (IHost host in hosts)
            {
                await host.StopAsync(Ct);
                host.Dispose();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                File.Delete(file);
            }
        }
    }
}

public sealed class SqlServerMigrationTests(SqlServerDatabase database) : MigrationTests(database), IClassFixture<SqlServerDatabase>;

public sealed class PostgreSqlMigrationTests(PostgreSqlDatabase database) : MigrationTests(database), IClassFixture<PostgreSqlDatabase>;
