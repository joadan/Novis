The dashboard shows your jobs as they run and lets you act on them. It has an overview of running
and failing jobs with every job's next run, and a page per job. A job's page shows the active run's
live progress and log output, the history, upcoming occurrences, and the commands: **Run now**,
pause, cancel, and **Edit schedule**.

The [live demo](demo/) is the real dashboard, running with Novis in your browser.

The dashboard comes in two packages with the same pages. Pick the one that suits your app. If your
app is a Blazor Web App itself, you can also put the dashboard
[on a page of your own](docs/dashboard#embedding-the-dashboard-in-your-blazor-app).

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

## Embedding the dashboard in your Blazor app

If your admin app is a Blazor Web App with interactive server rendering, the Blazor Server dashboard
can sit on one of its own pages, in its layout and under its menu, instead of under a separate base
path. Register the services as usual, but don't call `MapNovisDashboard`:

```csharp
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
// ...
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
```

Add a page with a catch-all route and put `NovisDashboard` on it:

```razor
@page "/admin/scheduler/{*Path}"
@using Novis.Dashboard.Server
@attribute [Authorize(Policy = "NovisAdmins")]

<NovisDashboard @rendermode="InteractiveServer" BasePath="admin/scheduler" Path="@Path" />

@code {
    [Parameter]
    public string? Path { get; set; }
}
```

`BasePath` is the page's path relative to your app's base address. The dashboard picks its own page
(the overview or a job) from `Path`, and its links start with `BasePath`, so the overview is at
`/admin/scheduler` and a job at `/admin/scheduler/jobs/{name}` (the dashboard adds `jobs/` itself, so name
the page for the area, such as `scheduler`, rather than `jobs`). It needs an interactive server render mode,
on the component as above or on the page; without one, it shows a notice saying so.

Link the dashboard's stylesheet in your `App.razor`:

```html
<link rel="stylesheet" href="@Assets["_content/Novis.Dashboard.Components/novis-dashboard.css"]" />
```

Every rule in it is scoped to the dashboard, so it leaves the rest of your app alone, and it puts
back the browser defaults the dashboard needs where your app's styles (Bootstrap, Tabler and the like)
would otherwise reach in. To match your app's look, override its tokens:

```css
.nv-root { --nv-accent: #0054A6; --nv-accent-hover: #003D7A; --nv-font: inherit; }
```

| `NovisDashboard` parameter | Meaning |
| --- | --- |
| `BasePath` | The page's path, such as `admin/scheduler`. |
| `Path` | The page's catch-all route parameter. |
| `TopBar` | `Compact` (the default): the dashboard's sections, search and live indicator. `Full`: also the Novis name, as in the standalone dashboard. `None`: no bar, for when your menu is enough. |

**Who may see it.** The dashboard applies the [same rules](docs/dashboard#who-may-see-it) inside your page:
`AuthorizationPolicy`, else signed-in users only outside Development, or `AllowAnonymous`. Protect
the page with `[Authorize]` as well, so users are sent to sign in. The `Authorize` callback can't apply
here, because it needs the HTTP request, which a live connection doesn't have: with only a callback
set, the embedded dashboard refuses everyone and says why. Set `AuthorizationPolicy` instead, which
works in both places.

[samples/Novis.Samples.EmbeddedDashboard](https://github.com/joadan/Novis/tree/master/samples/Novis.Samples.EmbeddedDashboard)
is a complete example.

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
| `Authorize` | Your own check, `Func<HttpContext, ValueTask<bool>>`. It runs for every request, including the live connection. Not for an [embedded dashboard](docs/dashboard#embedding-the-dashboard-in-your-blazor-app). |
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
