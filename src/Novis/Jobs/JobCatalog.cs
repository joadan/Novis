using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.Configuration;

namespace Novis.Jobs;

/// <summary>
/// The jobs registered in this process, by name, with configuration overrides
/// (<see cref="JobConfiguration"/>) applied to their definitions.
/// </summary>
internal sealed class JobCatalog
{
    private readonly Dictionary<string, JobRegistration> _jobs;

    /// <exception cref="InvalidOperationException">Two registrations share a name, or a configured value is invalid.</exception>
    public JobCatalog(IEnumerable<JobRegistration> registrations, IConfiguration? configuration = null)
    {
        _jobs = new Dictionary<string, JobRegistration>(StringComparer.Ordinal);
        foreach (JobRegistration fromCode in registrations)
        {
            JobRegistration registration = fromCode.WithDefinition(JobConfiguration.Apply(fromCode.Definition, configuration));
            if (!_jobs.TryAdd(registration.Definition.Name, registration))
            {
                JobRegistration other = _jobs[registration.Definition.Name];
                throw new InvalidOperationException(
                    other.JobType == registration.JobType
                        ? $"Job {registration.JobType.FullName} is registered twice."
                        : $"Jobs {other.JobType.FullName} and {registration.JobType.FullName} share the name '{registration.Definition.Name}'.");
            }
        }

        Names = [.. _jobs.Keys.Order(StringComparer.Ordinal)];
        Definitions = [.. Names.Select(n => _jobs[n].Definition)];
    }

    /// <summary>The registered job names, sorted.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The registered definitions, sorted by name.</summary>
    public IReadOnlyList<JobDefinition> Definitions { get; }

    public bool TryGet(string jobName, [NotNullWhen(true)] out JobRegistration? registration) =>
        _jobs.TryGetValue(jobName, out registration);
}
