using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Triggers;
using Attoy.Protocols.Ssh;
using Attoy.Remote;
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
    [ObservableProperty] private bool _isBroadcastInput;
    private readonly List<TerminalSessionViewModel> _broadcastTargets = [];
    [ObservableProperty] private int _maxTabs = 12;
    [ObservableProperty] private bool _hoverSwitchTabs;
    [ObservableProperty] private string _doubleClickAction = "rename";
    [ObservableProperty] private string _tabStripOrientation = "Horizontal";
    [ObservableProperty] private TerminalHighlighter _highlighter = TerminalHighlighter.Empty;
    [ObservableProperty] private TriggerEngine _triggerEngine = TriggerEngine.Empty;
    private TerminalTabViewModel? _pendingCloseTab;
    private TerminalSessionViewModel? _monitorSession;
    private bool _filePanelInitialized;
    private AppLaunchOptions? _pendingLaunch;
    private readonly Attoy.Core.Settings.SettingsService? _settings;
    [ObservableProperty] private bool _aggregateVerticalTabs = true;
    [ObservableProperty] private bool _autoCollapseVerticalTabs;
    [ObservableProperty] private bool _isVerticalTabStripCollapsed;
    [ObservableProperty] private bool _showLatency;
    [ObservableProperty] private bool _isToolbarEditorOpen;
    [ObservableProperty] private ToolbarItemState? _selectedToolbarItem;
    [ObservableProperty] private string _selectedToolbarZone = "top-right";

    public FilePanelViewModel FilePanel { get; }
    public ToolbarDockController Toolbar { get; }
    public IReadOnlyList<string> ToolbarZones => ToolbarDockController.Zones;
    public IReadOnlyList<string> ToolbarIconSizes => ["small", "medium", "large"];
    public double ToolbarButtonFontSize => Toolbar.IconSize switch { "small" => 10, "large" => 15, _ => 12 };
    public IReadOnlyList<string> TerminalToolbarPositions => ["left", "right"];
    [ObservableProperty] private string _selectedToolbarIconSize = "medium";
    [ObservableProperty] private string _selectedTerminalToolbarPosition = "right";
    private bool _loadingToolbarPreferences;
    partial void OnSelectedToolbarIconSizeChanged(string value)
    {
        if (_loadingToolbarPreferences || string.IsNullOrEmpty(value)) return;
        Toolbar.SetIconSize(value);
    }
    partial void OnSelectedTerminalToolbarPositionChanged(string value)
    {
        if (_loadingToolbarPreferences || string.IsNullOrEmpty(value)) return;
        Toolbar.SetTerminalToolbarPosition(value);
        OnPropertyChanged(nameof(VerticalTabStripColumn));
        OnPropertyChanged(nameof(VerticalTabStripBorderThickness));
    }

    /// <summary>Column of the vertical tab strip: 0 for left toolbar position, 2 (right of terminal) otherwise.</summary>
    public int VerticalTabStripColumn => SelectedTerminalToolbarPosition == "left" ? 0 : 2;
    public Avalonia.Thickness VerticalTabStripBorderThickness =>
        SelectedTerminalToolbarPosition == "left" ? new Avalonia.Thickness(0, 0, 1, 0) : new Avalonia.Thickness(1, 0, 0, 0);
    public SidePanelController SidePanels { get; }
    public RemoteStatsViewModel MonitorPanel { get; } = new();
    [ObservableProperty] private bool _isMonitorPanelOpen;
    [ObservableProperty] private double _monitorPanelWidth = 320;
    public event Action<double>? MonitorPanelWidthChanged;
    public event Action<TerminalSessionViewModel>? SessionClosed;
    public event Action<TerminalSessionViewModel>? SessionCreated;
    public event Action? OpenDualPaneRequested;
    public event Action? ProcessManagerRequested;
    public event Action? OpenTransferCenterRequested;
    public event Action? BroadcastTargetsRequested;
    public event Action? NewTabPickerRequested;
    public event Action<TerminalSessionViewModel>? BellRequested;
    public event Action? SessionStateChanged;
    public event Action<string>? ToolbarError;
    public void ReportToolbarError(string message)
    {
        if (!string.IsNullOrWhiteSpace(message)) ToolbarError?.Invoke(message);
    }
    public event Action<SessionTabState>? MoveTabToNewWindowRequested;
    public event Action? TabLimitReached;
    public bool IsVerticalTabStrip => string.Equals(TabStripOrientation, "Vertical", StringComparison.OrdinalIgnoreCase);
    public bool IsHorizontalTabStrip => !IsVerticalTabStrip;
    partial void OnTabStripOrientationChanged(string value)
    {
        OnPropertyChanged(nameof(IsVerticalTabStrip));
        OnPropertyChanged(nameof(IsHorizontalTabStrip));
        RefreshTabGrouping();
    }
    public bool HasBroadcastTargets => _broadcastTargets.Count > 0;
    public IReadOnlyList<TerminalSessionViewModel> AllSessions =>
        Tabs.SelectMany(tab => tab.Panes.SelectMany(pane => pane.Sessions)).ToList();

    partial void OnMonitorPanelWidthChanged(double value)
    {
        var clamped = Math.Clamp(value, 260, 560);
        if (Math.Abs(clamped - value) > 0.01)
        {
            MonitorPanelWidth = clamped;
            return;
        }
        MonitorPanelWidthChanged?.Invoke(clamped);
    }

    private static IRemoteCommandRunner? CreateMonitorRunner(TerminalSessionViewModel? session) =>
        session is SshTerminalViewModel { IsConnected: true } ssh
            ? new SshRemoteCommandRunner(ssh.Session)
            : null;

    /// <summary>Keeps the side monitor panel attached to the active SSH session (stops if the target changes).</summary>
    public void UpdateMonitorTarget()
    {
        var session = SelectedSession;
        _monitorSession = session;
        var key = session?.SessionKey;
        string label;
        if (session is SshTerminalViewModel ssh)
        {
            label = ssh.IsConnected ? $"{ssh.HostLabel} · {ssh.Subtitle}" : $"{ssh.HostLabel} · 未连接";
        }
        else
        {
            label = session is null ? "未选择 SSH 会话" : "当前标签不是 SSH 会话";
        }
        MonitorPanel.Configure(() => CreateMonitorRunner(session), label, key);
    }

    [RelayCommand]
    private void ToggleMonitorPanel()
    {
        IsMonitorPanelOpen = !IsMonitorPanelOpen;
        if (IsMonitorPanelOpen) UpdateMonitorTarget();
    }

    [RelayCommand]
    private void NarrowerMonitorPanel() => MonitorPanelWidth -= 40;

    [RelayCommand]
    private void WiderMonitorPanel() => MonitorPanelWidth += 40;

    [RelayCommand]
    private void CloseMonitorPanel() => IsMonitorPanelOpen = false;
    public IReadOnlyList<TerminalSessionViewModel> BroadcastTargets => _broadcastTargets;
    public void SetBroadcastTargets(IEnumerable<TerminalSessionViewModel> targets)
    {
        _broadcastTargets.Clear();
        foreach (var target in targets.Distinct())
            if (Tabs.Any(tab => tab.Panes.Any(pane => pane.Sessions.Contains(target)))) _broadcastTargets.Add(target);
        NotifyBroadcastTargetsChanged();
    }
    public void ClearBroadcastTargets()
    {
        _broadcastTargets.Clear();
        NotifyBroadcastTargetsChanged();
    }

    private void NotifyBroadcastTargetsChanged()
    {
        OnPropertyChanged(nameof(HasBroadcastTargets));
        OnPropertyChanged(nameof(BroadcastTargets));
    }
    public bool CanAddTab => Tabs.Count < MaxTabs;
    public int TabCount => Tabs.Count;
    public void ApplyTabSettings(int maxTabs, bool hoverSwitch, string doubleClickAction, string orientation)
    {
        MaxTabs = Math.Clamp(maxTabs, 2, 32);
        HoverSwitchTabs = hoverSwitch;
        DoubleClickAction = doubleClickAction == "none" ? "none" : "rename";
        TabStripOrientation = string.Equals(orientation, "vertical", StringComparison.OrdinalIgnoreCase) ? "Vertical" : "Horizontal";
    }

    public TerminalWorkspaceViewModel(AppLaunchOptions? launch = null, FileBookmarkStore? bookmarkStore = null,
        TransferHistoryStore? transferHistory = null, Attoy.Core.Settings.SettingsService? settings = null)
    {
        _pendingLaunch = launch;
        _settings = settings;
        Toolbar = new ToolbarDockController(settings);
        FilePanel = new FilePanelViewModel(bookmarkStore: bookmarkStore, historyStore: transferHistory) { Toolbar = Toolbar };
        _loadingToolbarPreferences = true;
        SelectedToolbarIconSize = Toolbar.IconSize;
        SelectedTerminalToolbarPosition = Toolbar.TerminalToolbarPosition;
        _loadingToolbarPreferences = false;
        Toolbar.Changed += OnToolbarChanged;
        SidePanels = new SidePanelController(settings);
        Tabs.CollectionChanged += OnTabsChanged;
        try
        {
            if (settings is not null)
            {
                AggregateVerticalTabs = settings.GetBool("vertical_tabs_aggregate");
                AutoCollapseVerticalTabs = settings.GetBool("vertical_tabs_auto_collapse");
            }
        }
        catch (Exception) { }
    }

    public override string Title => "终端";
    public override string Subtitle => $"{Tabs.Count} 个标签 · {Tabs.Sum(tab => tab.PaneCount)} 个会话";
    public bool HasNoTabs => Tabs.Count == 0;
    public bool HasSelectedTab => SelectedTab is not null;
    public TerminalSessionViewModel? SelectedSession => SelectedTab?.ActiveSession;

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshTabIndices();
        OnPropertyChanged(nameof(HasNoTabs));
        OnPropertyChanged(nameof(HasSelectedTab));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(TabCount));
        RefreshTabGrouping();
        SessionStateChanged?.Invoke();
    }

    private void OnToolbarChanged()
    {
        OnPropertyChanged(nameof(ToolbarZones));
        OnPropertyChanged(nameof(ToolbarButtonFontSize));
        _loadingToolbarPreferences = true;
        if (SelectedToolbarIconSize != Toolbar.IconSize) SelectedToolbarIconSize = Toolbar.IconSize;
        if (SelectedTerminalToolbarPosition != Toolbar.TerminalToolbarPosition) SelectedTerminalToolbarPosition = Toolbar.TerminalToolbarPosition;
        _loadingToolbarPreferences = false;
        if (SelectedToolbarItem is null && Toolbar.Items.Count > 0) SelectedToolbarItem = Toolbar.Items[0];
        if (!string.IsNullOrWhiteSpace(Toolbar.LastError)) ToolbarError?.Invoke(Toolbar.LastError);
    }

    /// <summary>Groups vertical tabs by connection target (display only; no sessions merged).</summary>
    public void RefreshTabGrouping()
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tab in Tabs)
        {
            var session = tab.ActiveSession;
            var key = session is SshTerminalViewModel ssh
                ? $"{ssh.HostProtocol}|{ssh.HostId}|{ssh.HostUser}@{ssh.HostAddress}:{ssh.HostPort}|group={ssh.HostGroupForAutofill}|env={ssh.HostEnvironmentSignature}"
                : "local|" + tab.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
            tab.ConnectionGroupKey = key;
            if (session is SshTerminalViewModel sshTab)
            {
                seen.TryGetValue(key, out var count);
                tab.ShowGroupHeader = AggregateVerticalTabs && count == 0 && IsVerticalTabStrip;
                tab.GroupHeader = $"{sshTab.HostLabel} · {sshTab.HostUser}@{sshTab.HostAddress}:{sshTab.HostPort}" +
                    (string.IsNullOrWhiteSpace(sshTab.HostGroupForAutofill) ? string.Empty : $" · {sshTab.HostGroupForAutofill}");
                seen[key] = count + 1;
            }
            else
            {
                tab.ShowGroupHeader = false;
                tab.GroupHeader = string.Empty;
            }
        }
    }

    public void SetVerticalTabGrouping(bool aggregate)
    {
        AggregateVerticalTabs = aggregate;
        RefreshTabGrouping();
    }

    [RelayCommand]
    private void ToggleVerticalTabCollapse()
    {
        IsVerticalTabStripCollapsed = !IsVerticalTabStripCollapsed;
    }

    [RelayCommand]
    private void ToggleToolbarEditor()
    {
        IsToolbarEditorOpen = !IsToolbarEditorOpen;
        if (IsToolbarEditorOpen && SelectedToolbarItem is null) SelectedToolbarItem = Toolbar.Items.FirstOrDefault();
    }

    [RelayCommand]
    private void MoveSelectedToolbarItem()
    {
        if (SelectedToolbarItem is null) return;
        Toolbar.Move(SelectedToolbarItem.Id, SelectedToolbarZone);
    }

    [RelayCommand]
    private void HideSelectedToolbarItem()
    {
        if (SelectedToolbarItem is not null) Toolbar.Hide(SelectedToolbarItem.Id);
    }

    [RelayCommand]
    private void ShowSelectedToolbarItem()
    {
        if (SelectedToolbarItem is not null) Toolbar.Show(SelectedToolbarItem.Id);
    }

    [RelayCommand]
    private void ResetToolbarLayout() => Toolbar.Reset();

    [RelayCommand]
    private void ExecuteToolbarItem(string id)
    {
        switch (id)
        {
            case "new-tab": OpenNewTabPicker(); break;
            case "local": NewLocalTab(); break;
            case "broadcast":
                if (HasSelectedTab) IsBroadcastInput = !IsBroadcastInput;
                break;
            case "broadcast-targets": ChooseBroadcastTargets(); break;
            case "split-columns": SplitColumns(); break;
            case "split-rows": SplitRows(); break;
            case "maximize": ToggleMaximize(); break;
            case "close-pane": CloseSelectedPane(); break;
            case "files": ToggleFilePanel(); break;
            case "transfer": OpenTransferCenter(); break;
            case "monitor": ToggleMonitorPanel(); break;
            case "processes": OpenProcessManager(); break;
            case "dual-pane": OpenDualPane(); break;
        }
    }

    private void RefreshTabIndices()
    {
        for (var i = 0; i < Tabs.Count; i++)
            Tabs[i].IndexLabel = (i + 1).ToString();
    }

    partial void OnSelectedTabChanged(TerminalTabViewModel? value)
    {
        if (value is not null && !Tabs.Contains(value))
        {
            SelectedTab = Tabs.Count > 0 ? Tabs[^1] : null;
            return;
        }
        foreach (var tab in Tabs) tab.IsActiveTab = ReferenceEquals(tab, value);
        if (value is not null) value.HasBellAlert = false;
        OnPropertyChanged(nameof(HasSelectedTab));
        OnPropertyChanged(nameof(SelectedSession));
        _ = FilePanel.AttachAsync(SelectedSession);
        UpdateMonitorTarget();
        RefreshTabGrouping();
        SessionStateChanged?.Invoke();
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
    private void ChooseBroadcastTargets() => BroadcastTargetsRequested?.Invoke();

    [RelayCommand]
    private void OpenDualPane()
    {
        EnsureFilePanelReady();
        OpenDualPaneRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenProcessManager() => ProcessManagerRequested?.Invoke();

    [RelayCommand]
    private void OpenTransferCenter() => OpenTransferCenterRequested?.Invoke();

    public Task RefreshFilePanelAsync() => FilePanel.AttachAsync(SelectedSession);

    public async Task OpenFilePanelAsync()
    {
        FilePanel.IsOpen = true;
        if (!_filePanelInitialized)
        {
            _filePanelInitialized = true;
            await FilePanel.InitializeAsync();
        }
        await FilePanel.AttachAsync(SelectedSession);
    }

    partial void OnColorSchemeChanged(TerminalColorScheme value)
    {
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) foreach (var session in pane.Sessions) session.ColorScheme = value;
    }

    partial void OnPreferencesChanged(TerminalPreferences value)
    {
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) foreach (var session in pane.Sessions) session.Preferences = value;
    }

    partial void OnAutoCollapseVerticalTabsChanged(bool value)
    {
        IsVerticalTabStripCollapsed = value;
        OnPropertyChanged(nameof(EffectiveVerticalTabStripWidth));
    }

    partial void OnIsVerticalTabStripCollapsedChanged(bool value) =>
        OnPropertyChanged(nameof(EffectiveVerticalTabStripWidth));

    public double EffectiveVerticalTabStripWidth => IsVerticalTabStrip ? (IsVerticalTabStripCollapsed ? 36 : 200) : 0;

    public bool ValidatePaneStates()
    {
        var valid = true;
        foreach (var tab in Tabs.ToList())
        {
            if (!ValidateNoEmptyPanes(tab))
            {
                valid = false;
                Tabs.Remove(tab);
            }
        }
        if (SelectedTab is not null && !Tabs.Contains(SelectedTab)) SelectedTab = Tabs.FirstOrDefault();
        return valid;
    }

    public void SetVerticalTabHover(bool inside)
    {
        if (!AutoCollapseVerticalTabs) return;
        IsVerticalTabStripCollapsed = !inside;
    }

    partial void OnShowLatencyChanged(bool value)
    {
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) foreach (var session in pane.Sessions) session.ShowLatency = value;
    }

    /// <summary>Closes the tab owning a session (used by the session-end policy).</summary>
    public bool CloseTabBySession(TerminalSessionViewModel session)
    {
        var tab = Tabs.FirstOrDefault(candidate => candidate.Panes.Any(pane => pane.Sessions.Contains(session)));
        if (tab is null) return false;
        CloseTab(tab);
        return true;
    }

    partial void OnTriggerEngineChanged(TriggerEngine value)
    {
        var next = value ?? TriggerEngine.Empty;
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) foreach (var session in pane.Sessions) session.TriggerEngine = next;
    }

    partial void OnHighlighterChanged(TerminalHighlighter value)
    {
        var next = value ?? TerminalHighlighter.Empty;
        foreach (var tab in Tabs)
            foreach (var pane in tab.Panes) foreach (var session in pane.Sessions) session.Highlighter = next;
    }

    public TerminalTabViewModel AddTab(TerminalSessionViewModel session, bool select = true)
    {
        var tab = new TerminalTabViewModel(session);
        tab.ActivePaneChanged += () => OnTabChanged(tab);
        PrepareSession(tab, session);
        Tabs.Add(tab);
        SessionCreated?.Invoke(session);
        if (select) SelectedTab = tab;
        else tab.IsActiveTab = ReferenceEquals(SelectedTab, tab);
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
        return tab;
    }

    private void PrepareSession(TerminalTabViewModel tab, TerminalSessionViewModel session)
    {
        session.InputRouter = SendInputAsync;
        session.ColorScheme = ColorScheme;
        session.Preferences = Preferences;
        session.Highlighter = Highlighter;
        session.TriggerEngine = TriggerEngine;
        session.ShowLatency = ShowLatency;
        session.BellRequested += () => NotifyBell(session);
        if (session is SshTerminalViewModel ssh)
            ssh.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SshTerminalViewModel.IsConnected)) UpdateMonitorTarget();
            };
        session.OutputProduced += () => tab.MarkOutput();
        session.CommandCompleted += code => tab.MarkCommandCompleted(code);
    }

    /// <summary>Duplicates the active session inside a pane as a new pane-level tab.</summary>
    public TerminalSessionViewModel? DuplicatePaneSession(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!Tabs.Contains(tab) || !tab.Panes.Contains(pane)) return null;
        var duplicate = pane.Session.DuplicateSession();
        if (duplicate is null) return null;
        PrepareSession(tab, duplicate);
        pane.AddSession(duplicate, activate: true);
        tab.ActivePane = pane;
        SessionCreated?.Invoke(duplicate);
        _ = duplicate.StartAsync();
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
        return duplicate;
    }

    public bool ClosePaneSession(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!Tabs.Contains(tab) || !tab.Panes.Contains(pane)) return false;
        if (pane.Sessions.Count <= 1)
        {
            ClosePane(tab, pane);
            return true;
        }
        var closing = pane.Session;
        _broadcastTargets.Remove(closing);
        NotifyBroadcastTargetsChanged();
        pane.RemoveSession(closing);
        try { closing.Close(); } catch (Exception) { }
        SessionClosed?.Invoke(closing);
        tab.RefreshTitle();
        if (ReferenceEquals(tab, SelectedTab))
        {
            OnPropertyChanged(nameof(SelectedSession));
            OnPropertyChanged(nameof(Subtitle));
        }
        SessionStateChanged?.Invoke();
        return true;
    }

    public void SelectPaneSession(TerminalTabViewModel tab, TerminalPaneViewModel pane, TerminalSessionViewModel session)
    {
        if (!Tabs.Contains(tab) || !tab.Panes.Contains(pane) || !pane.Sessions.Contains(session)) return;
        pane.ActiveSession = session;
        tab.ActivePane = pane;
        if (ReferenceEquals(tab, SelectedTab))
        {
            OnPropertyChanged(nameof(SelectedSession));
            _ = FilePanel.AttachAsync(SelectedSession);
            UpdateMonitorTarget();
        }
        SessionStateChanged?.Invoke();
    }

    /// <summary>Restores a tab with several panes, styling and active pane index.</summary>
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

    /// <summary>Restores a tab whose panes may each contain multiple pane-level session tabs.</summary>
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
        tab.ActivePaneChanged += () => OnTabChanged(tab);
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
        foreach (var session in allSessions) SessionCreated?.Invoke(session);
        Tabs.Add(tab);
        if (select) SelectedTab = tab;
        else tab.IsActiveTab = ReferenceEquals(SelectedTab, tab);
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
        return tab;
    }

    public void NotifyBell(TerminalSessionViewModel session)
    {
        var tab = Tabs.FirstOrDefault(candidate => candidate.Panes.Any(pane => pane.Sessions.Contains(session)));
        if (tab is not null) tab.HasBellAlert = true;
        BellRequested?.Invoke(session);
    }

    /// <summary>Routes terminal input to the source pane, or to every pane in its tab when broadcast is enabled.</summary>
    public async Task SendInputAsync(TerminalSessionViewModel source, byte[] data)
    {
        if (!IsBroadcastInput)
        {
            await source.SendInputAsync(data);
            return;
        }
        if (_broadcastTargets.Count > 0)
        {
            var targets = _broadcastTargets
                .Where(target => Tabs.Any(candidate => candidate.Panes.Any(pane => pane.Sessions.Contains(target))))
                .ToList();
            if (targets.Count > 0)
            {
                foreach (var target in targets) await target.SendInputAsync(data);
                return;
            }
        }
        var tab = Tabs.FirstOrDefault(candidate => candidate.Panes.Any(pane => pane.Sessions.Contains(source)));
        if (tab is null)
        {
            await source.SendInputAsync(data);
            return;
        }
        foreach (var pane in tab.Panes.ToList())
            foreach (var session in pane.Sessions.ToList())
                await session.SendInputAsync(data);
    }

    private void OnTabChanged(TerminalTabViewModel tab)
    {
        if (ReferenceEquals(tab, SelectedTab))
        {
            OnPropertyChanged(nameof(SelectedSession));
            OnPropertyChanged(nameof(Subtitle));
            _ = FilePanel.AttachAsync(SelectedSession);
            UpdateMonitorTarget();
        }
    }

    /// <summary>Creates and starts a local terminal tab.</summary>
    public LocalTerminalViewModel AddLocalTab(string? shellId = null) =>
        AddLocalTabWithOptions(_pendingLaunch, shellId, takePendingLaunch: true);

    public LocalTerminalViewModel AddLocalTabWithOptions(AppLaunchOptions? launch, string? shellId = null,
        bool takePendingLaunch = false, bool select = true)
    {
        if (takePendingLaunch)
        {
            launch = _pendingLaunch;
            _pendingLaunch = null;
        }
        var session = CreateLocalSession(launch, shellId);
        AddTab(session, select);
        _ = session.StartAsync();
        return session;
    }

    public LocalTerminalViewModel CreateLocalSession(AppLaunchOptions? launch, string? shellId = null)
    {
        if (!string.IsNullOrWhiteSpace(shellId))
            launch = (launch ?? new AppLaunchOptions()) with { LocalShell = shellId };
        if (launch?.Sensitive != true && string.IsNullOrWhiteSpace(launch?.Directory) && _settings is not null)
        {
            var remembered = new RememberedDirectoryStore(_settings).Get("local");
            if (!string.IsNullOrWhiteSpace(remembered) && Directory.Exists(remembered))
                launch = (launch ?? new AppLaunchOptions()) with { Directory = remembered };
        }
        return new LocalTerminalViewModel(Preferences, launch);
    }

    [RelayCommand]
    private void OpenNewTabPicker() => NewTabPickerRequested?.Invoke();

    public SessionState CaptureSessionState()
    {
        var tabs = new List<SessionTabState>();
        var selected = -1;
        foreach (var tab in Tabs)
        {
            if (tab.Panes.All(pane => pane.Sessions.All(session => session.IsSensitive))) continue;
            if (ReferenceEquals(tab, SelectedTab)) selected = tabs.Count;
            tabs.Add(CaptureTabState(tab));
        }
        return new SessionState(tabs, selected);
    }

    public SessionTabState CaptureTabState(TerminalTabViewModel tab) => WorkspaceSessionStateService.CaptureTab(tab);

    public void RequestMoveTabToNewWindow(TerminalTabViewModel tab)
    {
        if (!Tabs.Contains(tab)) return;
        if (tab.IsLocked)
        {
            CloseBlocked?.Invoke(tab);
            return;
        }
        var state = CaptureTabState(tab);
        CloseTab(tab);
        MoveTabToNewWindowRequested?.Invoke(state);
    }

    public void SetTabColor(TerminalTabViewModel tab, string? colorTag)
    {
        if (!Tabs.Contains(tab)) return;
        tab.ColorTag = string.IsNullOrWhiteSpace(colorTag) ? null : colorTag.Trim().ToLowerInvariant();
        SessionStateChanged?.Invoke();
    }

    public void SetTabLocked(TerminalTabViewModel tab, bool locked)
    {
        if (!Tabs.Contains(tab)) return;
        tab.IsLocked = locked;
        SessionStateChanged?.Invoke();
    }

    public void MoveTabTo(TerminalTabViewModel tab, int targetIndex)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        var destination = Math.Clamp(targetIndex, 0, Tabs.Count - 1);
        if (destination == index) return;
        Tabs.Move(index, destination);
        RefreshTabIndices();
        OnPropertyChanged(nameof(Subtitle));
        SessionStateChanged?.Invoke();
    }

    public int CloseOtherTabs(TerminalTabViewModel keep)
    {
        if (!Tabs.Contains(keep)) return 0;
        var closed = 0;
        foreach (var tab in Tabs.Where(candidate => !ReferenceEquals(candidate, keep)).ToList())
        {
            if (tab.IsLocked) continue;
            CloseTab(tab);
            closed++;
        }
        SelectedTab = keep;
        return closed;
    }

    public int CloseTabsToRight(TerminalTabViewModel from)
    {
        var index = Tabs.IndexOf(from);
        if (index < 0) return 0;
        var closed = 0;
        foreach (var tab in Tabs.Skip(index + 1).ToList())
        {
            if (tab.IsLocked) continue;
            CloseTab(tab);
            closed++;
        }
        return closed;
    }

    public SshTerminalViewModel AddSshTab(Host host, SshConnectOptions options, string? loginPassword = null)
    {
        var session = new SshTerminalViewModel(host, options, Preferences, loginPassword);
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
    public event Action<TerminalTabViewModel>? CloseBlocked;

    public void RequestCloseTab(TerminalTabViewModel tab)
    {
        if (!Tabs.Contains(tab)) return;
        if (tab.IsLocked)
        {
            CloseBlocked?.Invoke(tab);
            return;
        }
        var hasConnectedSsh = tab.Panes.Any(pane => pane.Sessions.Any(session => session.NeedsCloseConfirmation));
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
        var closedSessions = tab.Panes.SelectMany(pane => pane.Sessions).ToList();
        foreach (var closed in closedSessions) _broadcastTargets.Remove(closed);
        NotifyBroadcastTargetsChanged();
        tab.CloseAll();
        foreach (var session in closedSessions) SessionClosed?.Invoke(session);
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
    }

    public bool ValidateNoEmptyPanes(TerminalTabViewModel tab) =>
        tab.Panes.Count > 0 && tab.ActivePane is not null && tab.Panes.Contains(tab.ActivePane);

    public void ClosePane(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (!Tabs.Contains(tab)) return;
        if (!ValidateNoEmptyPanes(tab))
        {
            Tabs.Remove(tab);
            if (ReferenceEquals(SelectedTab, tab)) SelectedTab = Tabs.FirstOrDefault();
            return;
        }
        if (tab.Panes.Count <= 1)
        {
            RequestCloseTab(tab);
            return;
        }
        var paneSessions = pane.Sessions.ToList();
        foreach (var paneSession in paneSessions) _broadcastTargets.Remove(paneSession);
        NotifyBroadcastTargetsChanged();
        tab.RemovePane(pane);
        tab.RefreshTitle();
        foreach (var paneSession in paneSessions) SessionClosed?.Invoke(paneSession);
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
    }

    public void CloseOtherPanes(TerminalTabViewModel tab, TerminalPaneViewModel keep)
    {
        if (!Tabs.Contains(tab) || !tab.Panes.Contains(keep)) return;
        foreach (var pane in tab.Panes.Where(p => !ReferenceEquals(p, keep)).ToList())
            ClosePane(tab, pane);
        tab.ActivePane = keep;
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
    private void NewLocalTab()
    {
        if (!CanAddTab) { TabLimitReached?.Invoke(); return; }
        AddLocalTab();
    }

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
        PrepareSession(tab, duplicate);
        tab.SplitOrientation = orientation;
        tab.IsMaximized = false;
        tab.AddPane(duplicate, activate: true);
        SessionCreated?.Invoke(duplicate);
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
        if (!CanAddTab) { TabLimitReached?.Invoke(); return; }
        var active = SelectedTab?.ActiveSession;
        if (active?.DuplicateSession() is not { } duplicate) return;
        AddTab(duplicate);
        _ = duplicate.StartAsync();
    }

    public void RenameSelectedTab(string? name)
    {
        if (SelectedSession is not { } session) return;
        session.Rename(name);
        SelectedTab?.RefreshTitle();
        OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
    }

    public void RenamePane(TerminalTabViewModel tab, TerminalPaneViewModel pane, string? name)
    {
        if (!Tabs.Contains(tab) || !tab.Panes.Contains(pane)) return;
        pane.Session.Rename(name);
        pane.RefreshTitle();
        if (ReferenceEquals(tab, SelectedTab)) OnPropertyChanged(nameof(SelectedSession));
        SessionStateChanged?.Invoke();
    }

    public void MoveTab(TerminalTabViewModel tab, int delta)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        var next = Math.Clamp(index + delta, 0, Tabs.Count - 1);
        if (next == index) return;
        Tabs.Move(index, next);
        OnPropertyChanged(nameof(Subtitle));
        SessionStateChanged?.Invoke();
    }

    public void CloseAll()
    {
        foreach (var tab in Tabs) tab.IsActiveTab = false;
        var sessions = Tabs.SelectMany(tab => tab.Panes.SelectMany(pane => pane.Sessions)).ToList();
        foreach (var tab in Tabs.ToList())
        {
            try { tab.CloseAll(); } catch (Exception) { }
        }
        foreach (var session in sessions) SessionClosed?.Invoke(session);
        _broadcastTargets.Clear();
        NotifyBroadcastTargetsChanged();
        Tabs.Clear();
        SelectedTab = null;
        _pendingCloseTab = null;
        IsCloseConfirming = false;
        FilePanel.Detach();
        MonitorPanel.Configure(null, "未选择 SSH 会话", null);
        SessionStateChanged?.Invoke();
    }
}
