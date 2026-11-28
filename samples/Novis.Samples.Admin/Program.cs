using Novis;
using Novis.Dashboard.Server;

// The admin app of the two-process setup: only the Dashboard role, and none of the jobs. Everything
// it shows and every command it gives goes through the database it shares with the worker service
// (samples/Novis.Samples.Worker).

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddNovis(novis => novis
    .UseSqliteStore(SampleDatabase.ConnectionString(builder.Configuration), configure: o => o.MigrateOnStartup = true));

builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Dashboard);

// Anonymous access is allowed in Development only; elsewhere set a policy, for example:
//   builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
builder.Services.AddNovisDashboard();

// The same data and commands over HTTP, for scripts and other services (see samples/Novis.Samples.ApiClient).
// The same access rule applies; narrow it with the group, for example
//   app.MapNovisApi("/novis/api").RequireAuthorization("NovisAdmins");
builder.Services.AddNovisApi();

WebApplication app = builder.Build();
app.MapNovisDashboard("/novis");
app.MapNovisApi("/novis/api");
app.MapGet("/", () => Results.Redirect("/novis"));
app.Run();
