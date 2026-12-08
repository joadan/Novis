# Embedded dashboard sample

A Blazor Web App with its own layout, menu and styles that shows the Novis dashboard on one of its own
pages, **Admin › Scheduler**, instead of as a separate app under `/novis`. All roles run in this process on
the in-memory store.

```powershell
dotnet run --project samples/Novis.Samples.EmbeddedDashboard
```

Then open <http://localhost:5182/admin/scheduler>.

What it takes:

- `builder.Services.AddNovisDashboard()`, with no `MapNovisDashboard`.
- A page with a catch-all route that renders `<NovisDashboard>` with an interactive server render mode
  ([Jobs.razor](Components/Pages/Jobs.razor)).
- The dashboard's stylesheet, `_content/Novis.Dashboard.Components/novis-dashboard.css`, linked in
  [App.razor](Components/App.razor).

The app's stylesheet ([app.css](wwwroot/app.css)) styles headings, links, tables and buttons the way
a CSS framework does, to show the dashboard keeps its own look inside it.
