namespace Actynote.Blazor.Services;

/// <summary>Passes a Find request from the app toolbar to the workspace page.</summary>
public sealed class LookupRequestState
{
    private string? _pendingCode;

    public event Action? Changed;
    public event Action? NewWorkspaceRequested;

    public void Request(string code)
    {
        _pendingCode = code;
        Changed?.Invoke();
    }

    public string? TakePending()
    {
        var code = _pendingCode;
        _pendingCode = null;
        return code;
    }

    public void RequestNewWorkspace() => NewWorkspaceRequested?.Invoke();
}
