using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>
/// Terminal workspace: tabs holding one or more split panes, session lifetime across
/// navigation, split/duplicate/rename/move, close confirmation and appearance sync.
/// </summary>
public sealed partial class TerminalWorkspaceViewModel : PageViewModel
{
    public ObservableCollection<TerminalTabViewModel> Tabs { get; } = [];

    [ObservableProperty] private TerminalTabViewModel? _selectedTab;
    [ObservableProperty] private TerminalColorScheme _colorScheme = TerminalSchemes.DefaultDark;
    [ObservableProperty] private TerminalPreferences _preferences = TerminalPreferences.Default;
    [ObservableProperty] private bool _isCloseConfirming;
    [ObservableProperty] private string _closeConfirmText = string.Empty;
    private TerminalTabViewModel? _pendingCloseTab;
    private bool _filePanelInitialized;
    private AppLaunchOptions? _pendingLaunch;

    public FilePanelViewModel FilePanel { get; } = new();
    public event Action<TerminalSessionViewModel>? SessionClosed;
    public event Action<TerminalSessionViewModel>? SessionCreated;
    public event Action? OpenDualPaneRequested;

    public TerminalWorkspaceViewModel(AppLaunchOptions? launch = null)
    {
        _pendingLaunch = launch;
        Tabs.CollectionChanged += OnTabsChanged;
    }

    public override string Title => "终端";
    public override string Subtitle => $"{Tabs.Count} 个标签 · {Tabs.Sum(tab => tab.PaneCount)} 个会话";
    public bool HasNoTabs => Tabs.Count == 0;
    public bool HasSelectedTab => SelectedTab is not null;
    public TerminalSessionViewModel? SelectedSession => SelectedTab?.ActiveSession;

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasNoTabs));
        OnPropertyChanged(nameof(HasSelectedTab));
        OnPropertyChanged(nameof(Subtitle));
    }

    partial void OnSelectedTabChanged(TerminalTabViewModel? value)
    {
        if (value is not null && !Tabs.Contains(value))
        {
            SelectedTab = Tabs.Count > 0 ? Tabs[^1] : null;
            return;
        }
        OnPropertyChanged(nameof(HasSelectedTab));
        OnPropertyChanged(nameof(SelectedSession));
        _ = FilePanel.AttachAsync(SelectedSession);
    }

    private void EnsureFilePanelReady()
    {
        if (!_filePanelInitialized)
        {
            _filePanelInitialized = true;
            _ = FilePanel.InitializeAsync();
        }
        _ = FilePanel.AttachAsync(SelectedSession);
    }

    [RelayCommand]
    private void ToggleFilePanel()
    {
        FilePanel.ToggleOpen();
        if (FilePanel.IsOpen) EnsureFilePanelReady();
    }

    [RelayCommand]
    private void OpenDualPane()
    {
        EnsureFilePanelReady();
        OpenDualPaneRequested?.Invoke();
    }

    public Task RefreshFilePanelAsync() => FilePanel.AttachAsync(SelectedSession);

    partial void OnColorSchemeChanged(TerminalColorScheme value)
    {
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) pane.Session.ColorScheme = value;
    }

    partial void OnPreferencesChanged(TerminalPreferences value)
    {
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) pane.Session.Preferences = value;
    }

    public TerminalTabViewModel AddTab(TerminalSessionViewModel session, bool select = true)
    {
        session.ColorScheme = ColorScheme;
        session.Preferences = Preferences;
        var tab = new TerminalTabViewModel(session);
        tab.ActivePaneChanged += () => OnTabChanged(tab);
        Tabs.Add(tab);
        SessionCreated?.Invoke(session);
        if (select) SelectedTab = tab;
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
        return tab;
    }

    private void OnTabChanged(TerminalTabViewModel tab)
    {
        if (ReferenceEquals(tab, SelectedTab))
        {
            OnPropertyChanged(nameof(SelectedSession));
            OnPropertyChanged(nameof(Subtitle));
            _ = FilePanel.AttachAsync(SelectedSession);
        }
    }

    /// <summary>Creates and starts a local terminal tab.</summary>
    public LocalTerminalViewModel AddLocalTab()
    {
        var launch = _pendingLaunch;
        _pendingLaunch = null;
        var session = new LocalTerminalViewModel(Preferences, launch);
        AddTab(session);
        _ = session.StartAsync();
        return session;
    }

    public SshTerminalViewModel AddSshTab(Host host, SshConnectOptions options)
    {
        var session = new SshTerminalViewModel(host, options, Preferences);
        AddTab(session);
        return session;
    }

    public void SelectTab(TerminalTabViewModel tab)
    {
        if (Tabs.Contains(tab)) SelectedTab = tab;
    }

    public void SelectNextTab()
    {
        if (Tabs.Count == 0 || SelectedTab is null) return;
        var index = Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[(index + 1) % Tabs.Count];
    }

    public void SelectPreviousTab()
    {
        if (Tabs.Count == 0 || SelectedTab is null) return;
        var index = Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[(index - 1 + Tabs.Count) % Tabs.Count];
    }

    public bool SelectTabAt(int oneBasedIndex)
    {
        if (oneBasedIndex < 1 || oneBasedIndex > Tabs.Count) return false;
        SelectedTab = Tabs[oneBasedIndex - 1];
        return true;
    }

    /// <summary>Requests closing a tab; connected SSH tabs require confirmation first.</summary>
    public void RequestCloseTab(TerminalTabViewModel tab)
    {
        if (!Tabs.Contains(tab)) return;
        var hasConnectedSsh = tab.Panes.Any(pane => pane.Session.NeedsCloseConfirmation);
        if (hasConnectedSsh)
        {
            _pendingCloseTab = tab;
            CloseConfirmText = $"标签「{tab.TabTitle}」包含已连接的 SSH 会话（{tab.PaneCount} 个窗格），确认关闭？";
            IsCloseConfirming = true;
            return;
        }
        CloseTab(tab);
    }

    [RelayCommand]
    private void ConfirmCloseTab()
    {
        var tab = _pendingCloseTab;
        _pendingCloseTab = null;
        IsCloseConfirming = false;
        if (tab is not null) CloseTab(tab);
    }

    [RelayCommand]
    private void CancelCloseTab()
    {
        _pendingCloseTab = null;
        IsCloseConfirming = false;
    }

    /// <summary>Closes one tab and all its panes, selecting a neighbour.</summary>
    public void CloseTab(TerminalTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        var wasSelected = ReferenceEquals(SelectedTab, tab);
        Tabs.RemoveAt(index);
        if (Tabs.Count == 0)
        {
            SelectedTab = null;
        }
        else if (wasSelected)
        {
            SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        }
        var closedSessions = tab.Panes.Select(pane => pane.Session).ToList();
        tab.CloseAll();
        foreach (var session in closedSessions) SessionClosed?.Invoke(session);
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
    }

    public void ClosePane(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!Tabs.Contains(tab)) return;
        if (tab.Panes.Count <= 1)
        {
            RequestCloseTab(tab);
            return;
        }
        var paneSession = pane.Session;
        tab.RemovePane(pane);
        SessionClosed?.Invoke(paneSession);
        OnPropertyChanged(nameof(Subtitle));
    }

    [RelayCommand]
    private void CloseSelectedTab()
    {
        if (SelectedTab is not null) RequestCloseTab(SelectedTab);
    }

    [RelayCommand]
    private void CloseSelectedPane()
    {
        if (SelectedTab is { ActivePane: { } pane }) ClosePane(SelectedTab, pane);
    }

    [RelayCommand]
    private void NewLocalTab() => AddLocalTab();

    [RelayCommand]
    private void SplitColumns() => SplitSelected(SplitOrientation.Columns);

    [RelayCommand]
    private void SplitRows() => SplitSelected(SplitOrientation.Rows);

    public void SplitSelected(SplitOrientation orientation)
    {
        var tab = SelectedTab;
        if (tab?.ActiveSession is not { } active || tab.Panes.Count >= 4) return;
        var duplicate = active.DuplicateSession();
        if (duplicate is null) return;
        duplicate.ColorScheme = ColorScheme;
        duplicate.Preferences = Preferences;
        tab.SplitOrientation = orientation;
        tab.IsMaximized = false;
        tab.AddPane(duplicate, activate: true);
        _ = duplicate.StartAsync();
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
    }

    [RelayCommand]
    private void ToggleMaximize()
    {
        if (SelectedTab is not null) SelectedTab.IsMaximized = !SelectedTab.IsMaximized;
    }

    [RelayCommand]
    private void DuplicateSelectedTab()
    {
        var active = SelectedTab?.ActiveSession;
        if (active?.DuplicateSession() is not { } duplicate) return;
        duplicate.ColorScheme = ColorScheme;
        duplicate.Preferences = Preferences;
        AddTab(duplicate);
        _ = duplicate.StartAsync();
    }

    public void RenameSelectedTab(string? name)
    {
        if (SelectedSession is not { } session) return;
        session.Rename(name);
        SelectedTab?.RefreshTitle();
        OnPropertyChanged(nameof(SelectedSession));
    }

    public void MoveTab(TerminalTabViewModel tab, int delta)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        var next = Math.Clamp(index + delta, 0, Tabs.Count - 1);
        if (next == index) return;
        Tabs.Move(index, next);
        OnPropertyChanged(nameof(Subtitle));
    }

    public void CloseAll()
    {
        var sessions = Tabs.SelectMany(tab => tab.Panes.Select(pane => pane.Session)).ToList();
        foreach (var tab in Tabs.ToList())
        {
            try { tab.CloseAll(); } catch (Exception) { }
        }
        foreach (var session in sessions) SessionClosed?.Invoke(session);
        Tabs.Clear();
        SelectedTab = null;
        _pendingCloseTab = null;
        IsCloseConfirming = false;
        FilePanel.Detach();
    }
}
