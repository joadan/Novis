namespace Novis.Dashboard.Components;

/// <summary>Which page a path inside the dashboard shows.</summary>
internal readonly record struct DashboardRoute(DashboardRouteKind Kind, string? JobName = null)
{
    /// <summary>
    /// Reads a path relative to the dashboard's base path: empty for the overview, <c>jobs/{name}</c> for
    /// a job. The name is taken as is when the router already decoded it, and decoded otherwise.
    /// </summary>
    public static DashboardRoute Parse(string? path)
    {
        string trimmed = (path ?? "").Trim('/');
        if (trimmed.Length == 0)
        {
            return new(DashboardRouteKind.Overview);
        }

        const string jobs = "jobs/";
        if (trimmed.StartsWith(jobs, StringComparison.Ordinal) && trimmed.Length > jobs.Length)
        {
            return new(DashboardRouteKind.Job, Uri.UnescapeDataString(trimmed[jobs.Length..]));
        }

        return new(DashboardRouteKind.NotFound);
    }
}

internal enum DashboardRouteKind
{
    Overview,
    Job,
    NotFound,
}
