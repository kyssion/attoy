namespace Attoy.App.Services;

public enum TerminalClipboardAction
{
    Block,
    Ask,
    Allow,
}

/// <summary>Decides how OSC 52 remote clipboard writes are handled for a configured policy.</summary>
public static class TerminalClipboardPolicy
{
    public static TerminalClipboardAction Decide(string? policy) => policy switch
    {
        "block" => TerminalClipboardAction.Block,
        "allow" => TerminalClipboardAction.Allow,
        _ => TerminalClipboardAction.Ask,
    };
}
