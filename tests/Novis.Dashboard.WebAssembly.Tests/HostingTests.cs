using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Novis.Dashboard.WebAssembly.Hosting;

namespace Novis.Dashboard.WebAssembly.Tests;

/// <summary>The dashboard served by a real host on a free port, with the in-memory store and no jobs.</summary>
public sealed partial class HostingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Serves_the_app_page_with_its_base_address_and_versioned_stylesheet()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient http = Client(app);

        HttpResponseMessage response = await http.GetAsync("/novis/", Token);
        string html = await response.Content.ReadAsStringAsync(Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<base href=\"/novis/\" />", html, StringComparison.Ordinal);
        Assert.Matches("href=\"novis-dashboard.css\\?v=[0-9a-f]{16}\"", html);
        Assert.Matches("src=\"_framework/blazor\\.webassembly\\.[a-z0-9]+\\.js\"", html);
    }

    [Fact]
    public async Task Adds_the_trailing_slash_the_page_needs()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient http = Client(app, redirects: false);

        HttpResponseMessage response = await http.GetAsync("/novis?q=import", Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/novis/?q=import", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Serves_the_page_for_app_routes_and_404_for_missing_files()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient http = Client(app);

        HttpResponseMessage route = await http.GetAsync("/novis/jobs/send-digest", Token);
        HttpResponseMessage missingFile = await http.GetAsync("/novis/_framework/missing.js", Token);
        HttpResponseMessage missingApi = await http.GetAsync("/novis/api/nothing-here", Token);

        Assert.Contains("<base href=\"/novis/\" />", await route.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, missingFile.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingApi.StatusCode);
    }

    [Fact]
    public async Task Serves_the_api_next_to_the_app()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient http = Client(app);

        HttpResponseMessage response = await http.GetAsync("/novis/api/jobs", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task Serves_Brotli_to_browsers_that_accept_it_and_plain_bytes_otherwise()
    {
        await using WebApplication app = await StartAsync();
        string wasm = DashboardAppFiles.Instance.Paths.First(p => p.EndsWith(".wasm", StringComparison.Ordinal));
        using HttpClient raw = Client(app, decompress: false);

        using var brotliRequest = new HttpRequestMessage(HttpMethod.Get, $"/novis/{wasm}");
        brotliRequest.Headers.AcceptEncoding.ParseAdd("gzip, deflate, br");
        HttpResponseMessage brotli = await raw.SendAsync(brotliRequest, Token);
        HttpResponseMessage plain = await raw.GetAsync($"/novis/{wasm}", Token);

        Assert.Equal(["br"], brotli.Content.Headers.ContentEncoding);
        Assert.Equal("application/wasm", brotli.Content.Headers.ContentType?.MediaType);
        Assert.Empty(plain.Content.Headers.ContentEncoding);
        byte[] bytes = await plain.Content.ReadAsByteArrayAsync(Token);
        Assert.Equal("\0asm"u8.ToArray(), bytes[..4]);
        Assert.True(bytes.Length > (await brotli.Content.ReadAsByteArrayAsync(Token)).Length);
    }

    [Fact]
    public async Task Answers_304_when_the_file_is_unchanged()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient http = Client(app);

        HttpResponseMessage first = await http.GetAsync("/novis/novis-dashboard.css", Token);
        using var again = new HttpRequestMessage(HttpMethod.Get, "/novis/novis-dashboard.css");
        again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        HttpResponseMessage second = await http.SendAsync(again, Token);

        Assert.Equal("no-cache", first.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task Uses_the_host_path_base()
    {
        await using WebApplication app = await StartAsync(configure: a => a.UsePathBase("/ops"));
        using HttpClient http = Client(app);

        string html = await http.GetStringAsync("/ops/novis/", Token);

        Assert.Contains("<base href=\"/ops/novis/\" />", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refuses_the_page_and_api_to_anonymous_callers_outside_Development()
    {
        await using WebApplication app = await StartAsync(environment: "Production");
        using HttpClient http = Client(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/novis/", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/novis/api/jobs", Token)).StatusCode);
        // The app's files hold no data.
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/novis/novis-dashboard.css", Token)).StatusCode);
    }

    [Fact]
    public async Task Turns_on_the_Dashboard_role_for_live_updates()
    {
        await using WebApplication app = await StartAsync(roles: NovisRoles.None);

        Assert.Equal(NovisRoles.Dashboard, app.Services.GetRequiredService<IOptions<NovisOptions>>().Value.Roles);
    }

    [Fact]
    public void Embeds_every_file_the_page_references()
    {
        string html = Encoding.UTF8.GetString(DashboardAppFiles.Instance.Index("/").Plain);
        MatchCollection references = ReferencedFile().Matches(html);

        Assert.NotEmpty(references);
        foreach (Match match in references)
        {
            Assert.Contains(match.Groups[1].Value, DashboardAppFiles.Instance.Paths);
        }
    }

    [GeneratedRegex("(?:src|href)=\"(_framework/[^\"]+)\"")]
    private static partial Regex ReferencedFile();

    private static async Task<WebApplication> StartAsync(
        string environment = "Development",
        NovisRoles roles = NovisRoles.Dashboard,
        Action<WebApplication>? configure = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddNovis(novis => novis.UseInMemoryStore());
        builder.Services.Configure<NovisOptions>(o => o.Roles = roles);
        builder.Services.AddNovisDashboard();

        WebApplication app = builder.Build();
        configure?.Invoke(app);
        app.MapNovisDashboard("/novis");
        await app.StartAsync(Token);
        return app;
    }

    private static HttpClient Client(WebApplication app, bool redirects = true, bool decompress = true)
    {
        Uri address = new(app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First());
        return new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = redirects,
            AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None,
        })
        { BaseAddress = address };
    }
}
