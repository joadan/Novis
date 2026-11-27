using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Novis.EntityFrameworkCore.Storage;
using Novis.Storage;
using Novis.Storage.Contracts;

using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Novis.EntityFrameworkCore.Tests;

/// <summary>
/// A fresh database for one test class, created through Novis's migrations. Tests in a class run
/// one at a time and each starts from empty tables; classes run in parallel on their own databases.
/// </summary>
public abstract class TestDatabase : IAsyncLifetime
{
    /// <summary>Set in CI, where a provider that can't run is a failure rather than a skip.</summary>
    private static readonly bool Required = Environment.GetEnvironmentVariable("NOVIS_TEST_REQUIRE_DATABASES") is "1" or "true";

    private readonly List<ServiceProvider> _providers = [];

    /// <summary>Why the database is unavailable; <see langword="null"/> when it is.</summary>
    public string? SkipReason { get; private set; }

    /// <summary>The connection string of this class's database.</summary>
    public string ConnectionString { get; private set; } = "";

    /// <summary>Chooses this provider's store.</summary>
    public abstract void UseStore(NovisBuilder novis, string connectionString, Action<NovisEntityFrameworkCoreOptions>? configure = null);

    /// <summary>Returns the connection string of a new, not yet created database, or throws <see cref="SkipException"/>.</summary>
    protected abstract Task<string> CreateConnectionStringAsync();

    public async ValueTask InitializeAsync()
    {
        try
        {
            ConnectionString = await CreateConnectionStringAsync();
        }
        catch (SkipException e) when (!Required)
        {
            SkipReason = e.Message;
            return;
        }

        await using ServiceProvider services = Services(TimeProvider.System);
        await services.MigrateNovisDatabaseAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (ServiceProvider provider in _providers)
        {
            await provider.DisposeAsync();
        }

        if (SkipReason is null)
        {
            await using ServiceProvider services = Services(TimeProvider.System);
            await using NovisDbContext db = services.GetRequiredService<NovisDbContextFactory>().Create();
            await db.Database.EnsureDeletedAsync();
        }

        await OnDisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Services with this database's store, as a host would build them.</summary>
    public ServiceProvider Services(TimeProvider time, Action<NovisEntityFrameworkCoreOptions>? configure = null)
    {
        ServiceCollection services = new();
        services.AddSingleton(time);
        services.AddNovis(novis => UseStore(novis, ConnectionString, configure));
        return services.BuildServiceProvider();
    }

    /// <summary>Empties every table and returns stores that timestamp events with <paramref name="time"/>.</summary>
    public async ValueTask<StoreSet> CreateStoresAsync(TimeProvider time)
    {
        if (SkipReason is not null)
        {
            Assert.Skip(SkipReason);
        }

        ServiceProvider services = Services(time);
        _providers.Add(services);

        await using NovisDbContext db = services.GetRequiredService<NovisDbContextFactory>().Create();
        CancellationToken ct = TestContext.Current.CancellationToken;
        await db.Runs.ExecuteDeleteAsync(ct);
        await db.Jobs.ExecuteDeleteAsync(ct);
        await db.Events.ExecuteDeleteAsync(ct);
        await db.Output.ExecuteDeleteAsync(ct);
        await db.History.ExecuteDeleteAsync(ct);
        await db.Servers.ExecuteDeleteAsync(ct);
        await db.Counters.ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, 0L), ct);

        return new StoreSet(
            services.GetRequiredService<IJobStore>(),
            services.GetRequiredService<IJobEventStore>(),
            services.GetRequiredService<IJobHistoryStore>());
    }

    protected virtual Task OnDisposeAsync() => Task.CompletedTask;

    /// <summary>A unique database name.</summary>
    protected static string NewDatabaseName() => $"novis_test_{Guid.NewGuid():N}";
}

/// <summary>The provider can't run here; the message says why and how to run it.</summary>
public sealed class SkipException(string message) : Exception(message)
{
    public static string FirstLine(Exception e) => e.Message.Split('\n')[0].Trim();
}

/// <summary>A SQLite file in the temp folder.</summary>
public sealed class SqliteDatabase : TestDatabase
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), NewDatabaseName() + ".db");

    public override void UseStore(NovisBuilder novis, string connectionString, Action<NovisEntityFrameworkCoreOptions>? configure = null) =>
        novis.UseSqliteStore(connectionString, configure: configure);

    protected override Task<string> CreateConnectionStringAsync() =>
        Task.FromResult(new SqliteConnectionStringBuilder { DataSource = _path }.ToString());

    protected override Task OnDisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            File.Delete(file);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// SQL Server: the server in <c>NOVIS_TEST_SQLSERVER</c> (for example LocalDB), or else a container
/// shared by all test classes.
/// </summary>
public sealed class SqlServerDatabase : TestDatabase
{
    private static readonly Lazy<Task<string>> Server = new(StartServerAsync);

    public override void UseStore(NovisBuilder novis, string connectionString, Action<NovisEntityFrameworkCoreOptions>? configure = null) =>
        novis.UseSqlServerStore(connectionString, configure: configure);

    protected override async Task<string> CreateConnectionStringAsync() =>
        new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(await Server.Value) { InitialCatalog = NewDatabaseName() }.ToString();

    private static async Task<string> StartServerAsync()
    {
        if (Environment.GetEnvironmentVariable("NOVIS_TEST_SQLSERVER") is { Length: > 0 } configured)
        {
            return configured;
        }

        MsSqlContainer container;
        try
        {
            container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
            await container.StartAsync();
        }
        catch (Exception e)
        {
            throw new SkipException(
                $"SQL Server tests need Docker (Testcontainers) or NOVIS_TEST_SQLSERVER set to a server connection string. ({SkipException.FirstLine(e)})");
        }

        return container.GetConnectionString();
    }
}

/// <summary>PostgreSQL: the server in <c>NOVIS_TEST_POSTGRESQL</c>, or else a container shared by all test classes.</summary>
public sealed class PostgreSqlDatabase : TestDatabase
{
    private static readonly Lazy<Task<string>> Server = new(StartServerAsync);

    public override void UseStore(NovisBuilder novis, string connectionString, Action<NovisEntityFrameworkCoreOptions>? configure = null) =>
        novis.UsePostgreSqlStore(connectionString, configure: configure);

    protected override async Task<string> CreateConnectionStringAsync() =>
        new Npgsql.NpgsqlConnectionStringBuilder(await Server.Value) { Database = NewDatabaseName() }.ToString();

    private static async Task<string> StartServerAsync()
    {
        if (Environment.GetEnvironmentVariable("NOVIS_TEST_POSTGRESQL") is { Length: > 0 } configured)
        {
            return configured;
        }

        PostgreSqlContainer container;
        try
        {
            container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await container.StartAsync();
        }
        catch (Exception e)
        {
            throw new SkipException(
                $"PostgreSQL tests need Docker (Testcontainers) or NOVIS_TEST_POSTGRESQL set to a server connection string. ({SkipException.FirstLine(e)})");
        }

        return container.GetConnectionString();
    }
}
