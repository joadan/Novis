using Novis;
using Novis.Dashboard.Server;
using Novis.Samples.Jobs;

// One process with all roles (Scheduler, Worker, Dashboard) on the in-memory store: the quickest
// way to see the dashboard. For the production shape, a worker service and an admin app sharing one
// database, see samples/Novis.Samples.Worker and samples/Novis.Samples.Admin.

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddSampleJobs());

// Anonymous access is allowed in Development only; elsewhere set a policy, for example:
//   builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
builder.Services.AddNovisDashboard();

WebApplication app = builder.Build();
app.MapNovisDashboard("/novis");
app.MapGet("/", () => Results.Redirect("/novis"));
app.Run();
