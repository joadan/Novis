using Novis;
using Novis.Dashboard.Server;
using Novis.Samples.EmbeddedDashboard.Components;
using Novis.Samples.Jobs;

// A Blazor Web App of its own (its layout, menu and styles) with the Novis dashboard on one of its
// pages, Admin › Scheduler, instead of as a separate app under /novis. All roles run in this process on
// the in-memory store, as in Novis.Samples.Dashboard.

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddSampleJobs());

// The dashboard's services, without MapNovisDashboard: the app's own page shows it. The access rules
// apply to the embedded dashboard too; anonymous users are allowed in Development only. With sign-in,
// set a policy, for example
//   builder.Services.AddNovisDashboard(o => o.AuthorizationPolicy = "NovisAdmins");
// and put [Authorize(Policy = "NovisAdmins")] on the page as well.
builder.Services.AddNovisDashboard();

WebApplication app = builder.Build();

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
