using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Novis.Jobs;
using Novis.Storage;
using Novis.Storage.InMemory;

namespace Novis;

/// <summary>Configures Novis inside <see cref="NovisServiceCollectionExtensions.AddNovis"/>.</summary>
public sealed class NovisBuilder
{
    internal NovisBuilder(IServiceCollection services) => Services = services;

    /// <summary>The service collection Novis is being added to.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers a job class marked with <see cref="RecurringJobAttribute"/> or <see cref="JobAttribute"/>.
    /// The class is created in a fresh DI scope for every run, with its constructor dependencies injected.
    /// </summary>
    /// <remarks>
    /// Usually not called directly: the Novis source generator adds an internal <c>AddJobs()</c> to
    /// every assembly with job classes, which calls this for each of them. Call it yourself to register
    /// only some of an assembly's jobs.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The class has no job attribute.</exception>
    public NovisBuilder AddJob<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>()
        where TJob : class, IJob
    {
        Services.AddSingleton(JobRegistration.FromAttribute<TJob>());
        return this;
    }

    /// <summary>
    /// Keeps jobs, runs, servers, events, output, and history in process memory. Everything is lost
    /// on restart, and only roles in this process share it; suitable for development, tests, and
    /// single-process hosts.
    /// </summary>
    public NovisBuilder UseInMemoryStore()
    {
        Services.RemoveAll<InMemoryJobStore>();
        Services.RemoveAll<IJobStore>();
        Services.RemoveAll<IJobEventStore>();
        Services.RemoveAll<IJobHistoryStore>();
        Services.AddSingleton(static sp => new InMemoryJobStore(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        Services.AddSingleton<IJobStore>(static sp => sp.GetRequiredService<InMemoryJobStore>());
        Services.AddSingleton<IJobEventStore>(static sp => sp.GetRequiredService<InMemoryJobStore>().Events);
        Services.AddSingleton<IJobHistoryStore, InMemoryJobHistoryStore>();
        return this;
    }
}
