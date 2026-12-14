using AdamE.Oahu;

namespace ReferenceApp;

internal sealed partial class Gallery
{
    // Keep the cold-launch request until SwiftUI has a navigation stack to receive it.
    private readonly StateSource<TaskLink?> _pendingLink = new(null);
    private long _request;

    public IOahuState<TaskLink?> PendingLink => _pendingLink;

    public bool OpenLink(string? url)
    {
        const string prefix = "oahu-reference://task/";
        if (url is null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        string key = url[prefix.Length..];
        if (key.Length > 64 || key.Split('-') is not [var workspace, var id] ||
            id.Length == 0 || !id.All(char.IsAsciiLetterOrDigit))
            return false;

        Workspace? target = workspace switch
        {
            "studio" => Workspace.Studio,
            "home" => Workspace.Home,
            _ => null
        };
        if (target is null)
            return false;

        _pendingLink.Set(new TaskLink(target.Value, key, ++_request));
        return true;
    }

    public void ConsumeLink(long request)
    {
        if (_pendingLink.Current?.Request == request)
            _pendingLink.Set(null);
    }
}
