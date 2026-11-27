namespace Novis;

/// <summary>
/// A running Novis process, registered in the store and kept alive by heartbeats. A stored job that
/// no live server lists in <see cref="JobNames"/> is orphaned: the scheduler creates no runs for it.
/// </summary>
public sealed record JobServer
{
    /// <summary>Identifies the process; the same value is used as the worker id when claiming runs.</summary>
    public required string Id { get; init; }

    /// <summary>The machine name, for display.</summary>
    public string? HostName { get; init; }

    /// <summary>The roles the process runs.</summary>
    public required NovisRoles Roles { get; init; }

    /// <summary>The queues the process's worker claims from; empty without <see cref="NovisRoles.Worker"/>.</summary>
    public IReadOnlyList<string> Queues { get; init; } = [];

    /// <summary>The names of the jobs the process can run; empty without <see cref="NovisRoles.Worker"/>.</summary>
    public IReadOnlyList<string> JobNames { get; init; } = [];

    /// <summary>When the process started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>The process's latest heartbeat.</summary>
    public required DateTimeOffset LastHeartbeatAt { get; init; }
}

/// <summary>The roles a Novis process runs; combinable.</summary>
[Flags]
public enum NovisRoles
{
    /// <summary>No roles.</summary>
    None = 0,

    /// <summary>Creates runs for due occurrences, recovers expired leases, and purges history.</summary>
    Scheduler = 1,

    /// <summary>Claims and executes runs, and publishes job definitions.</summary>
    Worker = 2,

    /// <summary>Serves the dashboard and HTTP API.</summary>
    Dashboard = 4,

    /// <summary>All roles in one process, the default.</summary>
    All = Scheduler | Worker | Dashboard,
}
