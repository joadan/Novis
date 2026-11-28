using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Novis.AspNetCore;
using Novis.Client;

namespace Novis.AspNetCore.Tests;

/// <summary>
/// A real host on a free port with all Novis roles, the in-memory store, the test jobs, and the API
/// at <see cref="Prefix"/>; plus a <see cref="NovisClient"/> and a raw <see cref="HttpClient"/> for it.
/// </summary>
internal sealed class ApiHost : IAsyncDisposable
{
    public const string Prefix = "/ops/novis-api";

    private ApiHost(WebApplication app)
    {
        App = app;
        Address = new Uri(app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First());
        Http = new HttpClient { BaseAddress = new Uri(Address, Prefix + "/") };
        Client = new NovisClient(new HttpClient { BaseAddress = new Uri(Address, Prefix) }); // no trailing slash on purpose
    }

    public WebApplication App { get; }

    public Uri Address { get; }

    /// <summary>A plain client with the API root as its base address.</summary>
    public HttpClient Http { get; }

    public NovisClient Client { get; }

    public Gate Gate => App.Services.GetRequiredService<Gate>();

    public static async Task<ApiHost> StartAsync(
        string environment = "Development",
        Action<NovisApiOptions>? api = null,
        Action<WebApplicationBuilder>? configureBuilder = null,
        Action<RouteGroupBuilder>? configureGroup = null,
        Action<WebApplication>? configureApp = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Services.AddSingleton<Gate>();
        builder.Services.AddNovis(novis => novis
            .UseInMemoryStore()
            .AddJob<NightlyReportJob>()
            .AddJob<ImportJob>()
            .AddJob<FailingJob>());
        builder.Services.Configure<NovisOptions>(o => o.EventPollInterval = TimeSpan.FromMilliseconds(50));
        builder.Services.Configure<NovisWorkerOptions>(o =>
        {
            o.PollInterval = TimeSpan.FromMilliseconds(50);
            o.OutputFlushInterval = TimeSpan.FromMilliseconds(50);
        });
        builder.Services.Configure<NovisSchedulerOptions>(o => o.PollInterval = TimeSpan.FromMilliseconds(50));
        builder.Services.AddNovisApi(api);
        configureBuilder?.Invoke(builder);

        WebApplication app = builder.Build();
        configureApp?.Invoke(app);
        RouteGroupBuilder group = app.MapNovisApi(Prefix);
        configureGroup?.Invoke(group);
        await app.StartAsync(TestContext.Current.CancellationToken);

        ApiHost host = new(app);
        await host.WaitForWorkerAsync();
        return host;
    }

    /// <summary>Waits until something is true, polling; fails with <paramref name="what"/> after 10 s.</summary>
    public static async Task<T> WaitForAsync<T>(string what, Func<Task<T?>> probe)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            if (await probe() is { } value)
            {
                return value;
            }

            try
            {
                await Task.Delay(25, timeout.Token);
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                Assert.Fail($"Timed out waiting for {what}.");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Gate.Release();
        Http.Dispose();
        await App.StopAsync(CancellationToken.None);
        await App.DisposeAsync();
    }

    /// <summary>Run now is refused until the worker has published its jobs and registered as a server.</summary>
    private Task WaitForWorkerAsync() =>
        WaitForAsync("the worker to register", async () =>
            (await App.Services.GetRequiredService<IJobMonitor>().GetServersAsync(TestContext.Current.CancellationToken))
                .Any(s => s.JobNames.Contains(ImportJob.Name)) ? (object)true : null);
}

/// <summary>Holds <see cref="ImportJob"/> until the test releases it.</summary>
internal sealed class Gate
{
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _open.TrySetResult();

    public Task WaitAsync(CancellationToken cancellationToken) => _open.Task.WaitAsync(cancellationToken);
}

[RecurringJob("0 0 3 * * *", Name = Name, Description = "Builds the nightly report.")]
internal sealed class NightlyReportJob : IJob
{
    public const string Name = "nightly-report";

    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Logs, reports progress, then waits for the <see cref="Gate"/> (or cancellation).</summary>
[Job(Name = Name)]
internal sealed partial class ImportJob(Gate gate, ILogger<ImportJob> logger) : IJob
{
    public const string Name = "import";

    public async Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        LogStarting(logger, 3);
        context.ReportProgress(40, "Imported 2 of 5 files");
        await gate.WaitAsync(cancellationToken);
    }

    [LoggerMessage(LogLevel.Information, "Importing {Count} files")]
    private static partial void LogStarting(ILogger logger, int count);
}

[Job(Name = Name)]
internal sealed class FailingJob : IJob
{
    public const string Name = "fails";

    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The supplier API answered 503.");
}
