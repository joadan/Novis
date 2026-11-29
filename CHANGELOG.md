# Changelog

Novis's packages share one version, from [version.json](version.json) and the git height
(Nerdbank.GitVersioning). Preview versions may change APIs; breaking changes are called out here.

## 0.1 preview

The first preview on nuget.org.

- **Jobs:** `[RecurringJob]` with six-field cron (with seconds) and IANA time zones, and `[Job]` for
  jobs that only run when triggered. Each run gets its own DI scope, progress reports, and captured log
  output. Overlap, misfire, retry with backoff, and timeout policies, all overridable in configuration.
- **Source generator:** writes `AddJobs()` and reports mistakes as build errors (NOVIS001–008).
- **Roles:** Scheduler, Worker and Dashboard, in one process or split across several. Atomic claiming
  and leases make each occurrence run once across instances.
- **Stores:** in memory, and EF Core on SQL Server, PostgreSQL and SQLite, with migrations in their own
  `novis` schema.
- **Dashboard:** live runs, output, history, run now, pause, cancel, and schedule overrides, as Blazor
  Server (`Novis.Dashboard.Server`) or WebAssembly (`Novis.Dashboard.WebAssembly`).
- **HTTP API and client:** minimal API endpoints with server-sent events (`Novis.AspNetCore`) and a
  typed client (`Novis.Client`).
- **Telemetry:** OpenTelemetry traces and metrics under the name `Novis`.
