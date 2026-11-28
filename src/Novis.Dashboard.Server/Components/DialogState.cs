namespace Novis.Dashboard.Server.Components;

/// <summary>
/// Whether a modal dialog is open in this circuit, so the layout can make the rest of the page
/// <c>inert</c> (unfocusable and hidden from assistive technology) while it is.
/// </summary>
internal sealed class DialogState
{
    public bool IsOpen { get; private set; }

    public event Action? Changed;

    public void Set(bool open)
    {
        if (open != IsOpen)
        {
            IsOpen = open;
            Changed?.Invoke();
        }
    }
}
