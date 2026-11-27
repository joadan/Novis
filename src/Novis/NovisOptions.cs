using System.Globalization;

namespace Novis;

/// <summary>Settings for a Novis process, whatever roles it runs.</summary>
public sealed class NovisOptions
{
    /// <summary>
    /// Identifies this process in the store and the dashboard; also the worker id on claimed runs.
    /// Defaults to <c>machine:process-id:random</c>, unique per process start.
    /// </summary>
    public string ServerId { get; set; } = string.Create(
        CultureInfo.InvariantCulture,
        $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..8]}");

    /// <summary>The roles this process runs. Default <see cref="NovisRoles.All"/>.</summary>
    public NovisRoles Roles { get; set; } = NovisRoles.All;

    /// <summary>
    /// How often the process refreshes its <see cref="JobServer"/> entry. Keep it well below
    /// <see cref="NovisSchedulerOptions.ServerTimeout"/>. Default 15 seconds.
    /// </summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How often this process reads the event log (one poller per process, Worker and Dashboard
    /// roles). This is how quickly cancellations reach workers and changes reach the dashboard.
    /// Default 0.5 seconds.
    /// </summary>
    public TimeSpan EventPollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
}
