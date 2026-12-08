# Changelog

Novis's packages share one version, from [version.json](version.json) and the git height
(Nerdbank.GitVersioning). Preview versions may change APIs; breaking changes are called out here.

## Unreleased

- **Dashboard:** the search box shows one focus ring instead of two. The input drew its own outline
  inside the box's ring ([#30](https://github.com/joadan/Novis/pull/30)).
- **Docs and sample:** the embedded dashboard's example page is now at `admin/scheduler` rather than
  `admin/jobs`, since the dashboard adds its own `jobs/` segment and job pages were at
  `/admin/jobs/jobs/{name}`. Name your page for the area, such as `scheduler`
  ([#29](https://github.com/joadan/Novis/pull/29)).

## 0.1.9-preview

- **Dashboard (Blazor Server):** the live connection now works in a host that has endpoints of its own
  (Razor components, controllers, a catch-all route). The host's routing could already pick one of its
  endpoints for `{base}/_blazor/negotiate` before the dashboard's branch ran, so negotiation failed with
  a 405 or an antiforgery error and run now, pause, cancel and live updates did nothing
  ([#25](https://github.com/joadan/Novis/issues/25)).
- **Dashboard:** the pill says "Connecting" until the page is live, instead of "Live" from the start.
- **Dashboard (Blazor Server): embed it in your own Blazor app.** `<NovisDashboard BasePath Path>` puts
  the dashboard on a page of a Blazor Web App, in its layout, under any route, with a compact or no top
  bar. It applies the dashboard's access rules itself. The stylesheet is now also a static web asset,
  `_content/Novis.Dashboard.Components/novis-dashboard.css`. See "Embedding the dashboard in your Blazor
  app" in the docs and `samples/Novis.Samples.EmbeddedDashboard`
  ([#24](https://github.com/joadan/Novis/issues/24)).
- **Dashboard styles:** the theme tokens and base rules moved from `body.nv-body` to the dashboard's root
  element, `.nv-root`. A host that set `data-theme` or overrode tokens on the body should do it on
  `.nv-root` (or keep `data-theme` on the body, which still works).

## 0.1.3-preview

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
