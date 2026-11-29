using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Novis;
using Novis.Dashboard;
using Novis.Dashboard.Client;
using Novis.Dashboard.Components;
using Novis.Samples.Jobs;
using Novis.Storage;

// Novis with all three roles on the in-memory store, in the browser tab: the same engine and sample
// jobs as samples/Novis.Samples.Dashboard, with the dashboard calling it in process. Nothing leaves
// the page, and a reload starts over.
WebAssemblyHostBuilder builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Routes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddNovis(novis => novis
    .UseInMemoryStore()
    .AddSampleJobs());
builder.Services.Configure<NovisOptions>(o => o.ServerId = "browser-demo");

builder.Services.AddScoped<IJobDashboardClient>(static sp => new InProcessDashboardClient(
    sp.GetRequiredService<IJobMonitor>(),
    sp.GetRequiredService<IJobManager>(),
    sp.GetRequiredService<IJobEventBus>(),
    sp.GetRequiredService<IJobEventStore>(),
    showErrorDetails: true));
builder.Services.AddDashboardComponents(static _ => new DashboardSettings(TimeZoneInfo.Local));

WebAssemblyHost host = builder.Build();

// A WebAssembly host doesn't run hosted services, so the roles are started here, in registration
// order (the event poller first, as in a generic host). They stop with the tab.
foreach (IHostedService service in host.Services.GetServices<IHostedService>())
{
    await service.StartAsync(CancellationToken.None).ConfigureAwait(false);
}

await host.RunAsync().ConfigureAwait(false);
