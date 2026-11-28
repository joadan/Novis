namespace Novis.Dashboard.Server.Components;

/// <summary>Whether the current page is receiving live events; shown as the "Live" pill. One per circuit.</summary>
internal sealed class LiveStatus
{
    private bool _isLive = true;

    public event Action? Changed;

    public bool IsLive
    {
        get => _isLive;
        set
        {
            if (_isLive != value)
            {
                _isLive = value;
                Changed?.Invoke();
            }
        }
    }
}
