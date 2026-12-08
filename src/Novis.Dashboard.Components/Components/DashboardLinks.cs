namespace Novis.Dashboard.Components;

/// <summary>
/// Addresses inside the dashboard, relative to the app's base address (<c>&lt;base href&gt;</c>), so they
/// work both when the dashboard owns the document and when a host app embeds it under a path of its own.
/// </summary>
internal sealed class DashboardLinks
{
    /// <summary>The standalone dashboard: it is the whole app, at the base address.</summary>
    public static readonly DashboardLinks Standalone = new(null);

    /// <param name="basePath">Where the dashboard lives, relative to the app's base address: empty when it is the whole app, or a path such as <c>admin/scheduler</c>.</param>
    public DashboardLinks(string? basePath) => BasePath = (basePath ?? "").Trim('/');

    /// <summary>The base path without leading or trailing slashes; empty for the standalone dashboard.</summary>
    public string BasePath { get; }

    /// <summary>The overview.</summary>
    public string Overview => BasePath; // "" is the base address itself

    /// <summary>The jobs table on the overview.</summary>
    public string Jobs => $"{Root}#jobs";

    /// <summary>The workers section on the overview.</summary>
    public string Workers => $"{Root}#workers";

    /// <summary>A job's page.</summary>
    public string Job(string jobName) => $"{Prefix}jobs/{Uri.EscapeDataString(jobName)}";

    /// <summary>The overview's jobs table filtered by <paramref name="query"/>, or the overview when it is blank.</summary>
    public string Search(string? query) =>
        string.IsNullOrWhiteSpace(query) ? Root : $"{Root}?q={Uri.EscapeDataString(query.Trim())}#jobs";

    // "./" for the base address, so a fragment or query isn't taken relative to the current page.
    private string Root => BasePath.Length == 0 ? "./" : BasePath;

    private string Prefix => BasePath.Length == 0 ? "" : BasePath + "/";
}
