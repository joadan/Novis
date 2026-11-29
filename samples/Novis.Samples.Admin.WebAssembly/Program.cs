using Novis;
using Novis.Dashboard.WebAssembly;

// The admin app of the two-process setup, with the WebAssembly dashboard instead of the Blazor Server
// one: the dashboard runs in the browser and talks to the Novis HTTP API this app serves next to it.
// Like the Blazor Server admin app (samples/Novis.Samples.Admin), it has none of the jobs and shares
// its database with the worker service (samples/Novis.Samples.Worker).

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddNovis(novis => novis
    .UseSqliteStore(SampleDatabase.ConnectionString(builder.Configuration), configure: o => o.MigrateOnStartup = true));

// Only the Dashboard role (turned on by AddNovisDashboard): no scheduling or running here.
builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.None);

// Anonymous access is allowed in Development only; elsewhere narrow it with the group, for example
//   app.MapNovisDashboard("/novis").RequireAuthorization("NovisAdmins");
builder.Services.AddNovisDashboard();

WebApplication app = builder.Build();
app.MapNovisDashboard("/novis");
app.MapGet("/", () => Results.Redirect("/novis/"));
app.Run();
