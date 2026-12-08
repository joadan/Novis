The dashboard shows your jobs as they run and lets you act on them. It has an overview of running
and failing jobs with every job's next run, and a page per job. A job's page shows the active run's
live progress and log output, the history, upcoming occurrences, and the commands: **Run now**,
pause, cancel, and **Edit schedule**.

The [live demo](demo/) is the real dashboard, running with Novis in your browser.

The dashboard comes in two packages with the same pages. Pick the one that suits your app.

## Blazor Server

`Novis.Dashboard.Server` serves the dashboard from your ASP.NET Core app, over a Blazor Server
connection that talks to Novis in the same process.

```csharp
using Novis.Dashboard.Server;

builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
// ...
app.UseAuthentication();
app.UseAuthorization();
app.MapNovisDashboard("/novis");
```

It's a self-contained Blazor app under its base path, with its own pages, styles and connection, so
your app doesn't need to use Blazor or set anything else up. It sits alongside your app's own pages,
controllers and endpoints, including a Blazor Web App with its own Razor components and antiforgery.

## WebAssembly

`Novis.Dashboard.WebAssembly` serves the dashboard as a Blazor WebAssembly app. The browser downloads
it once and then talks to Novis through the [HTTP API](docs/http-api), which the package serves next
to it. Use it when you'd rather not hold a server connection per open dashboard.

```csharp
using Novis.Dashboard.WebAssembly;

builder.Services.AddNovisDashboard();
// ...
app.MapNovisDashboard("/novis").RequireAuthorization("NovisAdmins");
```

The app's files are embedded in the package, so there's nothing to copy or publish. They're served
compressed, and checked for changes on every load, so an upgraded host serves the new dashboard at
once. The API is at `/novis/api`.

## Who may see it

Both dashboards, and the API, let anonymous users in **only in the Development environment**.
Everywhere else a user must be signed in. Narrow it further with an authorization policy:

| Blazor Server option | Meaning |
| --- | --- |
| `AuthorizationPolicy` | A policy the user must satisfy. |
| `Authorize` | Your own check, `Func<HttpContext, ValueTask<bool>>`. It runs for every request, including the live connection. |
| `AllowAnonymous` | `true` lets anyone in, `false` never does. The default (`null`) depends on the environment, as above. |

For the WebAssembly dashboard, use `RequireAuthorization` on the group `MapNovisDashboard` returns, as
in the example. Pass `NovisApiOptions` to `AddNovisDashboard` to set `AllowAnonymous`.

## Error details

A failed run always shows the exception's type and message. Stack traces are shown only in
Development, unless `ShowErrorDetails` says otherwise.

## Time zone

The Blazor Server dashboard shows times in the server's time zone, or in `DisplayTimeZone` if set.
The WebAssembly dashboard uses the browser's.

## Live updates

The dashboard updates as events happen: runs starting and finishing, progress, pauses, and schedule
changes. Those events come from the event log in the store, read by the process's **Dashboard**
role, which `AddNovisDashboard` turns on.
