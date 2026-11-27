using System.Diagnostics.CodeAnalysis;
using System.Reflection;

using Microsoft.Extensions.DependencyInjection;

namespace Novis.Jobs;

/// <summary>A job this process can run: its definition and how to create it.</summary>
internal sealed class JobRegistration
{
    // Backoff used when an attribute asks for retries; the attribute can't express it.
    internal static readonly TimeSpan DefaultRetryInitialDelay = TimeSpan.FromSeconds(10);
    internal const double DefaultRetryBackoffMultiplier = 2;
    internal static readonly TimeSpan DefaultRetryMaxDelay = TimeSpan.FromMinutes(10);

    private readonly ObjectFactory _factory;

    private JobRegistration(JobDefinition definition, Type jobType, ObjectFactory factory)
    {
        Definition = definition;
        JobType = jobType;
        _factory = factory;
    }

    public JobDefinition Definition { get; }

    /// <summary>The same job with another definition (configuration overrides applied).</summary>
    public JobRegistration WithDefinition(JobDefinition definition) => new(definition, JobType, _factory);

    public Type JobType { get; }

    /// <summary>Creates the job from a run's scope, injecting its constructor dependencies.</summary>
    public IJob Create(IServiceProvider services) => (IJob)_factory(services, arguments: null);

    /// <summary>Builds a registration from the job class's <see cref="JobAttribute"/>.</summary>
    /// <exception cref="InvalidOperationException">The class has no job attribute.</exception>
    public static JobRegistration FromAttribute<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>()
        where TJob : class, IJob
    {
        Type type = typeof(TJob);
        JobAttribute attribute = type.GetCustomAttribute<JobAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"{type.FullName} must be marked with [RecurringJob] or [Job] to be registered.");

        RecurringJobAttribute? recurring = attribute as RecurringJobAttribute;
        JobDefinition definition = new()
        {
            Name = attribute.Name ?? type.Name,
            Cron = recurring?.Cron,
            TimeZoneId = recurring?.TimeZone,
            Queue = attribute.Queue,
            Description = attribute.Description,
            Overlap = attribute.Overlap,
            Misfire = recurring?.Misfire ?? MisfirePolicy.RunOnce,
            Retry = attribute.MaxAttempts > 1
                ? new JobRetryPolicy(attribute.MaxAttempts, DefaultRetryInitialDelay, DefaultRetryBackoffMultiplier, DefaultRetryMaxDelay)
                : JobRetryPolicy.None,
            Timeout = attribute.TimeoutSeconds > 0 ? TimeSpan.FromSeconds(attribute.TimeoutSeconds) : null,
            JobType = type.FullName,
        };

        return new JobRegistration(definition, type, ActivatorUtilities.CreateFactory(type, Type.EmptyTypes));
    }
}
