namespace Novis.Dashboard;

/// <summary>How much of the dashboard's own top bar to show.</summary>
public enum DashboardTopBar
{
    /// <summary>The full bar: name, sections, search and the live indicator. The standalone dashboard's.</summary>
    Full,

    /// <summary>A slim bar with the sections, search and the live indicator, for a host that has its own header.</summary>
    Compact,

    /// <summary>No bar; the host's menu leads to the dashboard.</summary>
    None,
}
