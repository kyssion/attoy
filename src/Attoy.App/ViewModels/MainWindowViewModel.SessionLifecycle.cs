using Attoy.App.Services;
using Attoy.App.Views;
using Attoy.Ai;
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
        if (_notifications.LastNotifiedSession is { } session)
        {
            var tab = _terminalWorkspace.Tabs.FirstOrDefault(candidate =>
                candidate.Panes.Any(pane => pane.Sessions.Contains(session)));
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
            if (_terminalWorkspace.Tabs.Any(tab => tab.Panes.Any(pane => pane.Sessions.Contains(session))))
                _terminalWorkspace.CloseTabBySession(session);
        });
    }

    private void OnSidePanelAction(string id, SidePanelState state)
    {
        if (!state.IsDetached || !state.IsOpen) return;
        if (_window is null) return;
        var content = CreateSidePanelContent(id);
        if (content is null) return;
        if (_detachedPanelWindows.Remove(id, out var existing))
        {
            try { existing.Close(); } catch (Exception) { }
        }
        var title = _terminalWorkspace.SidePanels.Definition(id)?.Title ?? Localization.TCurrent("main.side_panel.fallback_title");
        var window = new DetachedPanelWindow(title, content, () => _terminalWorkspace.SidePanels.Redock(id));
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(window, _detachedPanelWindows.GetValueOrDefault(id))) _detachedPanelWindows.Remove(id);
            var panel = _terminalWorkspace.SidePanels.Find(id);
            if (panel is { IsDetached: true, IsOpen: true })
                _terminalWorkspace.SidePanels.Redock(id);
        };
        _detachedPanelWindows[id] = window;
        window.Show(_window);
    }

    private void SyncSidePanelState()
    {
        var activeId = _terminalWorkspace.SidePanels.ActiveId;
        var panel = _terminalWorkspace.SidePanels.Find(activeId);
        var definition = panel is null ? null : _terminalWorkspace.SidePanels.Definition(activeId);
        HasSidePanel = panel is not null && !panel.IsDetached;
        HasSidePanelLeft = HasSidePanel && panel?.Side == "left";
        HasSidePanelRight = HasSidePanel && panel?.Side != "left";
        ActiveSidePanelId = activeId;
        ActiveSidePanelTitle = definition?.Title ?? string.Empty;
        ActiveSidePanelGlyph = definition?.Glyph ?? string.Empty;
        ActiveSidePanelSide = panel?.Side ?? "right";
        ActiveSidePanelSideLabel = Localization.FormatCurrent("main.side_panel.dock_format", ActiveSidePanelSide);
        ActiveSidePanelWidth = panel?.Width ?? 360;
        SidePanelContent = panel is null || panel.IsDetached ? null : CreateSidePanelContent(activeId);
        foreach (var (id, window) in _detachedPanelWindows.ToList())
        {
            var candidate = _terminalWorkspace.SidePanels.Find(id);
            if (candidate is { IsOpen: true, IsDetached: true }) continue;
            _detachedPanelWindows.Remove(id);
            try { window.Close(); } catch (Exception) { }
        }
        OnPropertyChanged(nameof(SidePanels));
    }

    private object? CreateSidePanelContent(string id) => id switch
    {
        "hosts" => _sideHostsPage,
        "session-logs" => _sideSessionLogsPage ??= new SessionLogsPageViewModel(_services.SessionLogs),
        "monitor" => _sideMonitorPage ??= new MonitorPageViewModel(() => _terminalWorkspace.AllSessions, tasks: _services.BackgroundTasks),
        "notes" => _sideNotesPage ??= _notesPage ??= new NotesPanelViewModel(_services.Notes),
        "files" => EnsureSideFilePanel(),
        "ai" => EnsureSideAiViewModel(),
        "transfer" => EnsureSideTransferViewModel(),
        _ => null,
    };

    private FilePanelViewModel EnsureSideFilePanel()
    {
        if (_sideFilePanel is null)
        {
            _sideFilePanel = new FilePanelViewModel(bookmarkStore: _services.FileBookmarks, historyStore: _services.TransferHistory);
            _ = _sideFilePanel.InitializeAsync();
        }
        return _sideFilePanel;
    }

    private AiAssistantViewModel EnsureSideAiViewModel()
    {
        if (_sideAiViewModel is null)
        {
            var owner = _window;
            var (viewModel, toolHost) = CreateAiAssistantViewModel(() => owner);
            _sideAiViewModel = viewModel;
            _sideAiToolHost = toolHost;
        }
        return _sideAiViewModel;
    }

    private TransferCenterViewModel EnsureSideTransferViewModel() =>
        _sideTransferViewModel ??= new TransferCenterViewModel(_terminalWorkspace.FilePanel.TransferQueue);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleSidePanel(string id) => _terminalWorkspace.SidePanels.Toggle(id);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task CloseSidePanel()
    {
        if (string.IsNullOrEmpty(ActiveSidePanelId)) return;
        if (SidePanelContent is NotesPanelViewModel { IsDirty: true } notes)
        {
            var proceed = await _dialogs.ConfirmAsync(
                Localization.TCurrent("notes.close_title"),
                Localization.TCurrent("notes.close_message"),
                Localization.TCurrent("notes.close_discard"),
                Localization.TCurrent("notes.close_cancel"));
            if (!proceed) return;
            notes.DiscardChanges();
        }
        _terminalWorkspace.SidePanels.CloseActive();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void SwapSidePanelSide()
    {
        if (!string.IsNullOrEmpty(ActiveSidePanelId)) _terminalWorkspace.SidePanels.SwapSide(ActiveSidePanelId);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void NarrowSidePanel()
    {
        if (!string.IsNullOrEmpty(ActiveSidePanelId))
            _terminalWorkspace.SidePanels.SetWidth(ActiveSidePanelId, (ActiveSidePanelWidth - 60));
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void WidenSidePanel()
    {
        if (!string.IsNullOrEmpty(ActiveSidePanelId))
            _terminalWorkspace.SidePanels.SetWidth(ActiveSidePanelId, (ActiveSidePanelWidth + 60));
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

    private void OnSettingChanged(string key)
    {
        _services.Events.Publish(new AppSettingChangedEvent(key));
        if (key == "window_title_follow_session") UpdateWindowTitle();
        else if (key == "show_terminal_rtt") ApplyTerminalPreferences();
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
