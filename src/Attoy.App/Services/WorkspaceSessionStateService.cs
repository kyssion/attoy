using Attoy.App.ViewModels;

namespace Attoy.App.Services;

/// <summary>Captures terminal workspace tab/pane state (including pane-level tabs) for session restore.</summary>
public static class WorkspaceSessionStateService
{
    public static SessionPaneState? CapturePane(TerminalPaneViewModel pane)
    {
        var included = pane.Sessions.Where(session => !session.IsSensitive).ToList();
        if (included.Count == 0) return null;
        SessionPaneState StateFor(TerminalSessionViewModel session) => session switch
        {
            SshTerminalViewModel ssh => new SessionPaneState("ssh", HostId: ssh.HostId, Title: ssh.CustomTitle),
            LocalTerminalViewModel local => new SessionPaneState("local", ShellId: local.LaunchOptions?.LocalShell,
                Directory: local.LaunchOptions?.Directory, Title: local.CustomTitle),
            _ => new SessionPaneState("local", Title: session.CustomTitle ?? session.Title),
        };
        var tabs = included.Select(StateFor).ToList();
        var activeIndex = Math.Max(0, included.IndexOf(pane.Session));
        return tabs[activeIndex] with { Tabs = tabs, ActiveTabIndex = activeIndex };
    }

    public static SessionTabState CaptureTab(TerminalTabViewModel tab)
    {
        var includedPanes = tab.Panes.Where(pane => pane.Sessions.Any(session => !session.IsSensitive)).ToList();
        var panes = includedPanes.Select(CapturePane).Where(state => state is not null).Cast<SessionPaneState>().ToList();
        var activeIndex = tab.ActivePane is null || !includedPanes.Contains(tab.ActivePane)
            ? 0
            : Math.Max(0, includedPanes.IndexOf(tab.ActivePane));
        return new SessionTabState(
            panes,
            activeIndex,
            tab.ColorTag,
            tab.IsLocked,
            tab.SplitOrientation.ToString(),
            tab.IsMaximized,
            tab.ColumnRatio,
            tab.RowRatio,
            tab.Layout.ToString(),
            tab.GridColumns);
    }
}
