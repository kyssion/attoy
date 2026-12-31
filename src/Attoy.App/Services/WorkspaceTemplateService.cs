using Attoy.App.ViewModels;
using Attoy.Core.Workspaces;

namespace Attoy.App.Services;

/// <summary>Maps live terminal tabs/panes to and from persisted workspace template descriptors.</summary>
public static class WorkspaceTemplateService
{
    public static TerminalPaneLayout WorkspacePaneLayout(WorkspaceLayout layout) => layout switch
    {
        WorkspaceLayout.Grid => TerminalPaneLayout.Grid,
        WorkspaceLayout.SingleColumn => TerminalPaneLayout.SingleColumn,
        WorkspaceLayout.MainRight => TerminalPaneLayout.MainRight,
        WorkspaceLayout.MainBottom => TerminalPaneLayout.MainBottom,
        _ => TerminalPaneLayout.Automatic,
    };

    public static IReadOnlyList<IReadOnlyList<TerminalSessionViewModel>> BuildWorkspaceLayoutGroups(
        WorkspaceTemplate template, IReadOnlyList<TerminalSessionViewModel> sessions)
    {
        if (sessions.Count == 0) return [];
        if (template.Layout == WorkspaceLayout.Tabs)
            return sessions.Select(session => (IReadOnlyList<TerminalSessionViewModel>)[session]).ToList();
        return [sessions];
    }

    /// <summary>Builds a template from the current non-sensitive tabs/panes without saving it.</summary>
    public static WorkspaceTemplate? Capture(IReadOnlyList<TerminalTabViewModel> tabs, string name, out string error)
    {
        error = string.Empty;
        var visibleTabs = tabs
            .Select(tab => tab.Panes.Where(pane => pane.Sessions.Any(session => !session.IsSensitive)).ToList())
            .Where(panes => panes.Count > 0)
            .ToList();
        if (visibleTabs.Count == 0)
        {
            error = Localization.TCurrent("i18n.service.workspace_template.no_terminals");
            return null;
        }
        var terminals = new List<WorkspaceTerminal>();
        WorkspaceLayout layout;
        int columns;
        if (visibleTabs.Count > 1)
        {
            if (visibleTabs.Any(panes => panes.Count > 1))
            {
                error = Localization.TCurrent("i18n.service.workspace_template.multiple_tabs_mixed");
                return null;
            }
            layout = WorkspaceLayout.Tabs;
            columns = 1;
            foreach (var panes in visibleTabs)
            {
                var terminal = CaptureTerminal(panes[0].Session);
                if (terminal is not null) terminals.Add(terminal);
            }
        }
        else
        {
            var tab = tabs.First(candidate => candidate.Panes.Any(pane => pane.Sessions.Any(session => !session.IsSensitive)));
            (layout, columns) = MapTabLayout(tab, visibleTabs[0].Count);
            foreach (var pane in visibleTabs[0])
            {
                var terminal = CaptureTerminal(pane.Session);
                if (terminal is not null) terminals.Add(terminal);
            }
        }
        if (terminals.Count == 0)
        {
            error = Localization.TCurrent("i18n.service.workspace_template.unsupported_terminal");
            return null;
        }
        return new WorkspaceTemplate
        {
            Name = name,
            Layout = layout,
            Columns = columns,
            Terminals = terminals,
        };
    }

    public static (WorkspaceLayout Layout, int Columns) MapTabLayout(TerminalTabViewModel tab, int paneCount)
    {
        return tab.Layout switch
        {
            TerminalPaneLayout.Grid => (WorkspaceLayout.Grid, Math.Clamp(tab.GridColumns, 1, 4)),
            TerminalPaneLayout.SingleColumn => (WorkspaceLayout.SingleColumn, 1),
            TerminalPaneLayout.MainRight => (WorkspaceLayout.MainRight, Math.Clamp(tab.GridColumns, 1, 4)),
            TerminalPaneLayout.MainBottom => (WorkspaceLayout.MainBottom, Math.Clamp(tab.GridColumns, 1, 4)),
            _ => tab.SplitOrientation == SplitOrientation.Rows
                ? (WorkspaceLayout.SingleColumn, 1)
                : paneCount <= 1 ? (WorkspaceLayout.Grid, 1) : (WorkspaceLayout.Grid, Math.Min(2, paneCount)),
        };
    }

    public static WorkspaceTerminal? CaptureTerminal(TerminalSessionViewModel session)
    {
        if (session.IsSensitive) return null;
        if (session is SshTerminalViewModel ssh)
        {
            return new WorkspaceTerminal
            {
                HostId = ssh.HostId,
                Title = string.IsNullOrWhiteSpace(ssh.CustomTitle) ? null : ssh.CustomTitle.Trim(),
            };
        }
        if (session is LocalTerminalViewModel local)
        {
            var launch = local.LaunchOptions;
            return new WorkspaceTerminal
            {
                LocalShell = string.IsNullOrWhiteSpace(launch?.LocalShell) ? null : launch!.LocalShell!.Trim(),
                Title = string.IsNullOrWhiteSpace(local.CustomTitle) ? null : local.CustomTitle!.Trim(),
                Command = string.IsNullOrWhiteSpace(launch?.Command) ? null : launch!.Command!.Trim(),
            };
        }
        return null;
    }
}
