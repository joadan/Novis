using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Novis.Events;
using Novis.Execution;
using Novis.Hosting;
using Novis.Jobs;
using Novis.Management;
using Novis.Scheduling;

namespace Novis;

/// <summary>Adds Novis to a host.</summary>
public static class NovisServiceCollectionExtensions
{
    /// <summary>
    /// Adds Novis: the roles in <see cref="NovisOptions.Roles"/> (all by default) run as hosted
    /// services. A store must be configured, for example with <see cref="NovisBuilder.UseInMemoryStore"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddNovis(novis => novis
    ///     .UseInMemoryStore()
    ///     .AddJobs()); // generated: every [RecurringJob] and [Job] class in this assembly
    /// builder.Services.Configure&lt;NovisOptions&gt;(o => o.Roles = NovisRoles.Worker);
    /// </code>
    /// </example>
    public static IServiceCollection AddNovis(this IServiceCollection services, Action<NovisBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        configure(new NovisBuilder(services));

        services.AddOptions<NovisOptions>();
        services.AddOptions<NovisSchedulerOptions>();
        services.AddOptions<NovisWorkerOptions>();
        services.TryAddSingleton(TimeProvider.System);

        services.TryAddSingleton<JobCatalog>();
        services.TryAddSingleton<JobScheduler>();
        services.TryAddSingleton<RunExecutor>();
        services.TryAddSingleton<IJobManager, JobManager>();
        services.TryAddSingleton<IJobMonitor, JobMonitor>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, RunOutputLoggerProvider>());

        if (!services.Any(static d => d.ServiceType == typeof(JobEventBus)))
        {
            services.AddSingleton<JobEventBus>();
            services.AddSingleton<IJobEventBus>(static sp => sp.GetRequiredService<JobEventBus>());

            // The event poller starts first, so subscribers (the worker) find it running.
            services.AddSingleton<IHostedService>(static sp => sp.GetRequiredService<JobEventBus>());
        }

        // Every role's service is registered; each returns at once when its role is off, so roles
        // can come from configuration.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, JobServerService>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, JobSchedulerService>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, JobWorker>());

        return services;
    }
}
