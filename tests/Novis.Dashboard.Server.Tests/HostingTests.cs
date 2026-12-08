using System.Net;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Novis.Dashboard.Server.Tests;

/// <summary>The dashboard in a real host on a free port: base path, stylesheet, and access rules.</summary>
public sealed class HostingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dashboard_is_served_under_its_base_path_with_its_stylesheet()
    {
        await using WebApplication app = await StartAsync("Development");
        using HttpClient http = Client(app);

        HttpResponseMessage page = await http.GetAsync("/ops/jobs-dashboard", Ct);
        string html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("<base href=\"/ops/jobs-dashboard/\"", html, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"nv-h1\">Overview</h1>", html, StringComparison.Ordinal);
        Assert.Contains("Connecting", html, StringComparison.Ordinal); // not "Live" before the circuit is up

        HttpResponseMessage css = await http.GetAsync("/ops/jobs-dashboard/novis-dashboard.css", Ct);
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(css.Headers.ETag);

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/", Ct)).StatusCode); // nothing leaks outside the base path

        HttpResponseMessage unknown = await http.GetAsync("/ops/jobs-dashboard/no/such/page", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("Page not found", await unknown.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anonymous_users_are_refused_outside_development()
    {
        await using WebApplication app = await StartAsync("Production");
        using HttpClient http = Client(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/ops/jobs-dashboard", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/ops/jobs-dashboard/_blazor/negotiate", Ct)).StatusCode);
    }

    [Fact]
    public async Task Authorize_callback_decides_access()
    {
        await using WebApplication app = await StartAsync("Production", o => o.Authorize = c => ValueTask.FromResult(c.Request.Headers.ContainsKey("X-Ops")));
        using HttpClient http = Client(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/ops/jobs-dashboard", Ct)).StatusCode);
        using HttpRequestMessage request = new(HttpMethod.Get, "/ops/jobs-dashboard");
        request.Headers.Add("X-Ops", "1");
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(request, Ct)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Circuit_negotiates_in_a_host_with_endpoints_of_its_own(bool hostRazorComponents)
    {
        // A host whose own routing matches the dashboard's paths before the dashboard's branch runs:
        // a catch-all GET (POST negotiate -> 405), or its own Razor components with a catch-all page
        // and antiforgery (POST negotiate -> 400).
        await using WebApplication app = await StartAsync("Development", host: app =>
        {
            app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
            app.UseAntiforgery();
            if (hostRazorComponents)
            {
                app.MapRazorComponents<HostApp>();
            }
            else
            {
                app.MapGet("/{**path}", () => "host app");
            }
        });
        using HttpClient http = Client(app);

        HttpResponseMessage negotiate = await http.PostAsync("/ops/jobs-dashboard/_blazor/negotiate?negotiateVersion=1", null, Ct);
        string body = await negotiate.Content.ReadAsStringAsync(Ct);
        Assert.True(negotiate.StatusCode == HttpStatusCode.OK, $"{(int)negotiate.StatusCode}: {body}");
        Assert.Contains("connectionToken", body, StringComparison.Ordinal);

        HttpResponseMessage page = await http.GetAsync("/ops/jobs-dashboard", Ct);
        Assert.Contains("<h1 class=\"nv-h1\">Overview</h1>", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("host app", await http.GetStringAsync("/elsewhere", Ct), StringComparison.Ordinal); // the host's own endpoints still work
    }

    [Fact]
    public async Task Host_page_embeds_the_dashboard_in_its_own_layout()
    {
        await using WebApplication app = await StartAsync("Development", host: app =>
        {
            app.UseAntiforgery();
            app.MapRazorComponents<EmbeddingHostApp>().AddInteractiveServerRenderMode();
        });
        using HttpClient http = Client(app);

        string overview = await http.GetStringAsync("/admin/scheduler", Ct);
        Assert.Contains("<nav class=\"host-menu\">", overview, StringComparison.Ordinal); // the host's layout
        Assert.Contains("<h1 class=\"nv-h1\">Overview</h1>", overview, StringComparison.Ordinal);
        Assert.Contains("nv-topbar-compact", overview, StringComparison.Ordinal);
        Assert.Contains("href=\"admin/scheduler#jobs\"", overview, StringComparison.Ordinal);
        Assert.DoesNotContain("isn't interactive", overview, StringComparison.Ordinal); // prerendering an interactive page
        Assert.Contains("<!--Blazor:{", overview, StringComparison.Ordinal);               // with its circuit marker
        Assert.Contains("updates as they happen", overview, StringComparison.Ordinal);    // data loaded while prerendering

        string job = await http.GetStringAsync("/admin/scheduler/jobs/no-such-job", Ct);
        Assert.Contains("no job with this name", job, StringComparison.Ordinal);

        // An unknown dashboard path shows the dashboard's own not-found page in the host's layout: the
        // host's router may have no not-found page of its own, which would leave a blank 404.
        string unknown = await http.GetStringAsync("/admin/scheduler/no/such/page", Ct);
        Assert.Contains("host-menu", unknown, StringComparison.Ordinal);
        Assert.Contains("Page not found", unknown, StringComparison.Ordinal);

        HttpResponseMessage negotiate = await http.PostAsync("/_blazor/negotiate?negotiateVersion=1", null, Ct); // the host's circuit
        Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
    }

    private static async Task<WebApplication> StartAsync(string environment, Action<NovisDashboardOptions>? configure = null, Action<WebApplication>? host = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddNovis(novis => novis.UseInMemoryStore());
        builder.Services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Dashboard);
        builder.Services.AddNovisDashboard(configure);
        if (host is not null)
        {
            builder.Services.AddRazorComponents();
        }

        WebApplication app = builder.Build();
        host?.Invoke(app);
        app.MapNovisDashboard("/ops/jobs-dashboard");
        await app.StartAsync(Ct);
        return app;
    }

    private static HttpClient Client(WebApplication app) => new()
    {
        BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First()),
    };
}

/// <summary>A host app's own root component, standing in for a Blazor Web App's <c>App.razor</c>.</summary>
public sealed class HostApp : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, "<!DOCTYPE html><html><body>host app</body></html>");
}

/// <summary>A host page that matches any path, as a host's not-found or catch-all page can.</summary>
[Route("/{*path}")]
public sealed class HostCatchAllPage : ComponentBase
{
    [Parameter]
    public string? Path { get; set; }
}

/// <summary>A host Blazor Web App's root: its own document and router.</summary>
public sealed class EmbeddingHostApp : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.AddMarkupContent(0, "<!DOCTYPE html><html><head><base href=\"/\" /></head><body>");
        builder.OpenComponent<Router>(1);
        builder.AddComponentParameter(2, nameof(Router.AppAssembly), typeof(EmbeddingHostApp).Assembly);
        builder.AddComponentParameter(3, nameof(Router.Found), (RenderFragment<RouteData>)(routeData => b =>
        {
            b.OpenComponent<RouteView>(0);
            b.AddComponentParameter(1, nameof(RouteView.RouteData), routeData);
            b.CloseComponent();
        }));
        builder.CloseComponent();
        builder.AddMarkupContent(4, "<script src=\"_framework/blazor.web.js\"></script></body></html>");
    }
}

/// <summary>The host's own page for the dashboard: its layout around <see cref="NovisDashboard"/>.</summary>
[Route("/admin/scheduler/{*Path}")]
public sealed class EmbeddedDashboardPage : ComponentBase
{
    [Parameter]
    public string? Path { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.AddMarkupContent(0, "<nav class=\"host-menu\">Admin › Scheduler</nav>");
        builder.OpenComponent<NovisDashboard>(1);
        builder.AddComponentParameter(2, nameof(NovisDashboard.BasePath), "admin/scheduler");
        builder.AddComponentParameter(3, nameof(NovisDashboard.Path), Path);
        builder.AddComponentRenderMode(RenderMode.InteractiveServer);
        builder.CloseComponent();
    }
}
