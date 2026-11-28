using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Novis.AspNetCore.Tests;

/// <summary>The endpoints at the HTTP level: wire format, access rules, bad input, and OpenAPI.</summary>
public sealed class HttpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Json_is_camel_case_with_string_enums_whatever_the_host_configures()
    {
        // A host whose own JSON options would break the client if the API used them.
        await using ApiHost host = await ApiHost.StartAsync(configureBuilder: b =>
            b.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper));

        using JsonDocument jobs = JsonDocument.Parse(await host.Http.GetStringAsync("jobs", Ct));
        JsonElement report = jobs.RootElement.EnumerateArray().Single(j => j.GetProperty("definition").GetProperty("name").GetString() == NightlyReportJob.Name);
        Assert.Equal("Skip", report.GetProperty("definition").GetProperty("overlap").GetString());
        Assert.Equal("RunOnce", report.GetProperty("definition").GetProperty("misfire").GetString());
        Assert.Equal("0 0 3 * * *", report.GetProperty("schedule").GetProperty("cron").GetString()); // computed properties are written too
        Assert.False(report.GetProperty("isOrphaned").GetBoolean());

        using JsonDocument servers = JsonDocument.Parse(await host.Http.GetStringAsync("servers", Ct));
        Assert.Equal("All", servers.RootElement[0].GetProperty("roles").GetString());
    }

    [Fact]
    public async Task Events_are_server_sent_events_with_the_position_as_id()
    {
        await using ApiHost host = await ApiHost.StartAsync();
        Assert.True(await host.Client.PauseAsync(NightlyReportJob.Name, Ct));

        using HttpRequestMessage request = new(HttpMethod.Get, "events?after=0");
        using HttpResponseMessage response = await host.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        using StreamReader reader = new(await response.Content.ReadAsStreamAsync(Ct), Encoding.UTF8);
        List<string> lines = [];
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!lines.Any(l => l.Contains("\"JobPaused\"", StringComparison.Ordinal)))
        {
            lines.Add(await reader.ReadLineAsync(timeout.Token) ?? throw new InvalidOperationException("The stream ended."));
        }

        // The rest of that event, up to the blank line that ends it.
        int data = lines.Count - 1;
        while (lines[^1].Length > 0)
        {
            lines.Add(await reader.ReadLineAsync(timeout.Token) ?? throw new InvalidOperationException("The stream ended."));
        }

        using JsonDocument paused = JsonDocument.Parse(lines[data]["data: ".Length..]);
        Assert.Equal(NightlyReportJob.Name, paused.RootElement.GetProperty("jobName").GetString());
        Assert.Contains($"id: {paused.RootElement.GetProperty("position").GetInt64()}", lines[data..]);
    }

    [Fact]
    public async Task Anonymous_callers_are_refused_outside_development()
    {
        await using ApiHost host = await ApiHost.StartAsync("Production");

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Http.GetAsync("jobs", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Http.PostAsync($"jobs/{ImportJob.Name}/trigger", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Http.GetAsync("events", HttpCompletionOption.ResponseHeadersRead, Ct)).StatusCode);

        HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(() => host.Client.GetJobsAsync(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        HttpRequestException stream = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (JobEvent _ in host.Client.SubscribeAsync(cancellationToken: Ct))
            {
            }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, stream.StatusCode);
    }

    [Fact]
    public async Task Authenticated_callers_pass_and_a_host_policy_narrows_it_further()
    {
        await using ApiHost host = await ApiHost.StartAsync(
            "Production",
            configureBuilder: b =>
            {
                b.Services.AddAuthentication(HeaderAuthentication.SchemeName).AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
                b.Services.AddAuthorization(o => o.AddPolicy("ops", p => p.RequireRole("ops")));
            },
            configureGroup: g => g.RequireAuthorization("ops"),
            configureApp: app =>
            {
                app.UseAuthentication();
                app.UseAuthorization();
            });

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsUserAsync(host, roles: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsUserAsync(host, roles: "viewer")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsUserAsync(host, roles: "ops")).StatusCode);
    }

    [Fact]
    public async Task AllowAnonymous_opens_the_api_outside_development()
    {
        await using ApiHost host = await ApiHost.StartAsync("Production", api => api.AllowAnonymous = true);

        Assert.Equal(3, (await host.Client.GetJobsAsync(Ct)).Count);
    }

    [Fact]
    public async Task Bad_input_is_400_problem_details()
    {
        await using ApiHost host = await ApiHost.StartAsync();

        await AssertProblemAsync(await host.Http.GetAsync("history?outcome=Exploded", Ct), HttpStatusCode.BadRequest, "outcome must be one of");
        await AssertProblemAsync(await host.Http.GetAsync("history?pageSize=0", Ct), HttpStatusCode.BadRequest, "pageSize must be between 1 and 500");
        await AssertProblemAsync(await host.Http.GetAsync($"runs/{Guid.NewGuid()}/output?limit=0", Ct), HttpStatusCode.BadRequest, "limit must be between 1 and 5000");
        await AssertProblemAsync(await host.Http.GetAsync("schedules/preview?cron=0+0+3+*+*+*&count=0", Ct), HttpStatusCode.BadRequest, "count must be between 1 and 100");

        using StringContent notJson = new("cron=0 0 4 * * *", Encoding.UTF8, "text/plain");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await host.Http.PutAsync($"jobs/{NightlyReportJob.Name}/schedule", notJson, Ct)).StatusCode);
        using StringContent broken = new("{\"cron\":", Encoding.UTF8, "application/json");
        await AssertProblemAsync(await host.Http.PutAsync($"jobs/{NightlyReportJob.Name}/schedule", broken, Ct), HttpStatusCode.BadRequest, "The body must be JSON");

        await AssertProblemAsync(await host.Http.GetAsync("jobs/missing", Ct), HttpStatusCode.NotFound, "There's no job named 'missing'");

        // The outcome filter takes any case, like the enum names in responses.
        Assert.Equal(HttpStatusCode.OK, (await host.Http.GetAsync("history?outcome=failed", Ct)).StatusCode);
    }

    [Fact]
    public async Task Open_api_document_describes_every_operation()
    {
        await using ApiHost host = await ApiHost.StartAsync(
            configureBuilder: b => b.Services.AddOpenApi(),
            configureApp: app => app.MapOpenApi());

        using HttpClient http = new() { BaseAddress = host.Address };
        using JsonDocument document = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json", Ct));
        JsonElement paths = document.RootElement.GetProperty("paths");

        string[] operations = [.. paths.EnumerateObject().SelectMany(p => p.Value.EnumerateObject().Select(o => $"{o.Name.ToUpperInvariant()} {p.Name}")).Order(StringComparer.Ordinal)];
        string p = ApiHost.Prefix;
        Assert.Equal(
            new[]
            {
                $"DELETE {p}/jobs/{{name}}", $"DELETE {p}/jobs/{{name}}/schedule",
                $"GET {p}/events", $"GET {p}/history", $"GET {p}/jobs", $"GET {p}/jobs/{{name}}",
                $"GET {p}/runs", $"GET {p}/runs/{{id}}/output", $"GET {p}/schedules/preview", $"GET {p}/servers", $"GET {p}/timezones",
                $"POST {p}/jobs/{{name}}/pause", $"POST {p}/jobs/{{name}}/resume", $"POST {p}/jobs/{{name}}/trigger", $"POST {p}/runs/{{id}}/cancel",
                $"PUT {p}/jobs/{{name}}/schedule",
            }.Order(StringComparer.Ordinal),
            operations);

        JsonElement trigger = paths.GetProperty($"{p}/jobs/{{name}}/trigger").GetProperty("post");
        Assert.StartsWith("Enqueues a run now", trigger.GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Equal("Novis", trigger.GetProperty("tags")[0].GetString());
        Assert.True(trigger.GetProperty("responses").TryGetProperty("404", out _));
    }

    private static async Task<HttpResponseMessage> SendAsUserAsync(ApiHost host, string? roles)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "jobs");
        if (roles is not null)
        {
            request.Headers.Add(HeaderAuthentication.Header, roles);
        }

        return await host.Http.SendAsync(request, Ct);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string detail)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains(detail, problem.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Signs a caller in with the roles in the <c>X-Test-Roles</c> header; no header, no identity.</summary>
    private sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";
        public const string Header = "X-Test-Roles";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Header, out var roles))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new([new Claim(ClaimTypes.Name, "tester"), .. roles.ToString().Split(',').Select(r => new Claim(ClaimTypes.Role, r))], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
