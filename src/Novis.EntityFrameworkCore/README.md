# Novis on Entity Framework Core

Novis's stores in a database, so several processes share them: typically a worker service
(`Scheduler | Worker`, with the jobs) and an admin app (`Dashboard` only, without the jobs).

| Package | Database | Use |
|---|---|---|
| `Novis.EntityFrameworkCore.SqlServer` | SQL Server, Azure SQL | `UseSqlServerStore(connectionString)` |
| `Novis.EntityFrameworkCore.PostgreSql` | PostgreSQL | `UsePostgreSqlStore(connectionString)` |
| `Novis.EntityFrameworkCore.Sqlite` | SQLite | `UseSqliteStore(connectionString)`: development, tests, one machine |

Each depends on `Novis.EntityFrameworkCore` (the stores and model) and on its EF Core 10 provider,
and supports the database versions that provider supports.

```csharp
builder.Services.AddNovis(novis => novis
    .UseSqlServerStore(builder.Configuration.GetConnectionString("Novis")!,
        sqlServer: sql => sql.EnableRetryOnFailure())
    .AddJob<SendDigestJob>());
```

## Its own tables

Novis uses its own `DbContext`, never the host's: tables in schema `novis` (prefix `Novis` on
SQLite, which has no schemas), its own migrations, and its own history table
`novis.__NovisMigrationsHistory`. It can share a database with the host's own model, and the
host's migrations never see Novis's.

## Creating and upgrading the tables

Pick one:

- **At deployment (recommended):** `await host.Services.MigrateNovisDatabaseAsync();` from a
  deployment step or before `host.RunAsync()`. Safe from several processes at once: EF Core takes a
  migration lock.
- **On startup:** `UseSqlServerStore(cs, configure: o => o.MigrateOnStartup = true)` migrates
  before any Novis role starts. Convenient for development and small deployments.
- **By a DBA:** `host.Services.GetNovisMigrationScript()` returns an idempotent SQL script (SQL
  Server and PostgreSQL; EF Core can't write idempotent scripts for SQLite).

Novis updates that change the tables ship a new migration in each provider package.

## Logging

Novis's context logs nothing by default (its pollers query every second). To see its SQL:

```csharp
.UseSqlServerStore(cs, configure: o => o.ConfigureDbContext = db => db.UseLoggerFactory(loggerFactory))
```

## Trimming and native AOT

EF Core is not trimming- or AOT-safe, so these packages aren't either: the `Use…Store` methods carry
`RequiresUnreferencedCode` and `RequiresDynamicCode`. The `Novis` package itself stays AOT-compatible.

## Adding a migration (maintainers)

After changing the model in `Storage/NovisDbContext.cs`, add a migration to every provider package.
`tools/Novis.EntityFrameworkCore.Design` is the startup project, and `dotnet-ef` is a local tool
(`dotnet tool restore`):

```powershell
foreach ($p in 'SqlServer', 'PostgreSql', 'Sqlite') {
    dotnet ef migrations add <Name> --project "src/Novis.EntityFrameworkCore.$p" `
        --startup-project tools/Novis.EntityFrameworkCore.Design --context "${p}NovisDbContext" `
        --output-dir Migrations --framework net10.0
}
```

`MigrationTests` fails while the model and the migrations differ.
