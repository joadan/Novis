# Novis

A .NET job scheduler (working name). `Design.md` is the design (the owner's document): read it
before adding or changing features. Record where the code differs from it in
`docs/implementation-notes.md`, not in `Design.md`.

## Status

Early design. Core contracts are in `src/Novis`, with an in-memory store
(`Novis.Storage.InMemory`), and the Scheduler and Worker roles wired up through `AddNovis`. The
dashboard's pages are in `src/Novis.Dashboard.Components`, shared by the Blazor Server host
(`src/Novis.Dashboard.Server`; run `samples/Novis.Samples.Dashboard` to see it, or
`samples/Novis.Samples.EmbeddedDashboard` for `<NovisDashboard>` on a page of a host Blazor app) and the WebAssembly host
(`src/Novis.Dashboard.WebAssembly`, which embeds the published `src/Novis.Dashboard.WebAssembly.App`;
`pwsh samples/run-two-process.ps1 -WebAssembly`).
The EF Core stores are in `src/Novis.EntityFrameworkCore` plus one package per provider (`.SqlServer`,
`.PostgreSql`, `.Sqlite`); `pwsh samples/run-two-process.ps1` runs a worker service and an admin app on
one database. The HTTP API (minimal API endpoints, server-sent events) is in `src/Novis.AspNetCore` and
its typed client in `src/Novis.Client`. The source generator (`src/Novis.Generators`, shipped inside
the Novis package) finds job classes, reports mistakes as compile errors (NOVIS001–008) and
generates an internal `AddJobs()`; a project in this repo with jobs references it as an analyzer
(see `samples/Novis.Samples.Jobs`). Store behaviour is pinned by the contract suites in `tests/Novis.Storage.Contracts`; the
SQL Server and PostgreSQL tests need Docker, or `NOVIS_TEST_SQLSERVER` / `NOVIS_TEST_POSTGRESQL`, and
are skipped otherwise. The docs site (`site/`) is two Blazor WebAssembly apps, the docs (Markdown in
`site/Novis.Docs/Content`) and a live demo that runs Novis in the browser; `pwsh site/build.ps1` builds it, and
`.github/workflows/pages.yml` publishes it to GitHub Pages. Update the docs pages when a feature changes.
Versions come from `version.json` (Nerdbank.GitVersioning); releases are cut by the **Create Release**
workflow with NuGet Trusted Publishing (see `docs/releasing.md`), and `CHANGELOG.md` lists what each release changed.
Examples and samples must not use HVAC domains. Decisions and open questions are in
`docs/implementation-notes.md`. Build with `dotnet build` and test with `dotnet test` from the repo
root (xUnit v3 on Microsoft.Testing.Platform, opted into through `global.json`).

## Git

- Work on a branch and open a PR against `master` once a remote exists.
