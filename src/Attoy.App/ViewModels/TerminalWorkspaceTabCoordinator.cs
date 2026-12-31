using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;

namespace Attoy.App.ViewModels;

/// <summary>Owns terminal tab/pane lifecycle operations for <see cref="TerminalWorkspaceViewModel"/>.</summary>
internal sealed class TerminalWorkspaceTabCoordinator
{
    private readonly TerminalWorkspaceViewModel _owner;

    public TerminalWorkspaceTabCoordinator(TerminalWorkspaceViewModel owner) => _owner = owner;

    public TerminalTabViewModel AddTab(TerminalSessionViewModel session, bool select = true)
    {
        var tab = new TerminalTabViewModel(session);
        tab.ActivePaneChanged += () => _owner.OnTabActivePaneChanged(tab);
        PrepareSession(tab, session);
        _owner.Tabs.Add(tab);
        _owner.RaiseSessionCreated(session);
        if (select) _owner.SelectedTab = tab;
        else tab.IsActiveTab = ReferenceEquals(_owner.SelectedTab, tab);
        _owner.RaiseWorkspaceSnapshotChanged();
        return tab;
    }

    private void PrepareSession(TerminalTabViewModel tab, TerminalSessionViewModel session)
    {
        session.InputRouter = _owner.SendInputAsync;
        session.ColorScheme = _owner.ColorScheme;
        session.Preferences = _owner.Preferences;
        session.Highlighter = _owner.Highlighter;
        session.TriggerEngine = _owner.TriggerEngine;
        session.ShowLatency = _owner.ShowLatency;
        session.BellRequested += () => _owner.NotifyBell(session);
        if (session is SshTerminalViewModel ssh)
            ssh.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SshTerminalViewModel.IsConnected)) _owner.UpdateMonitorTarget();
            };
        session.OutputProduced += () => tab.MarkOutput();
        session.CommandCompleted += code => tab.MarkCommandCompleted(code);
    }

    public TerminalSessionViewModel? DuplicatePaneSession(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!_owner.Tabs.Contains(tab) || !tab.Panes.Contains(pane)) return null;
        var duplicate = pane.Session.DuplicateSession();
        if (duplicate is null) return null;
        PrepareSession(tab, duplicate);
        pane.AddSession(duplicate, activate: true);
        tab.ActivePane = pane;
        _owner.RaiseSessionCreated(duplicate);
        _ = duplicate.StartAsync();
        _owner.RaiseWorkspaceSnapshotChanged();
        return duplicate;
    }

    public bool ClosePaneSession(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!_owner.Tabs.Contains(tab) || !tab.Panes.Contains(pane)) return false;
        if (pane.Sessions.Count <= 1)
        {
            ClosePane(tab, pane);
            return true;
        }
        var closing = pane.Session;
        _owner.RemoveBroadcastTarget(closing);
        pane.RemoveSession(closing);
        try { closing.Close(); } catch (Exception) { }
        _owner.RaiseSessionClosed(closing);
        tab.RefreshTitle();
        if (ReferenceEquals(tab, _owner.SelectedTab)) _owner.RaiseSelectedSessionChanged();
        _owner.RaiseSessionStateChanged();
        return true;
    }

    public void SelectPaneSession(TerminalTabViewModel tab, TerminalPaneViewModel pane, TerminalSessionViewModel session)
    {
        if (!_owner.Tabs.Contains(tab) || !tab.Panes.Contains(pane) || !pane.Sessions.Contains(session)) return;
        pane.ActiveSession = session;
        tab.ActivePane = pane;
        if (ReferenceEquals(tab, _owner.SelectedTab))
        {
            _owner.RaiseSelectedSessionChanged();
            _owner.AttachSelectedSessionToFilePanel();
            _owner.UpdateMonitorTarget();
        }
        _owner.RaiseSessionStateChanged();
    }

    public TerminalTabViewModel RestoreTab(
        IReadOnlyList<TerminalSessionViewModel> sessions,
        int activePaneIndex,
        SplitOrientation orientation,
        bool isMaximized,
        string? colorTag,
        bool isLocked,
        bool select,
        double columnRatio = 0.5,
        double rowRatio = 0.5,
        TerminalPaneLayout layout = TerminalPaneLayout.Automatic,
        int gridColumns = 2) =>
        RestoreTab(sessions.Select(session => (IReadOnlyList<TerminalSessionViewModel>)[session]).ToList(),
            sessions.Select(_ => 0).ToList(), activePaneIndex, orientation, isMaximized, colorTag, isLocked,
            select, columnRatio, rowRatio, layout, gridColumns);

    public TerminalTabViewModel RestoreTab(
        IReadOnlyList<IReadOnlyList<TerminalSessionViewModel>> paneSessions,
        IReadOnlyList<int> activeTabIndexes,
        int activePaneIndex,
        SplitOrientation orientation,
        bool isMaximized,
        string? colorTag,
        bool isLocked,
        bool select,
        double columnRatio = 0.5,
        double rowRatio = 0.5,
        TerminalPaneLayout layout = TerminalPaneLayout.Automatic,
        int gridColumns = 2)
    {
        if (paneSessions.Count == 0 || paneSessions[0].Count == 0) throw new ArgumentException("At least one session is required", nameof(paneSessions));
        var firstSessions = paneSessions[0];
        var tab = new TerminalTabViewModel(firstSessions[0]);
        tab.ActivePaneChanged += () => _owner.OnTabActivePaneChanged(tab);
        PrepareSession(tab, firstSessions[0]);
        for (var i = 1; i < firstSessions.Count; i++)
        {
            PrepareSession(tab, firstSessions[i]);
            tab.Panes[0].AddSession(firstSessions[i], activate: false);
        }
        tab.Panes[0].ActiveSession = firstSessions[Math.Clamp(activeTabIndexes.Count > 0 ? activeTabIndexes[0] : 0, 0, firstSessions.Count - 1)];
        tab.SplitOrientation = orientation;
        tab.Layout = layout;
        tab.GridColumns = Math.Clamp(gridColumns, 1, 4);
        tab.IsMaximized = isMaximized;
        tab.ColorTag = colorTag;
        tab.IsLocked = isLocked;
        tab.ColumnRatio = columnRatio is > 0.05 and < 0.95 ? columnRatio : 0.5;
        tab.RowRatio = rowRatio is > 0.05 and < 0.95 ? rowRatio : 0.5;
        for (var i = 1; i < paneSessions.Count; i++)
        {
            var sessions = paneSessions[i];
            if (sessions.Count == 0) continue;
            foreach (var session in sessions) PrepareSession(tab, session);
            tab.AddPane(sessions, activeTabIndexes.Count > i ? activeTabIndexes[i] : 0, activate: false);
        }
        var allSessions = tab.Panes.SelectMany(pane => pane.Sessions).ToList();
        if (activePaneIndex >= 0 && activePaneIndex < tab.Panes.Count)
            tab.ActivePane = tab.Panes[activePaneIndex];
        foreach (var session in allSessions) _owner.RaiseSessionCreated(session);
        _owner.Tabs.Add(tab);
        if (select) _owner.SelectedTab = tab;
        else tab.IsActiveTab = ReferenceEquals(_owner.SelectedTab, tab);
        _owner.RaiseWorkspaceSnapshotChanged();
        return tab;
    }

    public SshTerminalViewModel AddSshTab(Host host, SshConnectOptions options, string? loginPassword = null)
    {
        var session = new SshTerminalViewModel(host, options, _owner.Preferences, loginPassword);
        AddTab(session);
        return session;
    }

    public void SelectTab(TerminalTabViewModel tab)
    {
        if (_owner.Tabs.Contains(tab)) _owner.SelectedTab = tab;
    }

    public void SelectNextTab()
    {
        if (_owner.Tabs.Count == 0 || _owner.SelectedTab is null) return;
        var index = _owner.Tabs.IndexOf(_owner.SelectedTab);
        _owner.SelectedTab = _owner.Tabs[(index + 1) % _owner.Tabs.Count];
    }

    public void SelectPreviousTab()
    {
        if (_owner.Tabs.Count == 0 || _owner.SelectedTab is null) return;
        var index = _owner.Tabs.IndexOf(_owner.SelectedTab);
        _owner.SelectedTab = _owner.Tabs[(index - 1 + _owner.Tabs.Count) % _owner.Tabs.Count];
    }

    public bool SelectTabAt(int oneBasedIndex)
    {
        if (oneBasedIndex < 1 || oneBasedIndex > _owner.Tabs.Count) return false;
        _owner.SelectedTab = _owner.Tabs[oneBasedIndex - 1];
        return true;
    }

    public void CloseTab(TerminalTabViewModel tab)
    {
        var index = _owner.Tabs.IndexOf(tab);
        if (index < 0) return;
        var wasSelected = ReferenceEquals(_owner.SelectedTab, tab);
        _owner.Tabs.RemoveAt(index);
        if (_owner.Tabs.Count == 0)
        {
            _owner.SelectedTab = null;
        }
        else if (wasSelected)
        {
            _owner.SelectedTab = _owner.Tabs[Math.Min(index, _owner.Tabs.Count - 1)];
        }
        var closedSessions = tab.Panes.SelectMany(pane => pane.Sessions).ToList();
        foreach (var closed in closedSessions) _owner.RemoveBroadcastTarget(closed);
        tab.CloseAll();
        foreach (var session in closedSessions) _owner.RaiseSessionClosed(session);
        _owner.RaiseWorkspaceSnapshotChanged();
    }

    public bool ValidateNoEmptyPanes(TerminalTabViewModel tab) =>
        tab.Panes.Count > 0 && tab.ActivePane is not null && tab.Panes.Contains(tab.ActivePane);

    public void ClosePane(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!_owner.Tabs.Contains(tab)) return;
        if (!ValidateNoEmptyPanes(tab))
        {
            _owner.Tabs.Remove(tab);
            if (ReferenceEquals(_owner.SelectedTab, tab)) _owner.SelectedTab = _owner.Tabs.FirstOrDefault();
            return;
        }
        if (tab.Panes.Count <= 1)
        {
            _owner.RequestCloseTab(tab);
            return;
        }
        var paneSessions = pane.Sessions.ToList();
        foreach (var paneSession in paneSessions) _owner.RemoveBroadcastTarget(paneSession);
        tab.RemovePane(pane);
        tab.RefreshTitle();
        foreach (var paneSession in paneSessions) _owner.RaiseSessionClosed(paneSession);
        _owner.RaiseWorkspaceSnapshotChanged();
    }

    public void CloseOtherPanes(TerminalTabViewModel tab, TerminalPaneViewModel keep)
    {
        if (!_owner.Tabs.Contains(tab) || !tab.Panes.Contains(keep)) return;
        foreach (var pane in tab.Panes.Where(p => !ReferenceEquals(p, keep)).ToList())
            ClosePane(tab, pane);
        tab.ActivePane = keep;
    }

    public void SplitSelected(SplitOrientation orientation)
    {
        var tab = _owner.SelectedTab;
        if (tab?.ActiveSession is not { } active || tab.Panes.Count >= 4) return;
        var duplicate = active.DuplicateSession();
        if (duplicate is null) return;
        PrepareSession(tab, duplicate);
        tab.SplitOrientation = orientation;
        tab.IsMaximized = false;
        tab.AddPane(duplicate, activate: true);
        _owner.RaiseSessionCreated(duplicate);
        _ = duplicate.StartAsync();
        _owner.RaiseWorkspaceSnapshotChanged();
    }

    public void ToggleMaximize()
    {
        if (_owner.SelectedTab is not null) _owner.SelectedTab.IsMaximized = !_owner.SelectedTab.IsMaximized;
    }

    public void DuplicateSelectedTab()
    {
        if (!_owner.CanAddTab) { _owner.RaiseTabLimitReached(); return; }
        var active = _owner.SelectedTab?.ActiveSession;
        if (active?.DuplicateSession() is not { } duplicate) return;
        AddTab(duplicate);
        _ = duplicate.StartAsync();
    }

    public void RenameSelectedTab(string? name)
    {
        if (_owner.SelectedSession is not { } session) return;
        session.Rename(name);
        _owner.SelectedTab?.RefreshTitle();
        _owner.RaiseSelectedSessionChanged();
        _owner.RaiseSessionStateChanged();
    }

    public void RenamePane(TerminalTabViewModel tab, TerminalPaneViewModel pane, string? name)
    {
        if (!_owner.Tabs.Contains(tab) || !tab.Panes.Contains(pane)) return;
        pane.Session.Rename(name);
        pane.RefreshTitle();
        if (ReferenceEquals(tab, _owner.SelectedTab)) _owner.RaiseSelectedSessionChanged();
        _owner.RaiseSessionStateChanged();
    }

    public void MoveTab(TerminalTabViewModel tab, int delta)
    {
        var index = _owner.Tabs.IndexOf(tab);
        if (index < 0) return;
        var next = Math.Clamp(index + delta, 0, _owner.Tabs.Count - 1);
        if (next == index) return;
        _owner.Tabs.Move(index, next);
        _owner.RaiseSubtitleChanged();
        _owner.RaiseSessionStateChanged();
    }

    public void CloseAll()
    {
        foreach (var tab in _owner.Tabs) tab.IsActiveTab = false;
        var sessions = _owner.Tabs.SelectMany(tab => tab.Panes.SelectMany(pane => pane.Sessions)).ToList();
        foreach (var tab in _owner.Tabs.ToList())
        {
            try { tab.CloseAll(); } catch (Exception) { }
        }
        foreach (var session in sessions) _owner.RaiseSessionClosed(session);
        _owner.ClearBroadcastTargetsInternal();
        _owner.Tabs.Clear();
        _owner.SelectedTab = null;
        _owner.ResetCloseConfirmation();
        _owner.FilePanel.Detach();
        _owner.MonitorPanel.Configure(null, Localization.TCurrent("i18n.terminal_vm.stats_target_none"), null);
        _owner.RaiseSessionStateChanged();
    }
}
