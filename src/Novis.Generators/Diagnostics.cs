using Microsoft.CodeAnalysis;

namespace Novis.Generators;

/// <summary>The errors the generator reports. IDs are listed in AnalyzerReleases.Unshipped.md.</summary>
internal static class Diagnostics
{
    private const string Category = "Novis";

    public static readonly DiagnosticDescriptor InvalidCron = new(
        "NOVIS001",
        "Invalid cron expression",
        "The cron expression '{0}' on job {1} is invalid: {2}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Cron expressions have six fields, starting with seconds: second minute hour day-of-month month day-of-week.");

    public static readonly DiagnosticDescriptor DuplicateJobName = new(
        "NOVIS002",
        "Duplicate job name",
        "The job name '{0}' is already used by {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Job names identify jobs in the store and must be unique. The name defaults to the class name.");

    public static readonly DiagnosticDescriptor NotAJob = new(
        "NOVIS003",
        "Job class doesn't implement IJob",
        "{0} is marked as a job but doesn't implement Novis.IJob",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidJobClass = new(
        "NOVIS004",
        "Job class can't be abstract or generic",
        "{0} is marked as a job but is {1}; Novis must be able to create it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InaccessibleJobClass = new(
        "NOVIS005",
        "Job class isn't accessible",
        "{0} is marked as a job but is private or protected; make it public or internal so it can be registered",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NoPublicConstructor = new(
        "NOVIS006",
        "Job class has no public constructor",
        "{0} is marked as a job but has no public constructor; Novis creates jobs through a public constructor, injecting its parameters from DI",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidAttributeValue = new(
        "NOVIS007",
        "Invalid job attribute value",
        "Job {0}: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor BothAttributes = new(
        "NOVIS008",
        "Job class has both [RecurringJob] and [Job]",
        "{0} is marked with both [RecurringJob] and [Job]; use [RecurringJob] for a scheduled job and [Job] for a job that only runs when triggered",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
