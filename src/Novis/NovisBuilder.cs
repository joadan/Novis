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
    /// <remarks>Temporary until the source generator registers jobs at compile time.</remarks>
    /// <exception cref="InvalidOperationException">The class has no job attribute.</exception>
    public NovisBuilder AddJob<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>()
        where TJob : class, IJob
    {
        Services.AddSingleton(JobRegistration.FromAttribute<TJob>());
        return this;
    }

    /// <summary>
    /// Keeps jobs, runs, servers, and history in process memory. Everything is lost on restart, and
    /// only roles in this process share it; suitable for development, tests, and single-process hosts.
    /// </summary>
    public NovisBuilder UseInMemoryStore()
    {
        Services.RemoveAll<IJobStore>();
        Services.RemoveAll<IJobHistoryStore>();
        Services.AddSingleton<IJobStore, InMemoryJobStore>();
        Services.AddSingleton<IJobHistoryStore, InMemoryJobHistoryStore>();
        return this;
    }
}
