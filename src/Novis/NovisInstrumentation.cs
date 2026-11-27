using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Novis;

/// <summary>Novis's activity source, meter and instruments; names are under <see cref="NovisDiagnostics"/>.</summary>
internal static class NovisInstrumentation
{
    public const string JobNameTag = "novis.job.name";
    public const string RunIdTag = "novis.run.id";
    public const string AttemptTag = "novis.run.attempt";
    public const string OutcomeTag = "novis.run.outcome";
    public const string ReasonTag = "novis.reason";
    public const string RetriedTag = "novis.retried";

    public static readonly ActivitySource ActivitySource = new(NovisDiagnostics.ActivitySourceName);

    public static readonly Meter Meter = new(NovisDiagnostics.MeterName);

    public static readonly Counter<long> AttemptsCompleted = Meter.CreateCounter<long>(
        "novis.worker.attempts.completed", "{attempt}", "Attempts finished by workers, by outcome.");

    public static readonly Histogram<double> AttemptDuration = Meter.CreateHistogram<double>(
        "novis.worker.attempt.duration", "s", "How long attempts ran, by outcome.");

    public static readonly Counter<long> RunsEnqueued = Meter.CreateCounter<long>(
        "novis.scheduler.runs.enqueued", "{run}", "Runs created by the scheduler for due occurrences.");

    public static readonly Counter<long> OccurrencesSkipped = Meter.CreateCounter<long>(
        "novis.scheduler.occurrences.skipped", "{occurrence}", "Due occurrences the scheduler created no run for, by reason (overlap, misfire).");

    public static readonly Counter<long> LeasesRecovered = Meter.CreateCounter<long>(
        "novis.scheduler.leases.recovered", "{run}", "Runs whose lease expired and were retried or given up.");
}
