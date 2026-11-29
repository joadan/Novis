Everything Novis knows is in its store: job definitions, schedules and pause state, queued and
running runs, servers, events, captured output, and history. The roles never talk to each other
directly. A worker service and an admin app work together because they share a store.

## In memory

```csharp
builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddJobs());
```

Fast and needs nothing, but everything is lost when the app stops, and only roles in the same process
share it. Use it for development, tests, and single-instance apps whose job state doesn't matter.

## SQL Server, PostgreSQL and SQLite

The EF Core stores keep Novis in your database, which makes it safe to run several instances. Each
occurrence is claimed atomically, so it runs once, and each run is held under a lease the worker
renews, so a crashed worker's run is picked up again.

```csharp
// Novis.EntityFrameworkCore.SqlServer
novis.UseSqlServerStore(connectionString, sql => sql.EnableRetryOnFailure());

// Novis.EntityFrameworkCore.PostgreSql
novis.UsePostgreSqlStore(connectionString);

// Novis.EntityFrameworkCore.Sqlite
novis.UseSqliteStore("Data Source=novis.db");
```

Novis uses its own tables in a `novis` schema, its own migrations, and its own migrations history
table. It can share a database with your app's own EF Core model without either touching the other.

## Creating the tables

Pick one:

- **On startup:** `configure: o => o.MigrateOnStartup = true` creates the schema on first start and
  upgrades it after a Novis update. It's safe when several instances start at once.
- **From your own startup code:**

  ```csharp
  var app = builder.Build();
  await app.Services.MigrateNovisDatabaseAsync();
  ```

- **As a script** for a database administrator to review and apply:

  ```csharp
  string sql = app.Services.GetNovisMigrationScript();
  ```

  The script is idempotent by default: it checks Novis's migrations history and applies only what's
  missing.

## Housekeeping

The scheduler removes old data on its own, every `HousekeepingInterval` (5 minutes). These are
settings in `NovisSchedulerOptions`:

| Option | Default | What's kept |
| --- | --- | --- |
| `HistoryRetention` | 30 days | Finished runs. `null` keeps them all. |
| `OutputRetention` | 24 hours | Captured log output and progress. |
| `EventRetention` | 1 hour | The event log that drives live updates and cancellation. |

## Your own store

The stores implement three interfaces in `Novis.Storage`: `IJobStore` (definitions, state, runs,
claiming, leases), `IJobEventStore` (events and output), and `IJobHistoryStore` (history). Their
expected behaviour is pinned by the contract test suites in the repository's
`tests/Novis.Storage.Contracts`, which a new store can run against itself.
