using System.Collections.ObjectModel;
using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.Views;
using Attoy.Core.History;
using Attoy.Core.Identities;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Infrastructure.Logging;
using Attoy.Core.Security;
using Attoy.Core.Snippets;
using Attoy.Core.Triggers;
using Attoy.Core.Workspaces;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class NavItem : ObservableObject
{
    public required string Id { get; init; }
    [ObservableProperty] private string _title = string.Empty;
    public required string Glyph { get; init; }
    public bool IsFeatureHidden { get; init; }
    [ObservableProperty] private bool _isVisibleInNav = true;
    [ObservableProperty] private bool _isSelected;
}

public sealed record PaletteItem(string Title, string Subtitle, string Kind, Action Execute);

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly Dictionary<string, PageViewModel> _pages;
    private readonly SettingsPageViewModel _settingsPage;
    private readonly HostsPageViewModel _hostsPage;
    private readonly KnownHostsPageViewModel _knownHostsPage;
    private readonly ForwardManager _forwardManager;
    private readonly ForwardsPageViewModel _forwardsPage;
    private readonly JumpRoutesPageViewModel _jumpRoutesPage;
    private readonly ProxyProfilesPageViewModel _proxyProfilesPage;
    private readonly KeychainPageViewModel _keychainPage;
    private readonly SnippetsPageViewModel _snippetsPage;
    private readonly WorkspacesPageViewModel _workspacesPage;
    private readonly SessionLogsPageViewModel _sessionLogsPage;
    private readonly MonitorPageViewModel _monitorPage;
    private readonly Dictionary<TerminalSessionViewModel, string> _sessionLogIds = [];
    private readonly SshConnectionPlanner _connectionPlanner;
    private readonly TerminalWorkspaceViewModel _terminalWorkspace;
    private readonly IDialogService _dialogs;
    private Window? _window;
    private readonly List<PaletteItem> _allPaletteItems = [];
    private readonly AppLaunchOptions? _launch;
    private readonly ISystemNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly UpdateService _updates;
    private readonly Dictionary<TerminalSessionViewModel, DateTimeOffset> _lastBell = [];
    private readonly Dictionary<string, RemoteProcessesWindow> _processWindows = new(StringComparer.Ordinal);
    private DispatcherTimer? _toastTimer;
    private bool _sessionPersistenceEnabled;
    private bool _restoringSessions;
    private bool _sessionInitialized;
    private readonly bool _ownsSessionState;

    public MainWindowViewModel(AppServices services, AppLaunchOptions? launch = null,
        ISystemNotifier? notifier = null, TimeProvider? time = null, UpdateService? updateService = null,
        bool ownsSessionState = true)
    {
        _services = services;
        _launch = launch;
        _dialogs = new AvaloniaDialogService(() => _window);
        _notifier = notifier ?? new SystemNotifier();
        _time = time ?? TimeProvider.System;
        _updates = updateService ?? new UpdateService();
        _ownsSessionState = ownsSessionState;
        DataDirectory = services.DataDirectory;
        NavItems =
        [
            new NavItem { Id = "hosts", Title = "主机", Glyph = "🖥" },
            new NavItem { Id = "terminal", Title = "终端", Glyph = ">_" },
            new NavItem { Id = "workspaces", Title = "工作区", Glyph = "🗂" },
            new NavItem { Id = "monitor", Title = "监控台", Glyph = "📈" },
            new NavItem { Id = "session-logs", Title = "会话日志", Glyph = "🧾" },
            new NavItem { Id = "keychain", Title = "密钥链", Glyph = "🔑" },
            new NavItem { Id = "proxies", Title = "跳板路由", Glyph = "🧭" },
            new NavItem { Id = "proxy-profiles", Title = "代理配置", Glyph = "🌐" },
            new NavItem { Id = "forwards", Title = "端口转发", Glyph = "🔀" },
            new NavItem { Id = "known-hosts", Title = "已知主机", Glyph = "🛡" },
            new NavItem { Id = "snippets", Title = "快捷命令", Glyph = "⚡" },
            new NavItem { Id = "notes", Title = "笔记", Glyph = "📝", IsFeatureHidden = true, IsVisibleInNav = false },
            new NavItem { Id = "settings", Title = "设置", Glyph = "⚙" },
        ];

        _hostsPage = new HostsPageViewModel(services.Hosts, services.JumpRoutes, services.ProxyProfiles, services.Vault, services.Imports, services.SshConfigSync);
        _hostsPage.ConnectRequested += host => _ = ConnectToHostAsync(host);
        _settingsPage = new SettingsPageViewModel(services.Settings, ApplyTheme, services.Vault, services.Lock, services.Highlights, services.Triggers, services.Identities, services.AutofillRules, services.AiProviders, services.AiClient) { DataDirectory = services.DataDirectory };
        _settingsPage.VaultUnlockRequested += () => _ = UnlockVaultAsync();
        _settingsPage.VaultSetPasswordRequested += () => _ = SetVaultMasterPasswordAsync(change: false);
        _settingsPage.VaultChangePasswordRequested += () => _ = SetVaultMasterPasswordAsync(change: true);
        _settingsPage.VaultRemovePasswordRequested += () => _ = RemoveVaultMasterPasswordAsync();
        _settingsPage.TerminalSchemeChanged += ApplyTerminalScheme;
        _settingsPage.TerminalPreferencesChanged += ApplyTerminalPreferences;
        _settingsPage.SettingsResetAll += () =>
        {
            ApplyTerminalPreferences();
            ApplySavedTheme();
            _settingsPage.RefreshAppLockState();
            ApplySftpSettings();
            ApplyWorkspaceTabSettings();
            ApplyLanguage();
            ApplyToastPosition();
            IntegrationSettingsChanged?.Invoke();
        };
        _settingsPage.UpdateCheckRequested += () => _ = CheckForUpdatesAsync(silent: false);
        _settingsPage.ExportDiagnosticsRequested += ExportDiagnostics;
        _settingsPage.ClearCommandHistoryRequested += ClearCommandHistory;
        _settingsPage.ClearSessionLogsRequested += ClearSessionLogs;
        _settingsPage.ClearFinishedTransfersRequested += ClearFinishedTransfers;
        _settingsPage.SftpSettingsChanged += ApplySftpSettings;
        _settingsPage.HighlightRulesChanged += ApplyHighlightRules;
        _settingsPage.TriggerRulesChanged += ApplyTriggerRules;
        _settingsPage.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SettingsPageViewModel.TrayEnabled)
                or nameof(SettingsPageViewModel.CloseToTray)
                or nameof(SettingsPageViewModel.GlobalHotkey))
                IntegrationSettingsChanged?.Invoke();
            if (args.PropertyName is nameof(SettingsPageViewModel.SelectedToastPosition))
                ApplyToastPosition();
        };
        _settingsPage.AppLockSetRequested += () => _ = SetAppLockAsync();
        _settingsPage.AppLockClearRequested += () => _ = ClearAppLockAsync();
        _settingsPage.LockAppRequested += LockApp;
        _knownHostsPage = new KnownHostsPageViewModel(new KnownHostsStore(Path.Combine(services.DataDirectory, "known_hosts")));
        _forwardManager = new ForwardManager();
        _forwardsPage = new ForwardsPageViewModel(services.Forwards, services.Hosts, _forwardManager);
        _forwardsPage.StartRequested += rule => _ = StartForwardAsync(rule);
        _forwardsPage.StopRequested += rule => _forwardManager.Stop(rule.Id);
        _jumpRoutesPage = new JumpRoutesPageViewModel(services.JumpRoutes, services.Hosts);
        _proxyProfilesPage = new ProxyProfilesPageViewModel(services.ProxyProfiles, services.Vault, services.Settings);
        _keychainPage = new KeychainPageViewModel(services.Keychain, services.Vault);
        _keychainPage.DeployRequested += item => _ = DeployKeyToActiveSessionAsync(item);
        _snippetsPage = new SnippetsPageViewModel(services.Snippets);
        _snippetsPage.SendRequested += snippet => _ = SendSnippetAsync(snippet);
        _workspacesPage = new WorkspacesPageViewModel(services.Workspaces, services.Hosts);
        _workspacesPage.OpenRequested += template => _ = OpenWorkspaceTemplateAsync(template);
        _sessionLogsPage = new SessionLogsPageViewModel(services.SessionLogs);
        _connectionPlanner = new SshConnectionPlanner(services, VerifyHostKeyAsync, PromptAsync, BatchPromptAsync);
        _isAppLocked = services.Lock.IsLocked;
        _terminalWorkspace = new TerminalWorkspaceViewModel(launch)
        {
            Preferences = TerminalPreferences.FromSettings(services.Settings),
            Highlighter = HighlightRuleService.Create(services.Highlights.List()),
            TriggerEngine = TriggerRuleService.Create(services.Triggers.List()),
        };
        try { _terminalWorkspace.FilePanel.PanelWidth = Math.Clamp(services.Settings.GetInt("sftp_panel_width"), 260, 900); }
        catch (Exception) { }
        _terminalWorkspace.FilePanel.PanelWidthChanged += width =>
        {
            try { services.Settings.Set("sftp_panel_width", (int)Math.Round(width)); }
            catch (Exception) { }
        };
        _terminalWorkspace.FilePanel.ConflictPolicyChanged += value =>
        {
            try { services.Settings.Set("sftp_conflict_policy", value); }
            catch (Exception) { }
        };
        ApplySftpSettings();
        _terminalWorkspace.SessionClosed += session =>
        {
            if (session is SshTerminalViewModel ssh) _forwardManager.StopForSession(ssh.Session);
            CloseRemoteProcessesForSession(session.SessionKey);
            EndSessionLog(session);
        };
        _terminalWorkspace.SessionCreated += AttachSshSessionEvents;
        _terminalWorkspace.SessionCreated += AttachSessionLogEvents;
        _terminalWorkspace.SessionCreated += session => session.TriggerFired += firing => OnTriggerFired(session, firing);
        _terminalWorkspace.SessionCreated += session => session.PasswordPromptDetected += prompt => _ = OnPasswordPromptDetectedAsync(session, prompt);
        _terminalWorkspace.BroadcastTargetsRequested += () => _ = ChooseBroadcastTargetsAsync();
        _terminalWorkspace.SessionCreated += session => session.UserFontSizeChanged += ApplyUserFontSize;
        _terminalWorkspace.OpenDualPaneRequested += OpenFileDualPane;
        _terminalWorkspace.ProcessManagerRequested += OpenRemoteProcesses;
        _terminalWorkspace.NewTabPickerRequested += () => _ = ShowNewTabPickerAsync();
        _terminalWorkspace.BellRequested += OnBellRequested;
        _terminalWorkspace.CloseBlocked += tab =>
            ShowToast("标签已锁定", $"标签「{tab.TabTitle}」已锁定，请先解锁再关闭。");
        _terminalWorkspace.TabLimitReached += () =>
            ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签，可在设置中调整。");
        _terminalWorkspace.MoveTabToNewWindowRequested += state => MoveTabToNewWindowRequested?.Invoke(state);
        _settingsPage.WorkspaceSettingsChanged += ApplyWorkspaceTabSettings;
        _settingsPage.LanguageChanged += ApplyLanguage;
        _settingsPage.LocalOnlyModeChanged += ApplyNavigationPreferences;
        ApplyWorkspaceTabSettings();
        _terminalWorkspace.SessionStateChanged += OnWorkspaceSessionStateChanged;
        _monitorPage = new MonitorPageViewModel(() => _terminalWorkspace.AllSessions);
        _pages = new Dictionary<string, PageViewModel>
        {
            ["hosts"] = _hostsPage,
            ["terminal"] = _terminalWorkspace,
            ["settings"] = _settingsPage,
            ["workspaces"] = _workspacesPage,
            ["monitor"] = _monitorPage,
            ["session-logs"] = _sessionLogsPage,
            ["keychain"] = _keychainPage,
            ["proxies"] = _jumpRoutesPage,
            ["proxy-profiles"] = _proxyProfilesPage,
            ["forwards"] = _forwardsPage,
            ["known-hosts"] = _knownHostsPage,
            ["snippets"] = _snippetsPage,
            ["notes"] = new PlaceholderPageViewModel("笔记", "Markdown 笔记库。"),
        };
        _currentPage = _hostsPage;
        _currentPageTitle = _hostsPage.Title;
        _currentPageSubtitle = _hostsPage.Subtitle;
        if (Application.Current is { } themeApp)
            themeApp.ActualThemeVariantChanged += OnActualThemeVariantChanged;
        ApplySavedTheme();
        ApplyToastPosition();
        ApplyNavigationPreferences();
        Select("hosts");
        var startPage = Environment.GetEnvironmentVariable("ATTOY_START_PAGE");
        if (startPage == "local-terminal") startPage = "terminal";
        if (!string.IsNullOrWhiteSpace(launch?.StartPage)) startPage = launch.StartPage;
        if (!string.IsNullOrWhiteSpace(startPage) && NavItems.Any(item => item.Id == startPage))
            Select(startPage);
        if (launch is { QuickConnect: not null } && NavItems.Any(item => item.Id == "hosts"))
            Select("hosts");
        else if (launch is { Directory: not null } || launch is { LocalShell: not null } || launch is { Command: not null })
        {
            if (NavItems.Any(item => item.Id == "terminal"))
                Select("terminal");
        }
        ApplyLanguage();
        RegisterCommands();
        _settingsPage.ConfigureShortcuts(Commands, new CommandShortcutStore(services.Store));
        _settingsPage.ConfigureSidebar(NavItems, ApplyNavigationPreferences);
    }

    public string AppTitle => "Attoy";
    public CommandRegistry Commands { get; } = new();
    public TerminalWorkspaceViewModel Workspace => _terminalWorkspace;
    public ForwardManager Forwards => _forwardManager;
    public string Version => AppVersion.Value;
    public string DataDirectory { get; }
    public ObservableCollection<NavItem> NavItems { get; }
    [ObservableProperty] private PageViewModel _currentPage;
    [ObservableProperty] private string _currentPageTitle = "主机";
    [ObservableProperty] private string _currentPageSubtitle = string.Empty;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _isDarkTheme;
    [ObservableProperty] private bool _isCommandPaletteOpen;
    [ObservableProperty] private string _commandPaletteQuery = string.Empty;
    [ObservableProperty] private PaletteItem? _selectedPaletteItem;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusVisible;
    [ObservableProperty] private bool _isAppLocked;
    [ObservableProperty] private string _appLockError = string.Empty;
    [ObservableProperty] private string _toastTitle = string.Empty;
    [ObservableProperty] private string _toastText = string.Empty;
    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private Avalonia.Layout.HorizontalAlignment _toastHorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
    [ObservableProperty] private Avalonia.Layout.VerticalAlignment _toastVerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
    [ObservableProperty] private Avalonia.Thickness _toastMargin = new(0, 92, 24, 0);
    public string LastNotificationText { get; private set; } = string.Empty;
    public ObservableCollection<PaletteItem> FilteredPaletteItems { get; } = [];

    public IEnumerable<NavItem> FilteredNavItems
    {
        get
        {
            var visible = NavItems.Where(item => item.IsVisibleInNav);
            return string.IsNullOrWhiteSpace(SearchQuery)
                ? visible
                : visible.Where(item =>
                    item.Title.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ||
                    item.Id.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase));
        }
    }

    partial void OnSearchQueryChanged(string value) => OnPropertyChanged(nameof(FilteredNavItems));

    public event Action? IntegrationSettingsChanged;

    public void AttachWindow(Window window)
    {
        _window = window;
        if (!_sessionInitialized)
        {
            _sessionInitialized = true;
            _ = InitializeSessionsAndLaunchAsync();
        }
        else if (_launch?.QuickConnect is { } quick)
        {
            _ = ConnectToHostAsync(quick);
        }
    }

    private async Task InitializeSessionsAndLaunchAsync()
    {
        if (_ownsSessionState)
        {
            var restoreEnabled = ReadSettingBool("session_restore", true);
            var saved = restoreEnabled ? _services.SessionState.Load() : null;
            if (saved is { Tabs.Count: > 0 })
            {
                var hasExplicitLocalLaunch = _launch?.Directory is not null ||
                    _launch?.LocalShell is not null || _launch?.Command is not null;
                _restoringSessions = true;
                try
                {
                    if (!hasExplicitLocalLaunch && _terminalWorkspace.Tabs.Count > 0)
                        _terminalWorkspace.CloseAll();
                    await ApplySessionStateAsync(saved);
                }
                finally
                {
                    _restoringSessions = false;
                }
            }
            _sessionPersistenceEnabled = true;
            PersistSessionState();
        }
        if (_launch?.QuickConnect is { } quick)
            await ConnectToHostAsync(quick);
        if (ReadSettingBool("update_auto_check", true) &&
            Environment.GetEnvironmentVariable("ATTOY_DISABLE_UPDATE_CHECK") != "1")
            _ = CheckForUpdatesAsync(silent: true);
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(bool silent)
    {
        var channel = "stable";
        try { channel = _services.Settings.GetString("update_channel"); }
        catch (Exception) { }
        var result = await _updates.CheckAsync(channel);
        _settingsPage.SetUpdateStatus(result.Message);
        if (result.HasUpdate && result.Latest is { } latest)
        {
            ShowToast("发现新版本", $"{latest.Tag} 已发布（当前 {Version}）。");
            if (!silent) LastNotificationText = result.Message;
        }
        else if (!silent)
        {
            ShowStatus(result.Message);
        }
        return result;
    }

    /// <summary>Restores a saved workspace using the real session factory (or an injected test factory).</summary>
    public async Task<int> ApplySessionStateAsync(
        SessionState state,
        Func<SessionPaneState, TerminalSessionViewModel?>? factory = null)
    {
        var restored = 0;
        foreach (var tabState in state.Tabs)
        {
            if (tabState.Panes.Count == 0) continue;
            var sessions = new List<TerminalSessionViewModel>();
            foreach (var pane in tabState.Panes)
            {
                var session = (factory ?? CreateRestoredSession)(pane);
                if (session is null) continue;
                if (!string.IsNullOrWhiteSpace(pane.Title)) session.Rename(pane.Title);
                sessions.Add(session);
            }
            if (sessions.Count == 0) continue;
            var orientation = string.Equals(tabState.SplitOrientation, nameof(SplitOrientation.Rows), StringComparison.OrdinalIgnoreCase)
                ? SplitOrientation.Rows
                : SplitOrientation.Columns;
            var activeIndex = Math.Clamp(tabState.ActivePaneIndex, 0, sessions.Count - 1);
            _terminalWorkspace.RestoreTab(sessions, activeIndex, orientation, tabState.IsMaximized,
                tabState.ColorTag, tabState.IsLocked, select: false, tabState.ColumnRatio, tabState.RowRatio);
            foreach (var session in sessions)
                _ = session.StartAsync();
            restored++;
        }
        var selected = state.SelectedIndex >= 0 && state.SelectedIndex < _terminalWorkspace.Tabs.Count
            ? _terminalWorkspace.Tabs[state.SelectedIndex]
            : _terminalWorkspace.Tabs.LastOrDefault();
        if (selected is not null) _terminalWorkspace.SelectedTab = selected;
        OnPropertyChanged(nameof(Workspace));
        return restored;
    }

    private TerminalSessionViewModel? CreateRestoredSession(SessionPaneState pane)
    {
        if (pane.Kind == "local")
        {
            var launch = new AppLaunchOptions
            {
                Directory = pane.Directory,
                LocalShell = pane.ShellId,
            };
            return new LocalTerminalViewModel(_terminalWorkspace.Preferences, launch);
        }
        if (pane.Kind == "ssh" && !string.IsNullOrWhiteSpace(pane.HostId))
        {
            var host = _services.Hosts.Get(pane.HostId);
            if (host is null || host.Protocol != HostProtocol.Ssh) return null;
            try
            {
                HostCredentialSecret? secret = null;
                var vault = _services.Vault;
                if (vault is { IsUnlocked: true })
                {
                    try
                    {
                        secret = HostCredentialSecret.TryParse(vault.GetSecret(HostCredentialSecret.VaultName(host.Id)));
                        if (secret is null && !string.IsNullOrWhiteSpace(host.CredentialId))
                            secret = HostCredentialSecret.TryParse(vault.GetSecret(host.CredentialId));
                    }
                    catch (Attoy.Security.VaultException) { }
                    catch (Exception) { }
                }
                var credentials = SshConnectionPlanner.BuildCredentials(host, secret);
                var planner = new SshConnectionPlanner(_services, VerifyHostKeyAsync, prompt: null, batch: null);
                var options = planner.Plan(host, credentials);
                var loginPassword = TryGetLoginPassword(host, vault);
                return new SshTerminalViewModel(host, options, _terminalWorkspace.Preferences, loginPassword);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
            {
                return null;
            }
        }
        return null;
    }

    private void ApplyTriggerRules()
    {
        try
        {
            _terminalWorkspace.TriggerEngine = TriggerRuleService.Create(_services.Triggers.List());
        }
        catch (Exception ex)
        {
            AppLog.RecordException("trigger", ex);
        }
    }

    private void OnTriggerFired(TerminalSessionViewModel session, TriggerFiring firing)
    {
        var action = firing.Action;
        var rule = firing.Rule;
        switch (action.Kind)
        {
            case TriggerActionKind.SendText:
                var payload = firing.Text + (action.AppendEnter ? "\r" : string.Empty);
                _ = session.SendInputAsync(Encoding.UTF8.GetBytes(payload));
                break;
            case TriggerActionKind.Notify:
            case TriggerActionKind.Alert:
                var body = $"{rule.Name}：{firing.Text}";
                LastNotificationText = body;
                if (action.Kind == TriggerActionKind.Alert)
                    ShowToast("输出触发器 · " + rule.Name, firing.Text);
                else
                    ShowToast("输出提醒 · " + rule.Name, firing.Text);
                if (ReadSettingBool("notifications_enabled", true))
                    _notifier.Notify("Attoy · 输出触发器", body);
                break;
            case TriggerActionKind.RingBell:
                ShowToast("输出触发器 · " + rule.Name, string.IsNullOrEmpty(firing.Text) ? "响铃" : firing.Text);
                break;
            case TriggerActionKind.SetTitle:
                session.Rename(firing.Text);
                foreach (var tab in _terminalWorkspace.Tabs)
                    if (tab.Panes.Any(p => ReferenceEquals(p.Session, session))) tab.RefreshTitle();
                break;
        }
        AppLog.Info("trigger", $"{rule.Name} -> {action.Kind}");
    }

    private void ApplyHighlightRules()
    {
        try
        {
            _terminalWorkspace.Highlighter = HighlightRuleService.Create(_services.Highlights.List());
        }
        catch (Exception ex)
        {
            AppLog.RecordException("highlight", ex);
        }
    }

    private void ApplyNavigationPreferences()
    {
        var localOnly = ReadSettingBool("local_only_mode", false);
        var hidden = ReadSettingStringList("nav_hidden_pages");
        var order = ReadSettingStringList("nav_order");
        if (order.Count > 0)
        {
            var ordered = order.Select(id => NavItems.FirstOrDefault(item => item.Id == id))
                .Where(item => item is not null).Select(item => item!).ToList();
            ordered.AddRange(NavItems.Where(item => !order.Contains(item.Id)));
            for (var i = 0; i < ordered.Count; i++)
            {
                var current = NavItems.IndexOf(ordered[i]);
                if (current != i) NavItems.Move(current, i);
            }
        }
        foreach (var item in NavItems)
        {
            var hideAllowed = item.Id is not ("hosts" or "settings");
            var visible = !item.IsFeatureHidden && !(hideAllowed && hidden.Contains(item.Id)) &&
                          (!localOnly || item.Id is "terminal" or "settings");
            item.IsVisibleInNav = visible;
        }
        OnPropertyChanged(nameof(FilteredNavItems));
        if (NavItems.FirstOrDefault(item => item.IsSelected) is { IsVisibleInNav: false })
            Select("terminal");
    }

    private List<string> ReadSettingStringList(string key)
    {
        try { return _services.Settings.Get<List<string>>(key) ?? []; }
        catch (Exception) { return []; }
    }

    private void ApplyToastPosition()
    {
        var position = "top-right";
        try { position = _services.Settings.GetString("toast_position"); } catch (Exception) { }
        (ToastHorizontalAlignment, ToastVerticalAlignment, ToastMargin) = position switch
        {
            "top-left" => (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top, new Avalonia.Thickness(24, 92, 0, 0)),
            "top-center" => (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Top, new Avalonia.Thickness(0, 92, 0, 0)),
            "bottom-left" => (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Bottom, new Avalonia.Thickness(24, 0, 0, 32)),
            "bottom-center" => (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Bottom, new Avalonia.Thickness(0, 0, 0, 32)),
            "bottom-right" => (Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Bottom, new Avalonia.Thickness(0, 0, 24, 32)),
            _ => (Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Top, new Avalonia.Thickness(0, 92, 24, 0)),
        };
    }

    private void ApplySftpSettings()
    {
        try
        {
            _terminalWorkspace.FilePanel.PanelWidth = Math.Clamp(_services.Settings.GetInt("sftp_panel_width"), 260, 900);
            _terminalWorkspace.FilePanel.FollowTerminalDirectory = _services.Settings.GetBool("sftp_terminal_follow");
            _terminalWorkspace.FilePanel.TerminalFollowsFilePanel = _services.Settings.GetBool("terminal_follow_file_panel");
            _terminalWorkspace.FilePanel.DownloadArchiveByServerDate = _services.Settings.GetBool("sftp_download_archive");
            _terminalWorkspace.FilePanel.TransferQueue.Parallelism = Math.Clamp(_services.Settings.GetInt("sftp_parallel"), 1, 4);
            _terminalWorkspace.FilePanel.ApplyConflictPolicy(_services.Settings.GetString("sftp_conflict_policy"));
        }
        catch (Exception) { }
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

    [RelayCommand]
    private void Select(string id)
    {
        if (id == "local-terminal") id = "terminal";
        if (NavItems.FirstOrDefault(item => item.Id == id) is not { } selected) return;
        foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, selected);
        if (id == "terminal" && _terminalWorkspace.Tabs.Count == 0)
            _terminalWorkspace.AddLocalTab();
        if (id == "known-hosts")
            _knownHostsPage.RefreshCommand.Execute(null);
        if (id == "session-logs")
            _sessionLogsPage.Refresh();
        if (id == "monitor")
            _monitorPage.ReloadTargets();
        CurrentPage = _pages[id];
        CurrentPageTitle = Localization.PageTitle(ReadLanguage(), id, CurrentPage.Title);
        CurrentPageSubtitle = CurrentPage.Subtitle;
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

    private void OpenFileDualPane()
    {
        if (_window is null) return;
        var window = new FileDualPaneWindow { DataContext = new FileDualPaneViewModel(_terminalWorkspace.FilePanel) };
        window.Show(_window);
    }

    private async Task DeployKeyToActiveSessionAsync(KeychainEntryItem item)
    {
        var ssh = _terminalWorkspace.SelectedSession as SshTerminalViewModel;
        if (ssh is not { IsConnected: true })
        {
            ShowToast("部署公钥", "请先切换到已连接的 SSH 会话标签，再部署 authorized_keys。");
            return;
        }
        try
        {
            var sftp = await ssh.GetSftpAsync();
            var count = await AuthorizedKeysDeployer.AppendAsync(sftp, item.PublicKey);
            _keychainPage.StatusMessage = $"已部署公钥到 {ssh.Subtitle} 的 ~/.ssh/authorized_keys（共 {count} 行）。";
            ShowToast("部署公钥成功", $"已写入 {ssh.Subtitle} 的 authorized_keys。");
        }
        catch (Exception ex)
        {
            _keychainPage.ErrorMessage = "部署公钥失败：" + ex.Message;
        }
    }

    private async Task StartForwardAsync(Attoy.Core.Forwards.ForwardRule rule)
    {
        var session = FindConnectedSsh(rule.HostId);
        if (session is null)
        {
            _forwardManager.MarkWaiting(rule.Id, "等待 SSH 连接（请先连接所属主机）");
            return;
        }
        await _forwardManager.StartAsync(rule, session.Session);
    }

    private SshTerminalViewModel? FindConnectedSsh(string hostId)
    {
        if (_terminalWorkspace.SelectedTab is { } selected)
        {
            var active = selected.Panes.Select(pane => pane.Session).OfType<SshTerminalViewModel>()
                .FirstOrDefault(ssh => ssh.HostId == hostId && ssh.IsConnected);
            if (active is not null) return active;
        }
        return _terminalWorkspace.Tabs
            .SelectMany(tab => tab.Panes.Select(pane => pane.Session))
            .OfType<SshTerminalViewModel>()
            .FirstOrDefault(ssh => ssh.HostId == hostId && ssh.IsConnected);
    }

    private static string? TryGetLoginPassword(Host host, Attoy.Security.VaultStore? vault)
    {
        if (vault is not { IsUnlocked: true } || string.IsNullOrWhiteSpace(host.LoginCredentialId)) return null;
        try
        {
            var secret = HostCredentialSecret.TryParse(vault.GetSecret(host.LoginCredentialId));
            return secret?.Password ?? secret?.Passphrase;
        }
        catch (Exception) { return null; }
    }

    private async Task SetAppLockAsync()
    {
        var window = _window;
        if (window is null) return;
        var hasPassword = _services.Lock.HasPassword;
        string? error = null;
        while (true)
        {
            var mode = hasPassword ? VaultPasswordDialogMode.Change : VaultPasswordDialogMode.Set;
            var dialog = new VaultPasswordDialog(mode, error, "应用锁");
            var result = await dialog.ShowDialog<VaultPasswordSubmission?>(window);
            if (result is null) return;
            try
            {
                if (hasPassword)
                {
                    if (!_services.Lock.ChangePassword(result.CurrentPassword ?? string.Empty, result.NewPassword!))
                    {
                        error = "当前应用锁密码不正确，请重试。";
                        continue;
                    }
                }
                else
                {
                    _services.Lock.SetPassword(result.NewPassword!);
                }
                _settingsPage.RefreshAppLockState();
                _settingsPage.StatusMessage = hasPassword ? "应用锁密码已修改。" : "应用锁密码已设置。";
                return;
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
            }
        }
    }

    private async Task ClearAppLockAsync()
    {
        if (_window is null || !_services.Lock.HasPassword) return;
        if (!await _dialogs.ConfirmAsync("移除应用锁", "确认移除应用锁密码？移除后启动与锁定时不再要求输入密码。", "移除", "取消")) return;
        _services.Lock.ClearPassword();
        IsAppLocked = false;
        _settingsPage.RefreshAppLockState();
        _settingsPage.StatusMessage = "应用锁已移除。";
    }

    public void LockApp()
    {
        if (!_services.Lock.HasPassword) return;
        _services.Lock.Lock();
        IsAppLocked = _services.Lock.IsLocked;
        AppLockError = string.Empty;
        _settingsPage.RefreshAppLockState();
    }

    public void LockAppShortcut() => LockApp();

    public void OpenAiAudit()
    {
        if (_window is null) return;
        var log = new AiAuditLog(Path.Combine(_services.DataDirectory, "ai-audit.jsonl"));
        var window = new AiAuditWindow(log);
        window.Show(_window);
    }

    public void OpenAiAssistant()
    {
        if (_window is null) return;
        var toolHost = new AiToolHost(
            _services,
            () => _terminalWorkspace.SelectedSession is SshTerminalViewModel { IsConnected: true } ssh
                ? new SshRemoteCommandExecutor(ssh.Session)
                : null,
            () => _terminalWorkspace.SelectedSession is SshTerminalViewModel ssh
                ? $"{ssh.HostLabel} · {ssh.Subtitle}"
                : "无活动 SSH 会话",
            () => _terminalWorkspace.SelectedSession is SshTerminalViewModel { IsConnected: true } ssh
                ? new SshRemoteCommandRunner(ssh.Session)
                : null,
            async cancellationToken => _terminalWorkspace.SelectedSession is SshTerminalViewModel { IsConnected: true } ssh
                ? await ssh.GetFileBackendAsync(cancellationToken)
                : null);
        var tools = new AiToolCatalog(
        [
            new TerminalExecTool(),
            new TerminalStartTool(),
            new TerminalPollTool(),
            new TerminalStopTool(),
            new HostQueryTool(),
            new HostEditTool(),
            new SettingsSearchTool(),
            new SettingsSetTool(),
            new ForwardListTool(),
            new SftpListTool(),
            new SftpReadTool(),
            new SftpWriteTool(),
            new SftpDeleteTool(),
        ]);
        var audit = new AiAuditLog(Path.Combine(_services.DataDirectory, "ai-audit.jsonl"));
        AiAssistantWindow? window = null;
        var prompt = new AvaloniaAiApprovalPrompt(() => window);
        var runner = new AiAgentRunner(_services.AiClient, tools, new AiApprovalGate(prompt), toolHost, audit);
        window = new AiAssistantWindow
        {
            DataContext = new AiAssistantViewModel(_services.AiProviders, _services.Vault, _services.AiClient,
                () => _terminalWorkspace.SelectedSession?.Engine.GetScreenText(), runner, _services.Settings),
        };
        window.Closed += (_, _) => toolHost.Dispose();
        window.Show(_window);
    }

    public void ClearCommandHistory()
    {
        try
        {
            _services.CommandHistory.Clear();
            _settingsPage.StatusMessage = "已清除本地命令历史（不同步/备份文件不受影响）。";
            ShowStatus(_settingsPage.StatusMessage);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("privacy", ex);
            _settingsPage.StatusMessage = "清除命令历史失败：" + ex.Message;
        }
    }

    public void ClearSessionLogs()
    {
        try
        {
            _services.SessionLogs.Clear();
            _sessionLogsPage.Refresh();
            _settingsPage.StatusMessage = "已清空本机会话日志与输入时间线。";
            ShowStatus(_settingsPage.StatusMessage);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("privacy", ex);
            _settingsPage.StatusMessage = "清空会话日志失败：" + ex.Message;
        }
    }

    public void ClearFinishedTransfers()
    {
        try
        {
            _terminalWorkspace.FilePanel.TransferQueue.ClearFinished();
            _settingsPage.StatusMessage = "已清理已结束的传输记录（不会删除已传输的文件）。";
            ShowStatus(_settingsPage.StatusMessage);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("privacy", ex);
            _settingsPage.StatusMessage = "清理传输记录失败：" + ex.Message;
        }
    }

    public void ExportDiagnostics()
    {
        try
        {
            var path = DiagnosticsService.WriteReport(_services);
            _settingsPage.StatusMessage = $"诊断包已导出：{path}";
            ShowStatus($"诊断包已导出：{path}");
        }
        catch (Exception ex)
        {
            AppLog.RecordException("diagnostics", ex);
            _settingsPage.StatusMessage = "导出诊断包失败：" + ex.Message;
        }
    }

    public bool TryUnlockApp(string password)
    {
        if (_services.Lock.Unlock(password))
        {
            IsAppLocked = false;
            AppLockError = string.Empty;
            _settingsPage.RefreshAppLockState();
            return true;
        }
        AppLockError = "应用锁密码不正确，请重试。";
        return false;
    }

    public event Action? NewWindowRequested;
    public event Action<SessionTabState>? MoveTabToNewWindowRequested;
    public event Action? ExitRequested;

    public void RequestNewWindow() => NewWindowRequested?.Invoke();
    public bool HasExitHandler => ExitRequested is not null;
    public void RequestExit() => ExitRequested?.Invoke();

    private void ApplyWorkspaceTabSettings()
    {
        try
        {
            _terminalWorkspace.ApplyTabSettings(
                _services.Settings.GetInt("max_tabs"),
                _services.Settings.GetBool("tab_hover_switch"),
                _services.Settings.GetString("tab_double_click_action"),
                _services.Settings.GetString("tab_orientation"));
        }
        catch (Exception) { }
    }

    public void ApplyLaunchOptions(AppLaunchOptions options)
    {
        if (options.QuickConnect is { } quick)
        {
            _ = ConnectToHostAsync(quick);
            return;
        }
        if (options.Directory is not null || options.LocalShell is not null || options.Command is not null)
        {
            _terminalWorkspace.AddLocalTabWithOptions(options);
            FocusTerminalWorkspace();
            return;
        }
        if (!string.IsNullOrWhiteSpace(options.StartPage))
            SelectCommand.Execute(options.StartPage);
    }

    public async Task ShowNewTabPickerAsync()
    {
        if (_window is null)
        {
            _terminalWorkspace.AddLocalTab();
            return;
        }
        var shells = Attoy.Protocols.Local.LocalShellDetector.Detect();
        var picker = new NewTabPickerViewModel(_services.Hosts, shells);
        var dialog = new NewTabDialog(picker);
        var selection = await dialog.ShowDialog<NewTabSelection?>(_window);
        if (selection is null) return;
        switch (selection.Kind)
        {
            case "快速连接" when selection.QuickHost is not null:
                await ConnectToHostAsync(selection.QuickHost);
                break;
            case "主机" when selection.Host is not null:
                await ConnectToHostAsync(selection.Host);
                break;
            default:
                if (!_terminalWorkspace.CanAddTab) { ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签，可在设置中调整。"); break; }
                _terminalWorkspace.AddLocalTab(selection.ShellId);
                FocusTerminalWorkspace();
                break;
        }
    }

    public void ToggleBroadcastInput()
    {
        _terminalWorkspace.IsBroadcastInput = !_terminalWorkspace.IsBroadcastInput;
        ShowToast("分屏输入广播", _terminalWorkspace.IsBroadcastInput ? "已开启：输入将发送到当前标签的全部窗格。" : "已关闭输入广播。");
    }

    public void ToggleSelectedTabLocked()
    {
        if (_terminalWorkspace.SelectedTab is not { } tab) return;
        var next = !tab.IsLocked;
        _terminalWorkspace.SetTabLocked(tab, next);
        ShowToast(next ? "标签已锁定" : "标签已解锁", tab.TabTitle);
    }

    public void ToggleSelectedTabBellCleared()
    {
        if (_terminalWorkspace.SelectedTab is { } tab) tab.HasBellAlert = false;
    }

    public void CloseOtherTabs()
    {
        if (_terminalWorkspace.SelectedTab is not { } tab) return;
        var closed = _terminalWorkspace.CloseOtherTabs(tab);
        ShowStatus($"已关闭 {closed} 个其他标签。");
    }

    public void CloseTabsToRight()
    {
        if (_terminalWorkspace.SelectedTab is not { } tab) return;
        var closed = _terminalWorkspace.CloseTabsToRight(tab);
        ShowStatus($"已关闭右侧 {closed} 个标签。");
    }

    public void SetSelectedTabColor(string? color)
    {
        if (_terminalWorkspace.SelectedTab is { } tab) _terminalWorkspace.SetTabColor(tab, color);
    }

    private void OnBellRequested(TerminalSessionViewModel session)
    {
        var now = _time.GetUtcNow();
        if (_lastBell.TryGetValue(session, out var last) && now - last < TimeSpan.FromSeconds(2)) return;
        _lastBell[session] = now;
        var tab = _terminalWorkspace.Tabs.FirstOrDefault(candidate =>
            candidate.Panes.Any(pane => ReferenceEquals(pane.Session, session)));
        var title = tab?.TabTitle ?? "终端";
        if (!ReadSettingBool("bell_notifications", true))
        {
            if (tab is not null) tab.HasBellAlert = false;
            return;
        }
        var body = $"终端「{title}」响铃，等待处理。";
        LastNotificationText = body;
        ShowToast("终端响铃", body);
        if (ReadSettingBool("notifications_enabled", true))
            _notifier.Notify("Attoy · " + title, body);
    }

    public void ShowToast(string title, string message)
    {
        ToastTitle = title;
        ToastText = message;
        IsToastVisible = true;
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess() == false) return;
        _toastTimer?.Stop();
        _toastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick -= OnToastTimerTick;
        _toastTimer.Tick += OnToastTimerTick;
        _toastTimer.Start();
    }

    private void OnToastTimerTick(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        IsToastVisible = false;
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer?.Stop();
        IsToastVisible = false;
    }

    private bool ReadSettingBool(string key, bool fallback)
    {
        try { return _services.Settings.GetBool(key); }
        catch (Exception) { return fallback; }
    }

    public async Task SendSnippetAsync(Snippet snippet)
    {
        var session = _terminalWorkspace.SelectedSession;
        if (session is null)
        {
            ShowToast("快捷命令", "请先打开一个终端标签，再发送快捷命令。");
            return;
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in SnippetTemplate.ExtractVariables(snippet.Command))
        {
            string? value = variable.DefaultValue;
            if (_window is not null)
                value = await _dialogs.PromptTextAsync($"{snippet.Name} · {variable.Name}", variable.DefaultValue);
            if (value is null) return;
            values[variable.Name] = value;
        }
        var resolved = SnippetTemplate.Resolve(snippet.Command, values);
        var payload = resolved.Replace("\r\n", "\r").Replace("\n", "\r");
        if (snippet.SendEnter) payload += "\r";
        try
        {
            await session.SendInputAsync(System.Text.Encoding.UTF8.GetBytes(payload));
            AppLog.Info("snippet", $"sent snippet {snippet.Name}");
            ShowStatus($"已发送快捷命令：{snippet.Name}");
        }
        catch (Exception ex)
        {
            AppLog.RecordException("snippet", ex);
            ShowToast("快捷命令发送失败", ex.Message);
        }
    }

    public async Task OpenWorkspaceTemplateAsync(WorkspaceTemplate template)
    {
        var opened = 0;
        var missing = 0;
        foreach (var terminal in template.Terminals)
        {
            if (terminal.IsLocal)
            {
                if (!_terminalWorkspace.CanAddTab) { ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签。"); break; }
                var options = new AppLaunchOptions
                {
                    LocalShell = terminal.LocalShell,
                    Command = terminal.Command,
                };
                var session = _terminalWorkspace.AddLocalTabWithOptions(options);
                if (!string.IsNullOrWhiteSpace(terminal.Title)) session.Rename(terminal.Title);
                opened++;
                continue;
            }
            var host = _services.Hosts.Get(terminal.HostId ?? string.Empty);
            if (host is null || host.Protocol != HostProtocol.Ssh)
            {
                missing++;
                continue;
            }
            if (!_terminalWorkspace.CanAddTab) { ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签。"); break; }
            var target = host with
            {
                LoginCommand = string.IsNullOrWhiteSpace(terminal.Command) ? host.LoginCommand : terminal.Command,
            };
            await ConnectToHostAsync(target);
            if (!string.IsNullOrWhiteSpace(terminal.Title)) _terminalWorkspace.RenameSelectedTab(terminal.Title);
            opened++;
        }
        if (opened > 0) FocusTerminalWorkspace();
        var text = $"已打开工作区「{template.Name}」：{opened} 个终端";
        if (missing > 0) text += $"，{missing} 个缺失主机已跳过";
        AppLog.Info("workspace", text);
        ShowStatus(text + "。");
    }

    public void ToggleOutputLogging()
    {
        var session = _terminalWorkspace.SelectedSession;
        if (session is null) { ShowToast("输出日志", "请先打开一个终端标签。"); return; }
        if (session.IsOutputLogging)
        {
            var previous = session.OutputLogPath;
            session.StopOutputLogging();
            AppLog.Info("output-log", $"stopped {previous}");
            ShowStatus("已停止终端输出日志：" + previous);
            return;
        }
        try
        {
            var dir = Path.Combine(_services.DataDirectory, "logs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"terminal-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            session.StartOutputLogging(path);
            AppLog.Info("output-log", $"started {path}");
            ShowStatus("正在记录终端输出日志：" + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast("输出日志启动失败", ex.Message);
        }
    }

    public IReadOnlyList<AutofillCandidate> ResolveAutofillCandidates(TerminalSessionViewModel session, string promptText)
    {
        var candidates = new List<AutofillCandidate>();
        var input = new AutofillMatchInput(promptText, session.HostLabelForAutofill, session.HostGroupForAutofill, session.HostUserForAutofill);
        var rules = _services.AutofillRules.List();
        var matched = AutofillEngine.MatchRules(rules, input);
        var vault = _services.Vault;
        var identityList = _services.Identities.List();
        string? ResolveIdentityValue(Identity? identity, AutofillActionKind action, out string? label)
        {
            label = null;
            if (identity is null || vault is null || !vault.IsUnlocked) return null;
            var secret = IdentitySecret.TryParse(vault.GetSecret(identity.VaultName));
            if (secret is null) return null;
            if (action == AutofillActionKind.Totp)
            {
                if (string.IsNullOrWhiteSpace(secret.OtpSecret)) return null;
                return OtpPromptHelper.TryCompute(secret.OtpSecret, DateTimeOffset.UtcNow, out var code) ? code : null;
            }
            return string.IsNullOrEmpty(secret.Password) ? null : secret.Password;
        }
        foreach (var rule in matched)
        {
            Identity? identity = null;
            if (!string.IsNullOrEmpty(rule.IdentityId)) identity = identityList.FirstOrDefault(i => i.Id == rule.IdentityId);
            string? value;
            if (rule.Action == AutofillActionKind.Text)
            {
                value = string.IsNullOrEmpty(rule.Text) ? null : rule.Text;
            }
            else
            {
                value = ResolveIdentityValue(identity, rule.Action, out _);
            }
            if (string.IsNullOrEmpty(value)) continue;
            var label = rule.Action == AutofillActionKind.Text
                ? rule.Name
                : $"{rule.Name} · {identity?.Name ?? "未知身份"}" + (rule.Action == AutofillActionKind.Totp ? " (TOTP)" : string.Empty);
            candidates.Add(new AutofillCandidate("自动填充规则", label, value, rule, identity));
        }
        foreach (var identity in identityList)
        {
            var value = ResolveIdentityValue(identity, AutofillActionKind.Password, out _);
            if (string.IsNullOrEmpty(value)) continue;
            if (candidates.Any(c => c.Value == value && c.Identity?.Id == identity.Id)) continue;
            var label = string.IsNullOrEmpty(identity.Username) ? identity.Name : $"{identity.Name} ({identity.Username})";
            candidates.Add(new AutofillCandidate("密码身份", label, value, null, identity));
        }
        return candidates;
    }

    public async Task OnPasswordPromptDetectedAsync(TerminalSessionViewModel session, string promptText)
    {
        try
        {
            var candidates = ResolveAutofillCandidates(session, promptText);
            if (candidates.Count == 0) return;
            var auto = candidates.FirstOrDefault(c => c.Rule is { SendWithoutConfirm: true });
            if (auto is not null)
            {
                await session.SendInputAsync(Encoding.UTF8.GetBytes(auto.Value + "\r"));
                AppLog.Info("autofill", $"sent {auto.Label} without confirmation");
                ShowStatus($"已自动填充：{auto.Label}");
                return;
            }
            if (_window is null) return;
            var dialog = new AutofillPromptWindow(promptText, candidates);
            var selected = await dialog.ShowDialog<AutofillCandidate?>(_window);
            if (selected is null) return;
            await session.SendInputAsync(Encoding.UTF8.GetBytes(selected.Value + "\r"));
            AppLog.Info("autofill", $"sent {selected.Label}");
            ShowStatus($"已填充：{selected.Label}");
        }
        catch (Exception ex)
        {
            AppLog.RecordException("autofill", ex);
        }
    }

    public async Task ChooseBroadcastTargetsAsync()
    {
        if (_window is null) return;
        var dialog = new BroadcastTargetsWindow(_terminalWorkspace.Tabs, _terminalWorkspace.BroadcastTargets);
        var selected = await dialog.ShowDialog<IReadOnlyList<TerminalSessionViewModel>?>(_window);
        if (selected is null) return;
        if (selected.Count == 0)
        {
            _terminalWorkspace.ClearBroadcastTargets();
            ShowStatus("广播目标：当前标签全部窗格。");
        }
        else
        {
            _terminalWorkspace.SetBroadcastTargets(selected);
            ShowStatus($"广播目标：已选择 {selected.Count} 个终端。");
        }
    }

    public void OpenRemoteProcesses()
    {
        if (_window is null) return;
        if (_terminalWorkspace.SelectedSession is not SshTerminalViewModel { IsConnected: true } ssh)
        {
            ShowToast("远程进程", "请先连接并激活一个 SSH 终端标签。");
            return;
        }
        if (_processWindows.TryGetValue(ssh.SessionKey, out var existing) && existing.IsVisible)
        {
            existing.Activate();
            return;
        }
        var viewModel = new RemoteProcessesViewModel(
            new SshRemoteCommandExecutor(ssh.Session),
            $"{ssh.HostLabel} · {ssh.Subtitle}");
        var window = new RemoteProcessesWindow { DataContext = viewModel };
        _processWindows[ssh.SessionKey] = window;
        window.Closed += (_, _) =>
        {
            if (_processWindows.TryGetValue(ssh.SessionKey, out var current) && ReferenceEquals(current, window))
                _processWindows.Remove(ssh.SessionKey);
            viewModel.Dispose();
        };
        window.Show(_window);
        if (viewModel.RefreshCommand.CanExecute(null))
            _ = viewModel.RefreshCommand.ExecuteAsync(null);
    }

    private void CloseRemoteProcessesForSession(string sessionKey)
    {
        if (!_processWindows.TryGetValue(sessionKey, out var window)) return;
        try { window.Close(); } catch (Exception) { }
    }

    public void OpenCommandHistory()
    {
        if (_window is null) return;
        var window = new CommandHistoryWindow(_services.CommandHistory, (command, withEnter) => _ = SendHistoryCommandAsync(command, withEnter));
        _ = window.ShowDialog(_window);
    }

    private async Task SendHistoryCommandAsync(string command, bool withEnter)
    {
        var session = _terminalWorkspace.SelectedSession;
        if (session is null) { ShowToast("命令历史", "请先打开一个终端标签。"); return; }
        var payload = "\u0015" + command + (withEnter ? "\r" : string.Empty);
        try
        {
            await session.SendInputAsync(Encoding.UTF8.GetBytes(payload));
            ShowStatus(withEnter ? "已发送历史命令：" + command : "已回填历史命令：" + command);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("command-history", ex);
            ShowToast("发送历史命令失败", ex.Message);
        }
    }

    public void OpenCommandCompletion()
    {
        if (_window is null) return;
        var session = _terminalWorkspace.SelectedSession;
        if (session is null) { ShowToast("命令补全", "请先打开一个终端标签。"); return; }
        var line = session.CurrentInputLine;
        var history = _services.CommandHistory.Search(null, 500).Select(e => e.Command);
        var candidates = CommandCompletionService.Suggest(line, history);
        if (candidates.Count == 0)
        {
            ShowToast("命令补全", string.IsNullOrWhiteSpace(line) ? "当前输入为空，没有可补全的内容。" : "没有匹配当前输入的补全候选。");
            return;
        }
        var window = new CommandCompletionWindow(line, candidates,
            candidate => _ = session.SendInputAsync(Encoding.UTF8.GetBytes(candidate.Suffix)));
        _ = window.ShowDialog(_window);
    }

    public void ToggleRecording()
    {
        var session = _terminalWorkspace.SelectedSession;
        if (session is null) { ShowToast("终端录制", "请先打开一个终端标签。"); return; }
        if (session.IsRecording)
        {
            var previous = session.RecordingPath;
            session.StopRecording();
            AppLog.Info("recording", $"stopped {previous}");
            ShowStatus("已停止终端录制：" + previous);
            return;
        }
        try
        {
            var dir = Path.Combine(_services.DataDirectory, "recordings");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"terminal-{DateTime.Now:yyyyMMdd-HHmmss}.cast");
            session.StartRecording(path);
            AppLog.Info("recording", $"started {path}");
            ShowStatus("正在录制终端输出：" + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast("录制启动失败", ex.Message);
        }
    }

    public async Task ReplayRecordingAsync()
    {
        if (_window is null) return;
        try
        {
            var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开终端录制文件（.cast）",
                AllowMultiple = false,
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;
            var recording = AsciicastPlayer.Load(path);
            var window = new TerminalReplayWindow(recording);
            window.Show(_window);
            ShowStatus("正在回放录制：" + recording.Summary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            AppLog.RecordException("recording", ex);
            ShowToast("无法打开录制", ex.Message);
        }
    }

    public async Task CopyLastCommandBlockToClipboardAsync()
    {
        var block = _terminalWorkspace.SelectedSession?.LastCommandBlock;
        if (block is null)
        {
            ShowToast("命令块", "当前终端还没有完成的命令块（需要 Shell 集成提示符标记）。");
            return;
        }
        var text = string.IsNullOrEmpty(block.Command) ? block.Output : block.Command + "\n" + block.Output;
        try
        {
            var clipboard = _window?.Clipboard;
            if (clipboard is not null) await clipboard.SetTextAsync(text);
            ShowStatus("已复制最近命令块：" + block.Command);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("command-block", ex);
            ShowToast("复制失败", ex.Message);
        }
    }

    private void AttachSessionLogEvents(TerminalSessionViewModel session)
    {
        if (_sessionLogIds.ContainsKey(session)) return;
        try
        {
            string kind = "local";
            string? hostId = null, address = null, user = null;
            var protocol = "local";
            var label = session.Title;
            if (session is SshTerminalViewModel ssh)
            {
                kind = "ssh";
                hostId = ssh.HostId;
                label = ssh.HostLabel;
                address = ssh.HostAddress;
                user = ssh.HostUser;
                protocol = ssh.HostProtocol.ToString();
            }
            var logId = _services.SessionLogs.StartSession(kind, label, hostId, address, user, protocol);
            _sessionLogIds[session] = logId;
            session.CommandSubmitted += command =>
            {
                if (ReadSettingBool("command_history_enabled", true))
                {
                    try
                    {
                        var source = session is SshTerminalViewModel ssh ? ssh.HostLabel : "本地终端";
                        _services.CommandHistory.Add(command, source);
                    }
                    catch (Exception ex) { AppLog.RecordException("command-history", ex); }
                }
                if (ReadSettingBool("session_log_input", false))
                {
                    try { _services.SessionLogs.AppendInput(logId, command); }
                    catch (Exception ex) { AppLog.RecordException("session-log", ex); }
                }
                _sessionLogsPage.Refresh();
            };
            _sessionLogsPage.Refresh();
        }
        catch (Exception ex)
        {
            AppLog.RecordException("session-log", ex);
        }
    }

    private void EndSessionLog(TerminalSessionViewModel session)
    {
        if (!_sessionLogIds.Remove(session, out var logId)) return;
        try
        {
            _services.SessionLogs.EndSession(logId, "关闭会话");
            _sessionLogsPage.Refresh();
        }
        catch (Exception ex)
        {
            AppLog.RecordException("session-log", ex);
        }
    }

    public void ShowStatus(string message)
    {
        StatusMessage = message;
        IsStatusVisible = !string.IsNullOrEmpty(message);
    }

    public void NewLocalTerminalShortcut()
    {
        if (!_terminalWorkspace.CanAddTab) { ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签，可在设置中调整。"); return; }
        _terminalWorkspace.AddLocalTab();
        FocusTerminalWorkspace();
    }

    private void FocusTerminalWorkspace()
    {
        foreach (var item in NavItems) item.IsSelected = item.Id == "terminal";
        CurrentPage = _terminalWorkspace;
        CurrentPageTitle = Localization.PageTitle(ReadLanguage(), "terminal", _terminalWorkspace.Title);
        CurrentPageSubtitle = _terminalWorkspace.Subtitle;
    }

    private string ReadLanguage()
    {
        try { return Localization.Normalize(_services.Settings.GetString("language")); }
        catch (Exception) { return "zh-CN"; }
    }

    public void ApplyLanguage()
    {
        var language = ReadLanguage();
        foreach (var item in NavItems)
            item.Title = Localization.NavTitle(language, item.Id);
        _settingsPage.ApplyLanguage(language);
        var selectedId = NavItems.FirstOrDefault(item => item.IsSelected)?.Id;
        if (selectedId is not null)
            CurrentPageTitle = Localization.PageTitle(language, selectedId, CurrentPage.Title);
    }

    public void CloseTabShortcut()
    {
        if (_terminalWorkspace.SelectedTab is { } tab)
            _terminalWorkspace.RequestCloseTab(tab);
    }

    public void NextTabShortcut() => _terminalWorkspace.SelectNextTab();
    public void PreviousTabShortcut() => _terminalWorkspace.SelectPreviousTab();
    public bool SelectTabShortcut(int oneBasedIndex) => _terminalWorkspace.SelectTabAt(oneBasedIndex);
    public void SplitShortcut(bool rows)
    {
        if (rows) _terminalWorkspace.SplitRowsCommand.Execute(null);
        else _terminalWorkspace.SplitColumnsCommand.Execute(null);
    }
    public void ToggleMaximizeShortcut() => _terminalWorkspace.ToggleMaximizeCommand.Execute(null);

    private async Task ConnectToHostAsync(Host host)
    {
        var window = _window;
        if (window is null) return;
        if (!_terminalWorkspace.CanAddTab) { ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签，可在设置中调整。"); return; }
        if (host.Protocol != HostProtocol.Ssh)
        {
            _hostsPage.ErrorMessage = $"协议 {host.Protocol} 的连接后端尚未接入，目前仅支持 SSH。";
            return;
        }
        var vault = _services.Vault;
        HostCredentialSecret? saved = null;
        var vaultAvailable = vault is { IsUnlocked: true };
        if (vaultAvailable)
        {
            try
            {
                saved = HostCredentialSecret.TryParse(vault!.GetSecret(HostCredentialSecret.VaultName(host.Id)));
                if (saved is null && !string.IsNullOrWhiteSpace(host.CredentialId))
                    saved = HostCredentialSecret.TryParse(vault.GetSecret(host.CredentialId));
            }
            catch (Attoy.Security.VaultException) { vaultAvailable = false; }
            catch (Exception) { }
        }
        IReadOnlyList<KeychainEntry>? keychainEntries = null;
        if (vaultAvailable)
        {
            try { keychainEntries = _services.Keychain.List(); }
            catch (Exception) { keychainEntries = null; }
        }
        var loginPassword = TryGetLoginPassword(host, vaultAvailable ? vault : null);
        var dialog = new ConnectDialog(host, saved, vaultAvailable, keychainEntries);
        var credentials = await dialog.ShowDialog<SshDialogCredentials?>(window);
        if (credentials is null) return;

        string? privateKeyData = null;
        string? keyPassphrase = null;
        string? certificateData = null;
        if (!string.IsNullOrEmpty(credentials.KeychainEntryId))
        {
            if (!vaultAvailable) { _hostsPage.ErrorMessage = "保险库已锁定，无法读取密钥链私钥。"; return; }
            try
            {
                var secret = KeychainValidator.ParseSecret(vault!.GetSecret(KeychainValidator.VaultName(credentials.KeychainEntryId)));
                if (secret is null) { _hostsPage.ErrorMessage = "无法读取密钥链中的私钥。"; return; }
                privateKeyData = secret.PrivateKey;
                keyPassphrase = secret.Passphrase;
                certificateData = _services.Keychain.Get(credentials.KeychainEntryId)?.Certificate;
            }
            catch (Attoy.Security.VaultException ex)
            {
                _hostsPage.ErrorMessage = "读取密钥链私钥失败：" + ex.Message;
                return;
            }
        }
        var effectivePassphrase = credentials.Passphrase ?? keyPassphrase;
        SshPromptHandler promptHandler = PromptAsync;
        SshBatchPromptHandler batchHandler = BatchPromptAsync;
        var otpSecret = credentials.OtpSecret;
        if (!string.IsNullOrWhiteSpace(otpSecret))
        {
            promptHandler = (prompt, ct) =>
                IsOtpPrompt(prompt.Prompt + " " + prompt.Title) && TryComputeOtp(otpSecret!, out var code)
                    ? ValueTask.FromResult<string?>(code)
                    : PromptAsync(prompt, ct);
            batchHandler = (h, p, u, prompts, attempt, ct) => BatchPromptWithOtpAsync(otpSecret!, h, p, u, prompts, attempt, ct);
        }

        SshTerminalViewModel? terminal = null;
        SshConnectOptions options;
        try
        {
            var planner = new SshConnectionPlanner(_services, VerifyHostKeyAsync, promptHandler, batchHandler);
            options = planner.Plan(
                host,
                new SshConnectionCredentials(credentials.Password, credentials.IdentityFile, effectivePassphrase, credentials.UseAgent,
                    privateKeyData, host.AuthMethod == HostAuthMethod.KerberosGssapi, certificateData),
                stage => terminal?.ReportStage(stage));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            _hostsPage.ErrorMessage = ex.Message;
            return;
        }
        terminal = _terminalWorkspace.AddSshTab(host, options, loginPassword);
        foreach (var item in NavItems) item.IsSelected = item.Id == "terminal";
        CurrentPage = _terminalWorkspace;
        CurrentPageTitle = _terminalWorkspace.Title;
        CurrentPageSubtitle = _terminalWorkspace.Subtitle;
        await terminal.StartAsync();
        if (terminal.IsConnected && credentials.SaveToVault && vaultAvailable)
        {
            try
            {
                vault!.SetSecret(HostCredentialSecret.VaultName(host.Id),
                    HostCredentialSecret.Serialize(new HostCredentialSecret(credentials.Password, effectivePassphrase, otpSecret)));
            }
            catch (Attoy.Security.VaultException)
            {
                // Keep the working terminal even if the vault write fails.
            }
        }
    }

    private static bool IsOtpPrompt(string? text) => OtpPromptHelper.IsOtpPrompt(text);

    private static bool TryComputeOtp(string secret, out string code) =>
        OtpPromptHelper.TryCompute(secret, DateTimeOffset.UtcNow, out code);

    private async ValueTask<IReadOnlyList<string>?> BatchPromptWithOtpAsync(
        string otpSecret, string host, int port, string user, IReadOnlyList<SshPrompt> prompts, int attempt, CancellationToken cancellationToken)
    {
        var answers = new string?[prompts.Count];
        var remainingPrompts = new List<SshPrompt>();
        var remainingIndexes = new List<int>();
        for (var i = 0; i < prompts.Count; i++)
        {
            if (IsOtpPrompt(prompts[i].Prompt + " " + prompts[i].Title) && TryComputeOtp(otpSecret, out var code))
                answers[i] = code;
            else
            {
                remainingIndexes.Add(i);
                remainingPrompts.Add(prompts[i]);
            }
        }
        if (remainingPrompts.Count == 0) return answers.Select(answer => answer ?? string.Empty).ToArray();
        var otherAnswers = await BatchPromptAsync(host, port, user, remainingPrompts, attempt, cancellationToken);
        if (otherAnswers is null) return null;
        for (var i = 0; i < remainingIndexes.Count; i++)
            answers[remainingIndexes[i]] = otherAnswers[i];
        return answers.Select(answer => answer ?? string.Empty).ToArray();
    }

    private async ValueTask<SshHostKeyDecision> VerifyHostKeyAsync(SshHostKeyPrompt prompt, CancellationToken cancellationToken)
    {
        if (HostKeyPolicy.ShouldAutoTrust(ReadSettingBool("known_hosts_accept_new", false), prompt.Status == KnownHostStatus.Unknown))
        {
            AppLog.Info("ssh", $"accept-new auto trusted {prompt.Host}:{prompt.Port} {prompt.Sha256Fingerprint}");
            return SshHostKeyDecision.TrustAndSave;
        }
        var window = _window;
        if (window is null) return SshHostKeyDecision.Reject;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new HostKeyDialog(prompt);
            return dialog.ShowDialog<SshHostKeyDecision?>(window);
        });
        var result = await task;
        return result ?? SshHostKeyDecision.Reject;
    }

    private async ValueTask<string?> PromptAsync(SshPrompt prompt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return null;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new PromptDialog(prompt);
            return dialog.ShowDialog<string?>(window);
        });
        return await task;
    }

    private async ValueTask<IReadOnlyList<string>?> BatchPromptAsync(
        string host, int port, string user, IReadOnlyList<SshPrompt> prompts, int attempt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return null;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new KbiPromptDialog(host, port, user, prompts, attempt);
            return dialog.ShowDialog<IReadOnlyList<string>?>(window);
        });
        return await task;
    }

    private void ApplyUserFontSize(double size)
    {
        var clamped = (int)Math.Clamp(Math.Round(size), 9, 28);
        try
        {
            _services.Settings.Set("terminal_font_size", clamped);
            _terminalWorkspace.Preferences = TerminalPreferences.FromSettings(_services.Settings);
            _settingsPage.RefreshFromSettings();
        }
        catch (Exception) { }
    }

    private void ApplyTerminalPreferences()
    {
        _terminalWorkspace.Preferences = TerminalPreferences.FromSettings(_services.Settings);
    }

    private async Task UnlockVaultAsync()
    {
        var vault = _services.Vault;
        var window = _window;
        if (vault is null || window is null) return;
        string? error = null;
        while (true)
        {
            var dialog = new VaultPasswordDialog(VaultPasswordDialogMode.Unlock, error);
            var result = await dialog.ShowDialog<VaultPasswordSubmission?>(window);
            if (result?.CurrentPassword is not { } password) return;
            try
            {
                vault.UnlockWithMasterPassword(password);
                _settingsPage.RefreshVaultState();
                _settingsPage.StatusMessage = "保险库已使用主密码解锁。";
                return;
            }
            catch (Attoy.Security.VaultLockedException)
            {
                error = "主密码不正确，请重试。";
            }
            catch (Attoy.Security.VaultException ex)
            {
                error = ex.Message;
            }
        }
    }

    private async Task SetVaultMasterPasswordAsync(bool change)
    {
        var vault = _services.Vault;
        var window = _window;
        if (vault is null || !vault.IsUnlocked || window is null) return;
        string? error = null;
        while (true)
        {
            var mode = change ? VaultPasswordDialogMode.Change : VaultPasswordDialogMode.Set;
            var dialog = new VaultPasswordDialog(mode, error);
            var result = await dialog.ShowDialog<VaultPasswordSubmission?>(window);
            if (result is null) return;
            try
            {
                if (change)
                    vault.ChangeMasterPassword(result.CurrentPassword ?? string.Empty, result.NewPassword!);
                else
                    vault.SetMasterPassword(result.NewPassword!);
                _settingsPage.RefreshVaultState();
                _settingsPage.StatusMessage = change
                    ? "主密码已修改。"
                    : "主密码已设置；锁定后需使用主密码解锁。";
                return;
            }
            catch (Attoy.Security.VaultLockedException)
            {
                error = change ? "当前主密码不正确，请重试。" : "保险库未解锁，无法设置主密码。";
                if (!change) return;
            }
            catch (Exception ex) when (ex is Attoy.Security.VaultException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                error = "操作失败：" + ex.Message;
            }
        }
    }

    private Task RemoveVaultMasterPasswordAsync()
    {
        var vault = _services.Vault;
        if (vault is null || !vault.IsUnlocked) return Task.CompletedTask;
        try
        {
            vault.RemoveMasterPassword();
            _settingsPage.RefreshVaultState();
            _settingsPage.StatusMessage = "已移除主密码；之后通过系统凭据存储解锁保险库。";
        }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or IOException or UnauthorizedAccessException)
        {
            _settingsPage.RefreshVaultState();
            _settingsPage.StatusMessage = "移除主密码失败：" + ex.Message;
        }
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = IsDarkTheme ? "light" : "dark";
        try
        {
            _services.Settings.Set("theme", next);
            ApplyTheme(next);
            _settingsPage.SyncTheme();
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            // Leave the current theme in place if the setting cannot be saved.
        }
    }

    private void ApplySavedTheme()
    {
        string stored;
        try { stored = _services.Settings.GetString("theme"); }
        catch (Exception) { stored = "system"; }
        ApplyTheme(stored);
    }

    private void ApplyTheme(string value)
    {
        var variant = value switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        IsDarkTheme = value == "dark";
        if (Application.Current is { } app)
            app.RequestedThemeVariant = variant;
        ApplyTerminalScheme();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => ApplyTerminalScheme();

    private bool IsDarkLook()
    {
        string stored;
        try { stored = _services.Settings.GetString("theme"); }
        catch (Exception) { stored = "system"; }
        return stored switch
        {
            "dark" => true,
            "light" => false,
            _ => Application.Current?.ActualThemeVariant != ThemeVariant.Light,
        };
    }

    private string ReadSettingOrEmpty(string key)
    {
        try { return _services.Settings.GetString(key); }
        catch (Exception) { return string.Empty; }
    }

    /// <summary>Resolves the terminal scheme from the current look and shared scheme settings.</summary>
    private void ApplyTerminalScheme()
    {
        if (_terminalWorkspace is null) return;
        var darkLook = IsDarkLook();
        var schemeId = darkLook
            ? ReadSettingOrEmpty("terminal_scheme_dark")
            : ReadSettingOrEmpty("terminal_scheme_light");
        _terminalWorkspace.ColorScheme = TerminalSchemes.Resolve(schemeId, darkLook);
    }

    public void Dispose()
    {
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        if (_ownsSessionState && _sessionPersistenceEnabled) PersistSessionState();
        _sessionPersistenceEnabled = false;
        _toastTimer?.Stop();
        foreach (var window in _processWindows.Values.ToList())
        {
            try { window.Close(); } catch (Exception) { }
        }
        _processWindows.Clear();
        _terminalWorkspace.CloseAll();
        _terminalWorkspace.MonitorPanel.Dispose();
        _monitorPage.Dispose();
        _forwardManager.Dispose();
    }
}
