# Samples

| Sample | Shows |
|---|---|
| [Novis.Samples.Dashboard](Novis.Samples.Dashboard/README.md) | Every role in one process on the in-memory store, with the dashboard. The quickest look. |
| [Novis.Samples.EmbeddedDashboard](Novis.Samples.EmbeddedDashboard/README.md) | The dashboard on a page of a Blazor Web App of its own, in that app's layout and menu. |
| Novis.Samples.Worker and Novis.Samples.Admin | The production shape: a worker service and an admin app as two processes sharing one database. |
| Novis.Samples.Admin.WebAssembly | The same admin app with the WebAssembly dashboard: a plain ASP.NET Core app, the dashboard runs in the browser. |
| Novis.Samples.ApiClient | A console app that runs a job through the HTTP API with `Novis.Client` and follows it to the end. |
| Novis.Samples.Jobs | The sample jobs, used by the dashboard sample and the worker. |

## Two processes, one database

```powershell
pwsh samples/run-two-process.ps1
```

Then open <http://localhost:5190/novis>. Ctrl+C stops both processes.

For the WebAssembly dashboard instead of the Blazor Server one:

```powershell
pwsh samples/run-two-process.ps1 -WebAssembly
```

Then open <http://localhost:5191/novis>.

The script builds both apps and starts the worker service in the background and the admin app in
the foreground. They share a SQLite file in the temp folder (`novis-sample.db`; set
`ConnectionStrings:Novis` in both to use another). Both create the tables on startup
(`MigrateOnStartup`). SQLite keeps the sample to one command with nothing to install; for processes
on several machines use `UseSqlServerStore` or `UsePostgreSqlStore` instead, and nothing else
changes.

| Process | Roles | Has the jobs | Novis calls |
|---|---|---|---|
| `Novis.Samples.Worker` (worker service) | `Scheduler \| Worker` | yes | `AddNovis(n => n.UseSqliteStore(...).AddSampleJobs())` |
| `Novis.Samples.Admin` (web app) | `Dashboard` | no | `AddNovis(n => n.UseSqliteStore(...))`, `AddNovisDashboard()`, `MapNovisDashboard("/novis")`, `MapNovisApi("/novis/api")` |
| `Novis.Samples.Admin.WebAssembly` (web app) | `Dashboard` | no | `AddNovis(n => n.UseSqliteStore(...))`, then `AddNovisDashboard()` and `MapNovisDashboard("/novis")` from `Novis.Dashboard.WebAssembly`, which also maps the API at `/novis/api` |

Everything the admin app shows comes from the database: the worker publishes its job definitions
there, and runs, progress, output, and state changes reach the admin app through the event log.
Commands go the other way the same way: **Run now** inserts a run that the worker claims, and
**Cancel run** reaches the running job through the event log within about half a second.

To run them by hand instead, in two terminals:

```powershell
dotnet run --project samples/Novis.Samples.Worker
```

```powershell
dotnet run --project samples/Novis.Samples.Admin
```

## The HTTP API

The admin app also maps the HTTP API at <http://localhost:5190/novis/api> (try
<http://localhost:5190/novis/api/jobs>). With the two processes running, in another terminal:

```powershell
dotnet run --project samples/Novis.Samples.ApiClient
```

It lists the jobs, runs `rebuild-search-index` (or the job named as its first argument), prints the
run's output and progress as it goes, and exits with 0 if the run succeeded. It references only
`Novis.Client`: no store, no jobs. Set `NOVIS_API` to point it at another address.
