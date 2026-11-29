using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;

using Novis.Client;
using Novis.Dashboard;
using Novis.Dashboard.Client;
using Novis.Dashboard.Components;

WebAssemblyHostBuilder builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Routes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The host serves this app under its base path (/novis/) and the API next to it (/novis/api/), so
// API calls go to the same origin, with the same cookies, as the page.
builder.Services.AddNovisClient(new Uri(new Uri(builder.HostEnvironment.BaseAddress), "api/"));
builder.Services.AddScoped<IJobDashboardClient>(static sp => new HttpDashboardClient(sp.GetRequiredService<INovisClient>()));

// Dates and times in the browser's time zone.
builder.Services.AddDashboardComponents(static _ => new DashboardSettings(TimeZoneInfo.Local));

await builder.Build().RunAsync().ConfigureAwait(false);
