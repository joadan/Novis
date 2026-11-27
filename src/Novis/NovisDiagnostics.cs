namespace Novis;

/// <summary>Names to subscribe to with OpenTelemetry.</summary>
/// <example>
/// <code>
/// builder.Services.AddOpenTelemetry()
///     .WithTracing(t => t.AddSource(NovisDiagnostics.ActivitySourceName))
///     .WithMetrics(m => m.AddMeter(NovisDiagnostics.MeterName));
/// </code>
/// </example>
public static class NovisDiagnostics
{
    /// <summary>The name of Novis's <see cref="System.Diagnostics.ActivitySource"/>.</summary>
    public const string ActivitySourceName = "Novis";

    /// <summary>The name of Novis's <see cref="System.Diagnostics.Metrics.Meter"/>.</summary>
    public const string MeterName = "Novis";
}
