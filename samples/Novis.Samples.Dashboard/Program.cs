using Novis;
using Novis.Dashboard;
using Novis.Samples.Dashboard;

// One process with all roles (Scheduler, Worker, Dashboard) on the in-memory store.
//
// The intended production shape is two processes sharing one store: a worker service with
// Roles = Scheduler | Worker, and an admin app with Roles = Dashboard that calls AddNovisDashboard.
// The in-memory store can't be shared between processes, so this sample runs both in one until a
// shared store (the EF Core adapter) exists; see README.md.

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddJob<RefreshExchangeRatesJob>()
    .AddJob<SendDigestEmailsJob>()
    .AddJob<SyncProductCatalogJob>()
    .AddJob<PurgeExpiredSessionsJob>()
    .AddJob<SendSalesReportJob>()
    .AddJob<RebuildSearchIndexJob>());

builder.Services.Configure<NovisWorkerOptions>(o =>
{
    o.Queues.Add("mail");
    o.Queues.Add("integrations");
    o.Queues.Add("maintenance");
});

// Anonymous access is allowed in Development only; elsewhere set a policy, for example:
//   builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
builder.Services.AddNovisDashboard();

WebApplication app = builder.Build();
app.MapNovisDashboard("/novis");
app.MapGet("/", () => Results.Redirect("/novis"));
app.Run();
