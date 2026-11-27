# Novis dashboard sample

A web app with a handful of jobs and the Novis dashboard at `/novis`.

```powershell
dotnet run --project samples/Novis.Samples.Dashboard
```

Then open <http://localhost:5180/novis>. Within a minute you'll see:

- `refresh-exchange-rates` (every 30 s) reporting progress and logging while it runs;
- `sync-product-catalog` (every 20 s) failing about 60 % of the time, so retries, the red strip and
  "Needs attention" show up;
- `send-digest-emails` (every minute), `purge-expired-sessions` (every 15 s);
- `rebuild-search-index`, a job without a schedule: open it and press **Run now** to watch its
  progress and output live, or **Cancel run**.

- `send-sales-report`, weekdays at 06:00 in Europe/Stockholm: open it and press **Edit schedule** to
  pick another preset or type a cron expression, see the next five runs, and save. The job then shows
  **edited** until you press **Reset to code schedule**.

Flip a job's switch to pause it; everything on the page updates without a refresh.

## One process for now

The intended setup is two processes sharing one store:

| Process | Roles | Calls |
|---|---|---|
| Worker service | `Scheduler \| Worker` | `AddNovis(...)` with the jobs |
| Admin app | `Dashboard` | `AddNovis(...)` with the same store, `AddNovisDashboard()`, `MapNovisDashboard("/novis")` |

Novis only has an in-memory store so far, and memory can't be shared between processes, so this
sample runs all roles in one process. Once a shared store exists (the EF Core adapter), the split is
a matter of configuration: the dashboard reaches workers only through the store.

## Access

Anonymous users can see the dashboard only in the Development environment. Elsewhere it needs a
signed-in user by default, or set a policy or a callback:

```csharp
builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
```
