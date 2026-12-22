namespace Actynote.Blazor.Services;

/// <summary>Lets the banner's settings dialog (in the layout) tell the page the model list changed.</summary>
public sealed class AiSettingsState
{
    public event Action? Changed;
    public event Action? OpenRequested;
    public void NotifyChanged() => Changed?.Invoke();
    public void RequestOpen() => OpenRequested?.Invoke();
}
