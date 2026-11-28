using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Novis.Dashboard.Server.Client;
using Novis.Dashboard.Server.Formatting;
using Novis.Dashboard.Server.Hosting;
using Novis.Storage;

namespace Novis.Dashboard.Server.Tests;

public sealed class CronTextTests
{
    [Theory]
    [InlineData("* * * * * *", "Every second")]
    [InlineData("*/10 * * * * *", "Every 10 seconds")]
    [InlineData("0 * * * * *", "Every minute")]
    [InlineData("0 */15 * * * *", "Every 15 minutes")]
    [InlineData("0 0 * * * *", "Every hour, on the hour")]
    [InlineData("0 30 * * * *", "Every hour at :30")]
    [InlineData("0 0 */6 * * *", "Every 6 hours")]
    [InlineData("0 0 7 * * *", "Every day at 07:00")]
    [InlineData("30 5 9 * * *", "Every day at 09:05:30")]
    [InlineData("0 30 2 * * 1-5", "Weekdays at 02:30")]
    [InlineData("0 0 10 * * 6,0", "Weekends at 10:00")]
    [InlineData("0 0 8 * * MON", "Every Monday at 08:00")]
    [InlineData("0 0 8 * * 0", "Every Sunday at 08:00")]
    [InlineData("0 0 6 1 * *", "Monthly on day 1 at 06:00")]
    [InlineData("0 0 6 1 1 *", "Custom schedule")]
    [InlineData("0 0,30 9-17 * * *", "Custom schedule")]
    [InlineData("0 0 7 * *", "Custom schedule")]
    public void Describes_common_schedules_in_plain_words(string cron, string expected) =>
        Assert.Equal(expected, CronText.Describe(cron));
}

public sealed class DashboardFormatTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0.4, "400 ms")]
    [InlineData(42, "42 s")]
    [InlineData(71, "1 min 11 s")]
    [InlineData(600, "10 min")]
    [InlineData(8760, "2 h 26 min")]
    [InlineData(97200, "1 d 3 h")]
    public void Spans_read_naturally(double seconds, string expected) =>
        Assert.Equal(expected, DashboardFormat.Span(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Relative_and_day_texts_use_the_display_zone()
    {
        DashboardFormat format = new(TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm"));

        Assert.Equal("in 14 min", DashboardFormat.Relative(Now.AddMinutes(14), Now));
        Assert.Equal("3 s ago", DashboardFormat.Relative(Now.AddSeconds(-3), Now));
        Assert.Equal("just now", DashboardFormat.Relative(Now, Now));
        Assert.Equal("Today 11:00", format.Day(Now, Now));                     // 10:00 UTC is 11:00 CET
        Assert.Equal("Tomorrow 00:30", format.Day(Now.AddHours(13.5), Now));
        Assert.Equal("25 Nov 11:00", format.Day(Now.AddDays(-2), Now));
    }
}

public sealed class DashboardAuthorizationTests
{
    [Theory]
    [InlineData("Development", false, true)]
    [InlineData("Production", false, false)]
    [InlineData("Production", true, true)]
    public void Without_settings_only_development_allows_anonymous_users(string environment, bool signedIn, bool allowed)
    {
        Assert.Equal(allowed, IsAllowed(new NovisDashboardOptions(), environment, signedIn));
    }

    [Fact]
    public void Explicit_settings_win_over_the_environment_default()
    {
        Assert.True(IsAllowed(new NovisDashboardOptions { AllowAnonymous = true }, "Production", signedIn: false));
        Assert.False(IsAllowed(new NovisDashboardOptions { AllowAnonymous = false }, "Development", signedIn: false));
        Assert.False(IsAllowed(new NovisDashboardOptions { Authorize = _ => ValueTask.FromResult(false) }, "Development", signedIn: true));
        Assert.True(IsAllowed(new NovisDashboardOptions { Authorize = c => ValueTask.FromResult(c.User.IsInRole("ops")) }, "Production", signedIn: true, role: "ops"));
    }

    [Fact]
    public void Policy_is_evaluated_with_the_host_authorization_service()
    {
        NovisDashboardOptions options = new() { AuthorizationPolicy = "Ops" };

        Assert.True(IsAllowed(options, "Production", signedIn: true, role: "ops"));
        Assert.False(IsAllowed(options, "Production", signedIn: true, role: "sales"));
        Assert.False(IsAllowed(options, "Development", signedIn: false));
    }

    [Fact]
    public async Task Refusal_is_401_for_anonymous_and_403_for_signed_in_users_without_a_scheme()
    {
        DefaultHttpContext anonymous = Context(signedIn: false);
        await DashboardAuthorization.RefuseAsync(anonymous);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.Response.StatusCode);

        DefaultHttpContext signedIn = Context(signedIn: true);
        await DashboardAuthorization.RefuseAsync(signedIn);
        Assert.Equal(StatusCodes.Status403Forbidden, signedIn.Response.StatusCode);
    }

    private static bool IsAllowed(NovisDashboardOptions options, string environment, bool signedIn, string? role = null) =>
        DashboardAuthorization.IsAllowedAsync(Context(signedIn, role), options, new Environment(environment)).AsTask().GetAwaiter().GetResult();

    private static DefaultHttpContext Context(bool signedIn, string? role = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddAuthorization(o => o.AddPolicy("Ops", p => p.RequireRole("ops")));
        List<Claim> claims = role is null ? [] : [new Claim(ClaimTypes.Role, role)];
        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(signedIn ? new ClaimsIdentity(claims, "Test") : new ClaimsIdentity()),
        };
    }

    internal sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

public sealed class InProcessDashboardClientTests
{
    [Theory]
    [InlineData(true, "   at Supplier.Sync()")]
    [InlineData(false, null)]
    public async Task Error_details_are_shown_only_when_allowed(bool showDetails, string? expectedDetails)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new DashboardAuthorizationTests.Environment("Production"));
        services.AddNovis(novis => novis.UseInMemoryStore());
        services.AddNovisDashboard(o => o.ShowErrorDetails = showDetails);
        await using ServiceProvider provider = services.BuildServiceProvider();

        IJobStore store = provider.GetRequiredService<IJobStore>();
        await store.UpsertDefinitionsAsync([new JobDefinition { Name = "a" }], TestContext.Current.CancellationToken);
        await provider.GetRequiredService<IJobHistoryStore>().RecordAsync(
            new JobRunRecord
            {
                RunId = Guid.NewGuid(),
                Attempt = 1,
                JobName = "a",
                Queue = "default",
                ScheduledFor = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
                Outcome = JobRunOutcome.Failed,
                Error = new JobError("System.InvalidOperationException", "boom", "   at Supplier.Sync()"),
            },
            TestContext.Current.CancellationToken);

        using IServiceScope scope = provider.CreateScope();
        IJobDashboardClient client = scope.ServiceProvider.GetRequiredService<IJobDashboardClient>();
        Assert.IsType<InProcessDashboardClient>(client);

        JobRunRecord fromHistory = Assert.Single((await client.GetHistoryAsync(new JobHistoryQuery(), TestContext.Current.CancellationToken)).Items);
        JobRunRecord? fromJobs = Assert.Single(await client.GetJobsAsync(TestContext.Current.CancellationToken)).LastRun;

        Assert.Equal(expectedDetails, fromHistory.Error?.Details);
        Assert.Equal(expectedDetails, fromJobs?.Error?.Details);
        Assert.Equal("boom", fromHistory.Error?.Message); // type and message are always shown
    }

    [Fact]
    public void Adding_the_dashboard_turns_on_the_dashboard_role()
    {
        ServiceCollection services = new();
        services.Configure<NovisOptions>(o => o.Roles = NovisRoles.Worker);
        services.AddNovisDashboard();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(NovisRoles.Worker | NovisRoles.Dashboard, provider.GetRequiredService<IOptions<NovisOptions>>().Value.Roles);
    }
}
