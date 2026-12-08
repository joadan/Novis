using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Novis.Dashboard.Components;

namespace Novis.Dashboard.Server.Tests;

/// <summary>The dashboard as one component that picks its page from a path, under a host's base path.</summary>
public sealed class DashboardViewTests : DashboardTestContext
{
    [Fact]
    public void Path_picks_the_page()
    {
        Client.Jobs.Add(Job("send-digest-emails"));

        Assert.Equal("Overview", View(path: null).Find("h1").TextContent);
        Assert.Equal("send-digest-emails", View(path: "jobs/send-digest-emails").Find("h1").TextContent.Squash().Split(' ')[0]);
        Assert.Equal("Page not found", View(path: "no/such/page").Find("h1").TextContent);
    }

    [Fact]
    public void Links_start_with_the_base_path()
    {
        Client.Jobs.Add(Job("send-digest-emails"));

        IRenderedComponent<DashboardView> overview = View(basePath: "/admin/scheduler/", path: "");
        Assert.Equal("admin/scheduler/jobs/send-digest-emails", overview.Find(".nv-job-link").GetAttribute("href"));
        Assert.Equal(["admin/scheduler", "admin/scheduler#jobs", "admin/scheduler#workers"], [.. overview.FindAll(".nv-nav a").Select(a => a.GetAttribute("href"))]);

        IRenderedComponent<DashboardView> job = View(basePath: "admin/scheduler", path: "jobs/send-digest-emails");
        Assert.Equal("admin/scheduler#jobs", job.Find(".nv-breadcrumb a").GetAttribute("href"));
        Assert.Contains("active", job.FindAll(".nv-nav a")[1].ClassName); // Jobs
    }

    [Fact]
    public void Standalone_links_stay_relative_to_the_base_address()
    {
        Client.Jobs.Add(Job("send-digest-emails"));

        IRenderedComponent<DashboardView> overview = View(path: "");
        Assert.Equal("jobs/send-digest-emails", overview.Find(".nv-job-link").GetAttribute("href"));
        Assert.Equal(["", "./#jobs", "./#workers"], [.. overview.FindAll(".nv-nav a").Select(a => a.GetAttribute("href"))]);
    }

    [Fact]
    public void Search_goes_to_the_jobs_table_under_the_base_path()
    {
        IRenderedComponent<DashboardView> view = View(basePath: "admin/scheduler", path: "");

        view.Find("#nv-search").Change("sync orders");
        view.Find("form.nv-search").Submit();

        Assert.Equal("http://localhost/admin/scheduler?q=sync%20orders#jobs", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Theory]
    [InlineData(DashboardTopBar.Full, true, true)]
    [InlineData(DashboardTopBar.Compact, true, false)]
    [InlineData(DashboardTopBar.None, false, false)]
    public void Top_bar_modes(DashboardTopBar mode, bool bar, bool brand)
    {
        IRenderedComponent<DashboardView> view = View(path: "", topBar: mode);

        Assert.Equal(bar, view.FindAll(".nv-topbar").Count == 1);
        Assert.Equal(brand, view.FindAll(".nv-brand").Count == 1);
        Assert.Equal(mode == DashboardTopBar.Compact, view.FindAll(".nv-topbar-compact").Count == 1);
    }

    [Fact]
    public void Moving_to_another_job_shows_that_job()
    {
        Client.Jobs.AddRange([Job("send-digest-emails"), Job("purge-sessions", paused: true)]);
        IRenderedComponent<DashboardView> view = View(path: "jobs/send-digest-emails");

        view.Render(parameters => parameters.Add(p => p.Path, "jobs/purge-sessions"));

        Assert.StartsWith("purge-sessions", view.Find("h1").TextContent.Squash());
        Assert.Contains("Paused", view.Find(".nv-main").TextContent);
    }

    [Theory]
    [InlineData("jobs/a%20b%2Fc", "a b/c")]  // as written in a link
    [InlineData("jobs/a b/c", "a b/c")]      // as a router passes it, decoded
    [InlineData("/jobs/x/", "x")]
    public void Job_names_survive_the_address(string path, string name)
    {
        Assert.Equal(new DashboardRoute(DashboardRouteKind.Job, name), DashboardRoute.Parse(path));
        Assert.Equal("admin/scheduler/jobs/a%20b%2Fc", new DashboardLinks("admin/scheduler").Job("a b/c"));
    }

    private IRenderedComponent<DashboardView> View(string? basePath = null, string? path = null, DashboardTopBar topBar = DashboardTopBar.Full) =>
        Render<DashboardView>(parameters => parameters
            .Add(p => p.BasePath, basePath)
            .Add(p => p.Path, path)
            .Add(p => p.TopBar, topBar));
}

/// <summary>The embeddable <see cref="NovisDashboard"/>: the dashboard's access rules, and a notice when it isn't interactive.</summary>
public sealed class NovisDashboardTests : BunitContext
{
    private readonly NovisDashboardOptions _options = new();
    private string _environment = Environments.Production;

    public NovisDashboardTests()
    {
        // Not DashboardTestContext: it starts the renderer, after which bUnit takes no more services,
        // and these tests add authorization per test.
        Services.AddSingleton<IJobDashboardClient>(new FakeDashboardClient());
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(DashboardTestContext.Now));
        Services.AddSingleton(new DashboardSettings(TimeZoneInfo.Utc));
        Services.AddScoped<DashboardData>();
        Services.AddScoped<LiveStatus>();
        Services.AddScoped<DialogState>();
        Services.AddSingleton<IOptions<NovisDashboardOptions>>(new OptionsWrapper<NovisDashboardOptions>(_options));
        Services.AddSingleton<IHostEnvironment>(_ => new DashboardAuthorizationTests.Environment(_environment));
    }

    [Fact]
    public void Anonymous_users_see_it_only_in_development()
    {
        AddAuthorization();
        Assert.Equal("No access", Embed().Find("h1").TextContent);
    }

    [Fact]
    public void Anonymous_users_see_it_in_development()
    {
        _environment = Environments.Development;
        AddAuthorization();
        Assert.Equal("Overview", Embed().Find("h1").TextContent);
    }

    [Fact]
    public void Signed_in_users_see_it_without_a_policy()
    {
        AddAuthorization().SetAuthorized("ada");
        Assert.Equal("Overview", Embed().Find("h1").TextContent);
    }

    [Fact]
    public void Policy_decides_when_set()
    {
        _options.AuthorizationPolicy = "Ops";
        var auth = AddAuthorization();
        auth.SetAuthorized("ada");
        Assert.Equal("No access", Embed().Find("h1").TextContent);

        auth.SetPolicies("Ops");
        Assert.Equal("Overview", Embed().Find("h1").TextContent);
    }

    [Fact]
    public void An_authorize_callback_alone_refuses_and_says_why()
    {
        _options.Authorize = _ => ValueTask.FromResult(true);
        AddAuthorization().SetAuthorized("ada");

        IRenderedComponent<NovisDashboard> dashboard = Embed();

        Assert.Equal("No access", dashboard.Find("h1").TextContent);
        Assert.Contains("AuthorizationPolicy", dashboard.Find(".nv-main").TextContent);
    }

    [Fact]
    public void Says_so_when_not_interactive()
    {
        _environment = Environments.Development;
        AddAuthorization();

        IRenderedComponent<NovisDashboard> dashboard = Embed(); // the test renderer is static

        Assert.Contains("isn't interactive", dashboard.Find(".nv-embed-notice").TextContent);
        Assert.Equal("Overview", dashboard.Find("h1").TextContent);
    }

    [Fact]
    public void Defaults_to_the_compact_top_bar()
    {
        _environment = Environments.Development;
        AddAuthorization();

        IRenderedComponent<NovisDashboard> dashboard = Embed();

        Assert.Single(dashboard.FindAll(".nv-topbar-compact"));
        Assert.Equal("admin/scheduler", dashboard.Find(".nv-nav a").GetAttribute("href"));
    }

    private IRenderedComponent<NovisDashboard> Embed()
    {
        Renderer.SetRendererInfo(new RendererInfo("Static", isInteractive: false)); // as in DashboardTestContext
        return Render<NovisDashboard>(parameters => parameters.Add(p => p.BasePath, "admin/scheduler").Add(p => p.Path, ""));
    }
}
