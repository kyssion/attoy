using Attoy.App.Services;
using Attoy.Core.Records;
using Attoy.Core.Workspaces;
using Attoy.Protocols.Ssh;

namespace Attoy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void LocalAiEntry() => OpenAiAssistant();

    public void FocusNotificationTarget()
    {
        IsToastVisible = false;
        if (_lastNotifiedSession is { } session)
        {
            var tab = _terminalWorkspace.Tabs.FirstOrDefault(candidate =>
                candidate.Panes.Any(pane => ReferenceEquals(pane.Session, session)));
            if (tab is not null)
            {
                Select("terminal");
                _terminalWorkspace.SelectTab(tab);
                return;
            }
        }
        Select("terminal");
    }

    private void OnSessionEnded(TerminalSessionViewModel session)
    {
        var policy = "keep";
        try { policy = _services.Settings.GetString("close_on_end"); } catch (Exception) { }
        var shouldClose = policy == "always" || (policy == "clean" && session.LastExitCode == 0);
        if (!shouldClose) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_terminalWorkspace.Tabs.Any(tab => tab.Panes.Any(pane => ReferenceEquals(pane.Session, session))))
                _terminalWorkspace.CloseTabBySession(session);
        });
    }

    private void OnSidePanelAction(string id, SidePanelState state)
    {
        switch (id)
        {
            case "hosts": Select("hosts"); break;
            case "files":
                if (!state.IsDetached) _ = _terminalWorkspace.OpenFilePanelAsync();
                break;
            case "ai": OpenAiAssistant(); break;
            case "monitor":
                if (!_terminalWorkspace.IsMonitorPanelOpen) _terminalWorkspace.ToggleMonitorPanelCommand.Execute(null);
                break;
            case "transfer": OpenTransferCenter(); break;
            case "session-logs": Select("session-logs"); break;
            case "notes":
                ShowToast("笔记", "笔记面板将在后续阶段提供完整内容。");
                break;
        }
    }

    private void SyncSidePanelState()
    {
        var activeId = _terminalWorkspace.SidePanels.ActiveId;
        var panel = _terminalWorkspace.SidePanels.Find(activeId);
        var definition = panel is null ? null : _terminalWorkspace.SidePanels.Definition(activeId);
        HasSidePanel = panel is not null && !panel.IsDetached;
        ActiveSidePanelId = activeId;
        ActiveSidePanelTitle = definition?.Title ?? string.Empty;
        ActiveSidePanelGlyph = definition?.Glyph ?? string.Empty;
        ActiveSidePanelSide = panel?.Side ?? "right";
        ActiveSidePanelWidth = panel?.Width ?? 360;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleSidePanel(string id) => _terminalWorkspace.SidePanels.Toggle(id);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void CloseSidePanel() => _terminalWorkspace.SidePanels.CloseActive();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void SwapSidePanelSide()
    {
        if (!string.IsNullOrEmpty(ActiveSidePanelId)) _terminalWorkspace.SidePanels.SwapSide(ActiveSidePanelId);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void DetachSidePanel()
    {
        if (!string.IsNullOrEmpty(ActiveSidePanelId)) _terminalWorkspace.SidePanels.Detach(ActiveSidePanelId);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RedockSidePanel()
    {
        if (!string.IsNullOrEmpty(ActiveSidePanelId)) _terminalWorkspace.SidePanels.Redock(ActiveSidePanelId);
    }

    public void UpdateWindowTitle()
    {
        var follow = true;
        try { follow = _services.Settings.GetBool("window_title_follow_session"); } catch (Exception) { }
        var title = string.Empty;
        if (follow && _terminalWorkspace.SelectedSession is { } session) title = session.Title;
        if (string.IsNullOrWhiteSpace(title) && CurrentPage is { } page) title = CurrentPageTitle;
        WindowTitle = string.IsNullOrWhiteSpace(title) ? AppTitle : $"{title} · {AppTitle}";
    }
    private void AttachSshSessionEvents(TerminalSessionViewModel session)
    {
        if (session is not SshTerminalViewModel ssh) return;
        ssh.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SshTerminalViewModel.IsConnected)) return;
            if (!ssh.IsConnected)
            {
                _forwardManager.StopForSession(ssh.Session);
            }
            else
            {
                _ = StartWaitingForwardsAsync(ssh);
                if (ReadSettingBool("sftp_auto_open", false))
                    _ = _terminalWorkspace.OpenFilePanelAsync();
            }
        };
    }

    private async Task StartWaitingForwardsAsync(SshTerminalViewModel ssh)
    {
        foreach (var rule in _services.Forwards.List().Where(rule => rule.HostId == ssh.HostId))
        {
            if (_forwardManager.GetInfo(rule.Id).State == ForwardState.Waiting && ssh.IsConnected)
                await _forwardManager.StartAsync(rule, ssh.Session);
        }
    }

    private void OnWorkspaceSessionStateChanged()
    {
        if (CurrentPage is TerminalWorkspaceViewModel)
        {
            CurrentPageTitle = _terminalWorkspace.Title;
            CurrentPageSubtitle = _terminalWorkspace.Subtitle;
        }
        if (_sessionPersistenceEnabled && !_restoringSessions)
            PersistSessionState();
        UpdateWindowTitle();
    }

    public void PersistSessionState()
    {
        try
        {
            _services.SessionState.Save(_terminalWorkspace.CaptureSessionState());
        }
        catch (Exception ex) when (ex is ConfigStoreException or IOException or UnauthorizedAccessException or ConfigConflictException)
        {
            // Persisting workspace intents is best-effort and must not break active sessions.
        }
    }

    public SessionState? LoadSavedSessionState() => _services.SessionState.Load();


}
