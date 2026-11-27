using System.Diagnostics.Metrics;

namespace Novis;

/// <summary>Novis's meter and instruments; names are under <see cref="NovisDiagnostics"/>.</summary>
internal static class NovisInstrumentation
{
    public const string JobNameTag = "novis.job.name";
    public const string ReasonTag = "novis.reason";
    public const string RetriedTag = "novis.retried";

    public static readonly Meter Meter = new(NovisDiagnostics.MeterName);

    public static readonly Counter<long> RunsEnqueued = Meter.CreateCounter<long>(
        "novis.scheduler.runs.enqueued", "{run}", "Runs created by the scheduler for due occurrences.");

    public static readonly Counter<long> OccurrencesSkipped = Meter.CreateCounter<long>(
        "novis.scheduler.occurrences.skipped", "{occurrence}", "Due occurrences the scheduler created no run for, by reason (overlap, misfire).");

    public static readonly Counter<long> LeasesRecovered = Meter.CreateCounter<long>(
        "novis.scheduler.leases.recovered", "{run}", "Runs whose lease expired and were retried or given up.");
}
