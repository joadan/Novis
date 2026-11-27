namespace Novis.Management;

/// <summary>Liveness of registered servers, the same rule the scheduler uses for orphaned jobs.</summary>
internal static class Servers
{
    public static bool IsLive(JobServer server, DateTimeOffset now, TimeSpan serverTimeout) =>
        server.LastHeartbeatAt >= now - serverTimeout;

    /// <summary>Whether some live worker can run the job.</summary>
    public static bool CanRun(IEnumerable<JobServer> servers, string jobName, DateTimeOffset now, TimeSpan serverTimeout) =>
        servers.Any(s => s.Roles.HasFlag(NovisRoles.Worker) && IsLive(s, now, serverTimeout) && s.JobNames.Contains(jobName, StringComparer.Ordinal));
}
