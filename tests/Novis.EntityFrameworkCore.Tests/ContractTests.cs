using Novis.Storage.Contracts;

namespace Novis.EntityFrameworkCore.Tests;

// The contract suites on every provider. Each class gets its own database (see TestDatabase).

public sealed class SqliteJobStoreTests(SqliteDatabase database) : JobStoreContract, IClassFixture<SqliteDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class SqliteJobEventStoreTests(SqliteDatabase database) : JobEventStoreContract, IClassFixture<SqliteDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class SqliteJobHistoryStoreTests(SqliteDatabase database) : JobHistoryStoreContract, IClassFixture<SqliteDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class SqlServerJobStoreTests(SqlServerDatabase database) : JobStoreContract, IClassFixture<SqlServerDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class SqlServerJobEventStoreTests(SqlServerDatabase database) : JobEventStoreContract, IClassFixture<SqlServerDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class SqlServerJobHistoryStoreTests(SqlServerDatabase database) : JobHistoryStoreContract, IClassFixture<SqlServerDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class PostgreSqlJobStoreTests(PostgreSqlDatabase database) : JobStoreContract, IClassFixture<PostgreSqlDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class PostgreSqlJobEventStoreTests(PostgreSqlDatabase database) : JobEventStoreContract, IClassFixture<PostgreSqlDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}

public sealed class PostgreSqlJobHistoryStoreTests(PostgreSqlDatabase database) : JobHistoryStoreContract, IClassFixture<PostgreSqlDatabase>
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => database.CreateStoresAsync(time);
}
