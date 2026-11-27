namespace Novis;

/// <summary>Information about the run a job is executing.</summary>
/// <remarks>
/// A class rather than a record so members can be added later without breaking callers; it is
/// publicly constructible so jobs can be unit tested without a host.
/// </remarks>
public sealed class JobContext
{
    /// <summary>The job's unique name.</summary>
    public required string JobName { get; init; }

    /// <summary>Identifies the run (the occurrence); shared by all attempts of that run.</summary>
    public required Guid RunId { get; init; }

    /// <summary>The attempt number, starting at 1.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>The queue the run was claimed from.</summary>
    public required string Queue { get; init; }

    /// <summary>The occurrence time the run was created for (the trigger time for manual runs).</summary>
    public required DateTimeOffset ScheduledFor { get; init; }

    /// <summary>What caused the run.</summary>
    public JobRunTrigger Trigger { get; init; }
}
