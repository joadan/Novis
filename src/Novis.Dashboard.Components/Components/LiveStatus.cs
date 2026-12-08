namespace Novis.Dashboard.Components;

/// <summary>Whether the current page is receiving live events; shown as the "Live" pill. One per circuit.</summary>
internal sealed class LiveStatus
{
    private LiveState _state = LiveState.Connecting;

    public event Action? Changed;

    /// <summary>
    /// Starts as <see cref="LiveState.Connecting"/>: a prerendered page, or one whose circuit never
    /// connects, has no live connection yet. A live page sets it once it subscribes.
    /// </summary>
    public LiveState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                Changed?.Invoke();
            }
        }
    }

    public bool IsLive => _state == LiveState.Live;
}

internal enum LiveState
{
    Connecting,
    Live,
    Reconnecting,
}
