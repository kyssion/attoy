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
    private readonly HostsPageViewModel _sideHostsPage;
    private SessionLogsPageViewModel? _sideSessionLogsPage;
    private MonitorPageViewModel? _sideMonitorPage;
    private FilePanelViewModel? _sideFilePanel;
    private PlaceholderPageViewModel? _sideNotesPage;
    private readonly KnownHostsPageViewModel _knownHostsPage;
    private readonly ForwardManager _forwardManager;
    private readonly RememberedDirectoryStore _rememberedDirectories;
    private readonly ForwardsPageViewModel _forwardsPage;
    private readonly JumpRoutesPageViewModel _jumpRoutesPage;
    private readonly ProxyProfilesPageViewModel _proxyProfilesPage;
    private readonly KeychainPageViewModel _keychainPage;
    private readonly SnippetsPageViewModel _snippetsPage;
    private readonly WorkspacesPageViewModel _workspacesPage;
    private readonly SessionLogsPageViewModel _sessionLogsPage;
    private readonly MonitorPageViewModel _monitorPage;
    private readonly SessionLogCoordinator _sessionLogs;
    private string[] _commandCatalogCommands = [];
    private readonly AiWebService _webService = new();
    private readonly McpServerHost _mcpServerHost;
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
    private TerminalSessionViewModel? _lastNotifiedSession;
    private readonly Dictionary<string, RemoteProcessesWindow> _processWindows = new(StringComparer.Ordinal);
    private TransferCenterWindow? _transferCenterWindow;
    private AiAssistantViewModel? _sideAiViewModel;
    private AiToolHost? _sideAiToolHost;
    private TransferCenterViewModel? _sideTransferViewModel;
    private readonly Dictionary<string, DetachedPanelWindow> _detachedPanelWindows = new(StringComparer.Ordinal);
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _syncDebounceTimer;
    private bool _sessionPersistenceEnabled;
    private bool _restoringSessions;
    private bool _sessionInitialized;
    private readonly bool _ownsSessionState;
    private readonly NavigationController _navigation;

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
        _navigation = new NavigationController(NavItems,
            () => ReadSettingBool("local_only_mode", false),
            () => ReadSettingStringList("nav_hidden_pages"),
            () => ReadSettingStringList("nav_order"));

        _hostsPage = new HostsPageViewModel(services.Hosts, services.JumpRoutes, services.ProxyProfiles, services.Vault, services.Imports, services.SshConfigSync);
        _sideHostsPage = new HostsPageViewModel(services.Hosts, services.JumpRoutes, services.ProxyProfiles, services.Vault, services.Imports, services.SshConfigSync);
        try { ApplyPrivacyMask(); } catch (Exception) { }
        _hostsPage.ConnectRequested += host => _ = ConnectToHostAsync(host);
        _settingsPage = new SettingsPageViewModel(services.Settings, ApplyTheme, services.Vault, services.Lock, services.Highlights, services.Triggers, services.Identities, services.AutofillRules, services.AiProviders, services.AiClient, services.Store, services.McpTokens, services.Hosts) { DataDirectory = services.DataDirectory };
        _commandCatalogCommands = CommandCatalogStore.Load(CommandCatalogStore.PathFor(services.DataDirectory)).ToArray();
        _settingsPage.CommandCatalogUpdated += ReloadCommandCatalog;
        _settingsPage.BackupImported += OnBackupImported;
        _settingsPage.SyncCompleted += OnSyncCompleted;
        _services.Store.Changed += OnStoreChanged;
        _services.Store.Changed += () => _services.Events.Publish(new AppDataChangedEvent("config-store"));
        _services.Store.Changed += () => _terminalWorkspace?.SidePanels.Reload();
        _settingsPage.VaultUnlockRequested += () => _ = UnlockVaultAsync();
        _settingsPage.VaultSetPasswordRequested += () => _ = SetVaultMasterPasswordAsync(change: false);
        _settingsPage.VaultChangePasswordRequested += () => _ = SetVaultMasterPasswordAsync(change: true);
        _settingsPage.VaultRemovePasswordRequested += () => _ = RemoveVaultMasterPasswordAsync();
        _settingsPage.TerminalSchemeChanged += ApplyTerminalScheme;
        _settingsPage.ThemeChanged += ApplyAppearanceSettings;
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
            ApplyPrivacyMask();
            IntegrationSettingsChanged?.Invoke();
        };
        _settingsPage.UpdateCheckRequested += () => _ = CheckForUpdatesAsync(silent: false);
        _settingsPage.OpenCliLoginRequested += (adapterId, executablePath) => _ = OpenCliLoginTerminalAsync(adapterId, executablePath);
        _settingsPage.SettingChanged += OnSettingChanged;
        _settingsPage.ExportDiagnosticsRequested += ExportDiagnostics;
        _settingsPage.DiagnosticsPreviewRequested += () => _settingsPage.SetDiagnosticsPreview(DiagnosticsService.CreateReport(_services, maxLogLines: 80));
        _settingsPage.ClearCommandHistoryRequested += ClearCommandHistory;
        _settingsPage.ClearSessionLogsRequested += ClearSessionLogs;
        _settingsPage.ClearFinishedTransfersRequested += ClearFinishedTransfers;
        _settingsPage.SftpSettingsChanged += ApplySftpSettings;
        _settingsPage.HighlightRulesChanged += ApplyHighlightRules;
        _settingsPage.TriggerRulesChanged += ApplyTriggerRules;
        _settingsPage.McpSettingsChanged += ApplyMcpSettings;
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
        _rememberedDirectories = new RememberedDirectoryStore(services.Settings);
        _forwardsPage = new ForwardsPageViewModel(services.Forwards, services.Hosts, _forwardManager);
        _forwardsPage.StartRequested += rule => _ = StartForwardAsync(rule);
        _forwardsPage.StopRequested += rule => _forwardManager.Stop(rule.Id);
        _jumpRoutesPage = new JumpRoutesPageViewModel(services.JumpRoutes, services.Hosts);
        _proxyProfilesPage = new ProxyProfilesPageViewModel(services.ProxyProfiles, services.Vault, services.Settings);
        _keychainPage = new KeychainPageViewModel(services.Keychain, services.Vault);
        _keychainPage.DeployRequested += item => _ = DeployKeyToActiveSessionAsync(item);
        _snippetsPage = new SnippetsPageViewModel(services.Snippets);
        _snippetsPage.SendRequested += snippet => _ = SendSnippetAsync(snippet);
        _snippetsPage.SnippetsChanged += RefreshSnippetCommands;
        _workspacesPage = new WorkspacesPageViewModel(services.Workspaces, services.Hosts);
        _workspacesPage.OpenRequested += template => _ = OpenWorkspaceTemplateAsync(template);
        _workspacesPage.OpenDraftRequested += template => _ = OpenWorkspaceTemplateAsync(template);
        _workspacesPage.CaptureCurrentRequested += () => _ = CaptureCurrentWorkspaceAsync();
        _sessionLogsPage = new SessionLogsPageViewModel(services.SessionLogs);
        _sessionLogs = new SessionLogCoordinator(services.SessionLogs, services.Settings, services.CommandHistory, () => _sessionLogsPage.Refresh());
        _connectionPlanner = new SshConnectionPlanner(services, VerifyHostKeyAsync, PromptAsync, BatchPromptAsync);
        _isAppLocked = services.Lock.IsLocked;
        _terminalWorkspace = new TerminalWorkspaceViewModel(launch, services.FileBookmarks, services.TransferHistory, services.Settings)
        {
            Preferences = TerminalPreferences.FromSettings(services.Settings),
            Highlighter = HighlightRuleService.Create(services.Highlights.List(), ReadDisabledHighlightBuiltins(services)),
            TriggerEngine = TriggerRuleService.Create(services.Triggers.List()),
        };
        _terminalWorkspace.SidePanels.PropertyChanged += (_, _) => SyncSidePanelState();
        _mcpServerHost = new McpServerHost(services, CreateAiToolHost, () => new UiThreadApprovalPrompt(() => _window));
        _mcpServerHost.StatusChanged += message => _settingsPage.SetMcpStatus(message, _mcpServerHost.IsRunning);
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
        _terminalWorkspace.FilePanel.TransferQueue.ItemFailed += OnTransferFailed;
        ApplySftpSettings();
        _terminalWorkspace.SessionClosed += session =>
        {
            if (!string.IsNullOrWhiteSpace(session.Engine.CurrentDirectory))
                _rememberedDirectories.Set(session is SshTerminalViewModel sshHost ? sshHost.HostId : "local", session.Engine.CurrentDirectory);
            if (session is SshTerminalViewModel ssh) _forwardManager.StopForSession(ssh.Session);
            CloseRemoteProcessesForSession(session.SessionKey);
            _sessionLogs.End(session, session.LastEndReason);
            _services.Events.Publish(new AppSessionEvent(session.SessionKey, "closed", session.Title));
        };
        _terminalWorkspace.SessionCreated += session =>
        {
            if (session is LocalTerminalViewModel { LaunchOptions: { AiCliAdapterId: { Length: > 0 } adapterId, LoginProgram: { Length: > 0 } program } })
            {
                session.SessionEnded += ended => { _ = RefreshCliAuthAfterLoginAsync(adapterId, program); };
            }
        };
        _terminalWorkspace.SessionCreated += AttachSshSessionEvents;
        _terminalWorkspace.SessionCreated += session => session.DirectoryChanged += directory =>
        {
            if (!session.IsSensitive && !string.IsNullOrWhiteSpace(directory))
                _rememberedDirectories.Set(session is SshTerminalViewModel sshHost ? sshHost.HostId : "local", directory);
        };
        _terminalWorkspace.SessionCreated += session => session.SessionEnded += OnSessionEnded;
        _terminalWorkspace.SessionCreated += session =>
        {
            if (session is SshTerminalViewModel)
                session.InlineCompleter = line => InlineCompletion.Suffix(line,
                    _services.CommandHistory.Search(null, 500).Select(entry => entry.Command).Concat(_commandCatalogCommands));
        };
        _terminalWorkspace.SessionCreated += session => _services.Events.Publish(
            new AppSessionEvent(session.SessionKey, "opened", session.Title));
        _terminalWorkspace.SessionCreated += _sessionLogs.Attach;
        _terminalWorkspace.SessionCreated += TryStartAutoOutputLogging;
        _terminalWorkspace.SessionCreated += session => session.TriggerFired += firing => OnTriggerFired(session, firing);
        _terminalWorkspace.SessionCreated += session => session.PasswordPromptDetected += prompt => _ = OnPasswordPromptDetectedAsync(session, prompt);
        _terminalWorkspace.BroadcastTargetsRequested += () => _ = ChooseBroadcastTargetsAsync();
        _terminalWorkspace.SessionCreated += session => session.UserFontSizeChanged += ApplyUserFontSize;
        _terminalWorkspace.OpenDualPaneRequested += OpenFileDualPane;
        _terminalWorkspace.ProcessManagerRequested += OpenRemoteProcesses;
        _terminalWorkspace.SidePanels.ActionRequested += OnSidePanelAction;
        _terminalWorkspace.OpenTransferCenterRequested += OpenTransferCenter;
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
            ["notes"] = new PlaceholderPageViewModel("笔记", "笔记功能尚未实现。"),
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
        SyncSidePanelState();
        UpdateWindowTitle();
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
    public SidePanelController SidePanels => _terminalWorkspace.SidePanels;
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
    [ObservableProperty] private string _windowTitle = "Attoy";
    [ObservableProperty] private bool _isLocalOnlyMode;
    [ObservableProperty] private bool _hasSidePanel;
    [ObservableProperty] private bool _hasSidePanelLeft;
    [ObservableProperty] private bool _hasSidePanelRight;
    [ObservableProperty] private string _activeSidePanelId = string.Empty;
    [ObservableProperty] private string _activeSidePanelTitle = string.Empty;
    [ObservableProperty] private string _activeSidePanelGlyph = string.Empty;
    [ObservableProperty] private string _activeSidePanelSide = "right";
    [ObservableProperty] private string _activeSidePanelSideLabel = string.Empty;
    [ObservableProperty] private double _activeSidePanelWidth = 360;
    [ObservableProperty] private object? _sidePanelContent;
    [ObservableProperty] private string _toastTitle = string.Empty;
    [ObservableProperty] private string _toastText = string.Empty;
    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private Avalonia.Layout.HorizontalAlignment _toastHorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
    [ObservableProperty] private Avalonia.Layout.VerticalAlignment _toastVerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
    [ObservableProperty] private Avalonia.Thickness _toastMargin = new(0, 92, 24, 0);
    public string LastNotificationText { get; private set; } = string.Empty;
    public ObservableCollection<PaletteItem> FilteredPaletteItems { get; } = [];

    public IEnumerable<NavItem> FilteredNavItems => _navigation.Filter(SearchQuery);
    public NavigationController Navigation => _navigation;

    partial void OnSearchQueryChanged(string value) => OnPropertyChanged(nameof(FilteredNavItems));

    public event Action? IntegrationSettingsChanged;

    public void AttachWindow(Window window)
    {
        _window = window;
        if (_ownsSessionState) ApplyMcpSettings();
        if (!_sessionInitialized)
        {
            _sessionInitialized = true;
            _ = _services.BackgroundTasks.RunAsync("session-restore", _ => InitializeSessionsAndLaunchAsync());
        }
        else if (_launch?.QuickConnect is { } quick)
        {
            _ = ConnectToHostAsync(quick);
        }
    }

    private AiToolHost CreateAiToolHost() => new(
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
            : null,
        _webService);

    private void ApplyMcpSettings()
    {
        if (!_ownsSessionState || _mcpServerHost is null) return;
        try
        {
            var enabled = _services.Settings.GetBool("mcp_enabled");
            var host = _services.Settings.GetString("mcp_host");
            var port = _services.Settings.GetInt("mcp_port");
            var accessText = _services.Settings.GetString("mcp_access");
            var access = accessText switch
            {
                "ask" => Attoy.Mcp.McpAccessLevel.Ask,
                "all" => Attoy.Mcp.McpAccessLevel.All,
                _ => Attoy.Mcp.McpAccessLevel.Observe,
            };
            var allowRemote = _services.Settings.GetBool("mcp_allow_remote");
            string? token = null;
            if (_services.Vault is { IsUnlocked: true })
            {
                try { token = _services.Vault.GetSecret("mcp:token"); } catch (Exception) { }
            }
            _mcpServerHost.Apply(enabled, host, port, access, allowRemote, token);
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _mcpServerHost.Apply(false, "127.0.0.1", 17890, Attoy.Mcp.McpAccessLevel.Observe, false, null);
            _settingsPage.SetMcpStatus("MCP 配置读取失败：" + ex.Message, false);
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
            try
            {
                var startupHosts = _services.Settings.Get<List<string>>("startup_hosts") ?? [];
                foreach (var hostId in startupHosts)
                {
                    var host = _services.Hosts.Get(hostId);
                    if (host is null || host.Protocol != HostProtocol.Ssh) continue;
                    if (_terminalWorkspace.Tabs.Any(tab => tab.Panes.Any(pane => pane.Session is SshTerminalViewModel ssh && ssh.HostId == host.Id)))
                        continue;
                    await ConnectToHostAsync(host);
                }
            }
            catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
            {
                AppLog.RecordException("startup-hosts", ex);
            }
        }
        if (_launch?.QuickConnect is { } quick)
            await ConnectToHostAsync(quick);
        if (ReadSettingBool("update_auto_check", true) &&
            Environment.GetEnvironmentVariable("ATTOY_DISABLE_UPDATE_CHECK") != "1")
            _ = _services.BackgroundTasks.RunAsync("update-check", _ => CheckForUpdatesAsync(silent: true), TimeSpan.FromMinutes(2));
        if (ReadSettingBool("sync_auto", false) && _services.Vault is { IsUnlocked: true })
            _ = _services.BackgroundTasks.RunAsync("sync-auto", _ => _settingsPage.SyncNowAsync(silent: true), TimeSpan.FromMinutes(10));
    }

    private void OnBackupImported()
    {
        RefreshAfterDataChange();
        ShowToast("备份已导入", "已恢复记录并保留 .before-restore 副本。");
    }

    private void OnSyncCompleted()
    {
        RefreshAfterDataChange();
        ShowStatus("同步完成，已刷新本地页面。");
    }

    /// <summary>Reloads pages and re-applies restored settings after backup import or sync merge.</summary>
    private void RefreshAfterDataChange()
    {
        ApplySavedTheme();
        ApplyTerminalPreferences();
        ApplySftpSettings();
        ApplyWorkspaceTabSettings();
        ApplyLanguage();
        ApplyToastPosition();
        ApplyNavigationPreferences();
        ApplyTriggerRules();
        ApplyHighlightRules();
        ApplyPrivacyMask();
        _hostsPage.RefreshFromStore();
        _snippetsPage.RefreshFromStore();
        _workspacesPage.RefreshFromStore();
        _keychainPage.RefreshFromStore();
        _settingsPage.RefreshFromSettings();
        _settingsPage.RefreshVaultState();
    }

    private void ApplyPrivacyMask()
    {
        var enabled = ReadSettingBool("privacy_mask", false);
        _hostsPage.SetPrivacyMask(enabled);
        _sideHostsPage.SetPrivacyMask(enabled);
    }

    private void OnStoreChanged()
    {
        if (!ReadSettingBool("sync_auto", false)) return;
        if (_services.Vault is not { IsUnlocked: true }) return;
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess() == false) return;
        _syncDebounceTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _syncDebounceTimer.Stop();
        _syncDebounceTimer.Tick -= OnSyncDebounceTick;
        _syncDebounceTimer.Tick += OnSyncDebounceTick;
        _syncDebounceTimer.Start();
    }

    private void OnSyncDebounceTick(object? sender, EventArgs e)
    {
        _syncDebounceTimer?.Stop();
        _ = _settingsPage.SyncNowAsync(silent: true);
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
            var layout = Enum.TryParse<TerminalPaneLayout>(tabState.Layout, ignoreCase: true, out var parsedLayout)
                ? parsedLayout
                : TerminalPaneLayout.Automatic;
            _terminalWorkspace.RestoreTab(sessions, activeIndex, orientation, tabState.IsMaximized,
                tabState.ColorTag, tabState.IsLocked, select: false, tabState.ColumnRatio, tabState.RowRatio,
                layout, tabState.GridColumns);
            foreach (var session in sessions)
                _ = session.StartAsync();
            restored++;
        }
        var selected = state.SelectedIndex >= 0 && state.SelectedIndex < _terminalWorkspace.Tabs.Count
            ? _terminalWorkspace.Tabs[state.SelectedIndex]
            : _terminalWorkspace.Tabs.LastOrDefault();
        if (selected is not null) _terminalWorkspace.SelectedTab = selected;
        OnPropertyChanged(nameof(Workspace));
        _terminalWorkspace.ValidatePaneStates();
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
        if (action.DelayMs > 0)
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(action.DelayMs); } catch (Exception) { return; }
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyTriggerAction(session, firing));
            });
            return;
        }
        ApplyTriggerAction(session, firing);
    }

    private void ApplyTriggerAction(TerminalSessionViewModel session, TriggerFiring firing)
    {
        var action = firing.Action;
        var rule = firing.Rule;
        var resolvedText = firing.Text;
        if (action.VaultParameter)
        {
            if (_services.Vault is not { IsUnlocked: true } vault)
            {
                ShowToast("输出触发器", "保险库未解锁，无法读取触发器参数。");
                return;
            }
            try { resolvedText = vault.GetSecret(firing.Text.Trim()) ?? string.Empty; }
            catch (Exception) { resolvedText = string.Empty; }
            if (string.IsNullOrEmpty(resolvedText))
            {
                ShowToast("输出触发器", $"保险库中不存在条目或无法读取：{firing.Text}");
                return;
            }
        }
        switch (action.Kind)
        {
            case TriggerActionKind.SendText:
                var payload = resolvedText + (action.AppendEnter ? "\r" : string.Empty);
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
            case TriggerActionKind.RunCommand:
            case TriggerActionKind.InjectData:
                var commandPayload = resolvedText + (action.Kind == TriggerActionKind.RunCommand || action.AppendEnter ? "\r" : string.Empty);
                _ = session.SendInputAsync(Encoding.UTF8.GetBytes(commandPayload));
                break;
            case TriggerActionKind.HighlightText:
            case TriggerActionKind.HighlightLine:
                session.RequestTriggerHighlight(firing.Text, action.Kind == TriggerActionKind.HighlightLine);
                break;
            case TriggerActionKind.Hyperlink:
                if (Uri.TryCreate(firing.Text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                {
                    try { if (_window is not null) _ = _window.Launcher.LaunchUriAsync(uri); } catch (Exception) { }
                }
                else ShowToast("超链接触发器", "仅允许 http/https 链接：" + firing.Text);
                break;
            case TriggerActionKind.ReportDirectory:
                ShowStatus($"触发器目录：{session.Engine.CurrentDirectory ?? "(未知)"}");
                break;
            case TriggerActionKind.StopProcessing:
                break;
        }
        AppLog.Info("trigger", $"{rule.Name} -> {action.Kind}");
    }

    private static IReadOnlyList<string> ReadDisabledHighlightBuiltins(AppServices services)
    {
        try { return services.Settings.Get<List<string>>("highlight_disabled_builtins") ?? []; }
        catch (Exception) { return []; }
    }

    private void ApplyHighlightRules()
    {
        try
        {
            _terminalWorkspace.Highlighter = HighlightRuleService.Create(_services.Highlights.List(), ReadDisabledHighlightBuiltins(_services));
        }
        catch (Exception ex)
        {
            AppLog.RecordException("highlight", ex);
        }
    }

    private void ApplyNavigationPreferences()
    {
        IsLocalOnlyMode = ReadSettingBool("local_only_mode", false);
        _navigation.ApplyPreferences();
        OnPropertyChanged(nameof(FilteredNavItems));
        if (NavItems.FirstOrDefault(item => item.IsSelected) is { IsVisibleInNav: false })
            Select("terminal");
    }

    private List<string> ReadSettingStringList(string key)
    {
        try { return _services.Settings.Get<List<string>>(key) ?? []; }
        catch (Exception) { return []; }
    }

    private void ApplySftpSettings()
    {
        try
        {
            _terminalWorkspace.FilePanel.PanelWidth = Math.Clamp(_services.Settings.GetInt("sftp_panel_width"), 260, 900);
            _terminalWorkspace.FilePanel.FollowTerminalDirectory = _services.Settings.GetBool("sftp_terminal_follow");
            _terminalWorkspace.FilePanel.TerminalFollowsFilePanel = _services.Settings.GetBool("terminal_follow_file_panel");
            _terminalWorkspace.FilePanel.DownloadArchiveByServerDate = _services.Settings.GetBool("sftp_download_archive");
            _terminalWorkspace.FilePanel.DownloadDirectory = _services.Settings.GetString("sftp_download_directory");
            _terminalWorkspace.FilePanel.CompressFolders = _services.Settings.GetBool("sftp_compress_folders");
            _terminalWorkspace.FilePanel.PreserveTimes = _services.Settings.GetString("sftp_keep_times") != "off";
            _terminalWorkspace.FilePanel.TransferQueue.Parallelism = Math.Clamp(_services.Settings.GetInt("sftp_parallel"), 1, 4);
            _terminalWorkspace.FilePanel.ApplyConflictPolicy(_services.Settings.GetString("sftp_conflict_policy"));
            _terminalWorkspace.FilePanel.EditorMaxFileBytes =
                FileEditorViewModel.LimitBytesFromMiB(_services.Settings.GetInt("file_preview_limit_mb"));
        }
        catch (Exception) { }
    }

    private void OnTransferFailed(TransferItem item)
    {
        var body = $"{item.DirectionText}「{item.Name}」失败：{item.ErrorMessage}";
        LastNotificationText = body;
        ShowToast("传输失败", body);
        if (ReadSettingBool("notifications_enabled", true))
            _notifier.Notify("Attoy · 传输失败", body);
    }

    private void OpenFileDualPane()
    {
        if (_window is null) return;
        var window = new FileDualPaneWindow { DataContext = new FileDualPaneViewModel(_terminalWorkspace.FilePanel) };
        window.Show(_window);
    }

    public void OpenTransferCenter()
    {
        if (_window is null) return;
        if (_transferCenterWindow is { IsVisible: true })
        {
            _transferCenterWindow.Activate();
            return;
        }
        var center = new TransferCenterViewModel(_terminalWorkspace.FilePanel.TransferQueue);
        center.LocateRequested += entry =>
        {
            var panel = _terminalWorkspace.FilePanel;
            panel.IsOpen = true;
            _ = panel.LocateTransferHistoryAsync(entry);
        };
        center.RetryHistoryRequested += entry =>
        {
            var panel = _terminalWorkspace.FilePanel;
            panel.IsOpen = true;
            _ = panel.RetryHistoryAsync(entry);
        };
        var window = new TransferCenterWindow
        {
            DataContext = center,
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_transferCenterWindow, window)) _transferCenterWindow = null;
        };
        _transferCenterWindow = window;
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

    private async Task<string?> UploadAiAttachmentAsync(AiAttachmentItem item)
    {
        if (_window is null) return null;
        if (_terminalWorkspace.SelectedSession is not SshTerminalViewModel { IsConnected: true } ssh)
            throw new InvalidOperationException("请先连接并激活一个 SSH 终端。");
        var attachment = item.Attachment;
        var remoteDir = await _dialogs.PromptTextAsync("上传到 SSH 主机 · 远程目录", "./attoy-uploads");
        if (remoteDir is null) return null;
        remoteDir = remoteDir.Trim();
        if (remoteDir.Length == 0) throw new InvalidOperationException("远程目录不能为空。");
        var confirmed = await _dialogs.ConfirmAsync("上传附件到 SSH 主机",
            $"将附件「{attachment.Name}」（{attachment.SizeBytes} 字节）上传到 {remoteDir}？同名文件不会被覆盖。", "上传", "取消");
        if (!confirmed) return null;
        var temp = Path.Combine(Path.GetTempPath(), "attoy-ai-upload-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (attachment.IsImage && !string.IsNullOrEmpty(attachment.Base64Data))
                await File.WriteAllBytesAsync(temp, Convert.FromBase64String(attachment.Base64Data));
            else
                await File.WriteAllTextAsync(temp, attachment.Text ?? string.Empty, Encoding.UTF8);
            var size = new FileInfo(temp).Length;
            var service = new AiHostUploadService();
            var plan = service.Plan([(attachment.Name, size)]);
            var backend = await ssh.GetFileBackendAsync();
            var uploaded = await service.UploadAsync(plan,
                new Dictionary<string, string> { [plan[0].TempId] = temp }, backend, remoteDir, allowOverwrite: false);
            var remotePath = backend.Combine(backend.Normalize(remoteDir), uploaded[0]);
            return $"已上传附件「{attachment.Name}」到 {remotePath}（模型仅获知临时 ID 与文件名/大小）。";
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    private (AiAssistantViewModel ViewModel, AiToolHost ToolHost) CreateAiAssistantViewModel(Func<Window?> ownerProvider)
    {
        var toolHost = CreateAiToolHost();
        var tools = AiToolCatalog.CreateDefault();
        var audit = new AiAuditLog(Path.Combine(_services.DataDirectory, "ai-audit.jsonl"));
        var prompt = new UiThreadApprovalPrompt(ownerProvider);
        var gate = new AiApprovalGate(prompt);
        var runner = new AiAgentRunner(_services.AiClient, tools, gate, toolHost, audit);
        var cliRunner = new AiCliAgentRunner(tools, toolHost, gate, Path.Combine(_services.DataDirectory, "ai-cli"), audit,
            eventDispatcher: action => Dispatcher.UIThread.Post(action));
        var conversations = new AiConversationStore(Path.Combine(_services.DataDirectory, "ai-conversations.json"));
        var assistant = new AiAssistantViewModel(_services.AiProviders, _services.Vault, _services.AiClient,
            GetCurrentAiTerminalContext, runner, _services.Settings,
            conversations: conversations, cliAgentRunner: cliRunner,
            mentionTargets: GetAiMentionTargets, mentionContext: GetAiMentionContext,
            recordStore: _services.Store)
        {
            UploadToHostHandler = UploadAiAttachmentAsync,
        };
        return (assistant, toolHost);
    }

    public void OpenAiAssistant()
    {
        if (_window is null) return;
        AiAssistantWindow? window = null;
        var (assistant, toolHost) = CreateAiAssistantViewModel(() => window);
        window = new AiAssistantWindow { DataContext = assistant };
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
        _lastNotifiedSession = session;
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

    private bool ReadSettingBool(string key, bool fallback)
    {
        try { return _services.Settings.GetBool(key); }
        catch (Exception) { return fallback; }
    }

    public async Task SendSnippetAsync(Snippet snippet)
    {
        var targets = _terminalWorkspace.BroadcastTargets.Count > 0
            ? _terminalWorkspace.BroadcastTargets.ToList()
            : _terminalWorkspace.SelectedSession is { } single ? [single] : [];
        if (targets.Count == 0)
        {
            ShowToast("快捷命令", "请先打开一个终端标签，再发送快捷命令。");
            return;
        }
        var session = targets[0];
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
            foreach (var target in targets)
                await target.SendInputAsync(System.Text.Encoding.UTF8.GetBytes(payload));
            AppLog.Info("snippet", $"sent snippet {snippet.Name} to {targets.Count} target(s)");
            ShowStatus(targets.Count > 1 ? $"已向 {targets.Count} 个终端发送快捷命令：{snippet.Name}" : $"已发送快捷命令：{snippet.Name}");
            if (snippet.Background)
            {
                ShowToast("快捷命令已后台执行", $"「{snippet.Name}」已发送到 {targets.Count} 个终端，等待命令完成事件…");
                TrackBackgroundSnippet(snippet.Name, targets);
            }
        }
        catch (Exception ex)
        {
            AppLog.RecordException("snippet", ex);
            ShowToast("快捷命令发送失败", ex.Message);
        }
    }

    private void TrackBackgroundSnippet(string name, IReadOnlyList<TerminalSessionViewModel> targets)
    {
        var pending = targets.Count;
        var completed = 0;
        var finished = false;
        var gate = new object();
        void Cleanup()
        {
            foreach (var target in targets) target.CommandCompleted -= Handler;
        }
        void Handler(int? exitCode)
        {
            lock (gate)
            {
                if (finished) return;
                completed++;
                if (completed < pending) return;
                finished = true;
            }
            Cleanup();
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                ShowToast($"快捷命令「{name}」完成", exitCode is > 0 ? $"退出码 {exitCode}（失败）" : "已正常完成"));
        }
        foreach (var target in targets)
            target.CommandCompleted += Handler;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(10));
            bool timedOut;
            lock (gate)
            {
                timedOut = !finished;
                if (timedOut) finished = true;
            }
            if (!timedOut) return;
            Cleanup();
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                ShowToast($"快捷命令「{name}」未检测到完成事件", "命令可能仍在运行或终端未启用 Shell 集成。"));
        });
    }

    public async Task OpenWorkspaceTemplateAsync(WorkspaceTemplate template,
        Func<WorkspaceTerminal, Task<TerminalSessionViewModel?>>? factory = null)
    {
        if (factory is null)
        {
            var missingHosts = template.Terminals.Where(t => !t.IsLocal && t.HostId is not null)
                .Where(t => _services.Hosts.Get(t.HostId!) is null).Select(t => t.HostId!).Distinct(StringComparer.Ordinal).ToList();
            if (missingHosts.Count > 0 && _window is not null)
            {
                var proceed = await _dialogs.ConfirmAsync("工作区包含缺失主机",
                    $"模板引用的主机已不存在（{string.Join("、", missingHosts)}）。是否跳过缺失主机继续打开其余终端？",
                    "继续打开", "取消");
                if (!proceed) return;
                var remove = await _dialogs.ConfirmAsync("移除缺失主机条目",
                    $"是否从{(string.IsNullOrEmpty(template.Id) ? "当前临时工作区" : "工作区模板")}中移除 {missingHosts.Count} 个缺失主机条目？选择「保留并跳过」只影响本次打开。",
                    "移除缺失条目", "保留并跳过");
                if (remove)
                {
                    var filtered = template with
                    {
                        Terminals = template.Terminals.Where(t => t.IsLocal || t.HostId is null || _services.Hosts.Get(t.HostId) is not null).ToList(),
                    };
                    if (filtered.Terminals.Count == 0)
                    {
                        ShowToast("工作区为空", "移除缺失主机后没有可打开的终端。");
                        return;
                    }
                    template = filtered;
                    if (!string.IsNullOrEmpty(template.Id))
                    {
                        try
                        {
                            var revision = _services.Workspaces.GetRevision(template.Id);
                            if (revision is not null)
                            {
                                var known = _services.Hosts.List().ToDictionary(host => host.Id, host => host.Label, StringComparer.Ordinal);
                                _services.Workspaces.Update(template, revision, known);
                                ShowStatus("已从工作区模板移除缺失主机条目。");
                            }
                        }
                        catch (Exception ex) when (ex is Attoy.Core.Workspaces.WorkspaceValidationException or Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException)
                        {
                            ShowToast("更新模板失败", "仍按当前打开流程继续：" + ex.Message);
                        }
                    }
                }
            }
        }
        var requiredTabs = template.Layout == WorkspaceLayout.Tabs ? template.Terminals.Count : 1;
        if (_terminalWorkspace.TabCount + requiredTabs > _terminalWorkspace.MaxTabs)
        {
            ShowToast("标签数量已达上限", $"打开该工作区需要 {requiredTabs} 个标签，当前窗口最多 {_terminalWorkspace.MaxTabs} 个标签。");
            return;
        }
        var prepared = new List<TerminalSessionViewModel>();
        var missing = 0;
        foreach (var terminal in template.Terminals)
        {
            if (factory is not null)
            {
                var created = await factory(terminal);
                if (created is null)
                {
                    missing++;
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(terminal.Title)) created.Rename(terminal.Title);
                prepared.Add(created);
                continue;
            }
            if (terminal.IsLocal)
            {
                var options = new AppLaunchOptions
                {
                    LocalShell = terminal.LocalShell,
                    Command = terminal.Command,
                };
                var session = _terminalWorkspace.CreateLocalSession(options);
                if (!string.IsNullOrWhiteSpace(terminal.Title)) session.Rename(terminal.Title);
                prepared.Add(session);
                continue;
            }
            var host = _services.Hosts.Get(terminal.HostId ?? string.Empty);
            if (host is null || host.Protocol != HostProtocol.Ssh)
            {
                missing++;
                continue;
            }
            var target = host with
            {
                LoginCommand = string.IsNullOrWhiteSpace(terminal.Command) ? host.LoginCommand : terminal.Command,
            };
            var ssh = await CreateHostSessionAsync(target, addTab: false, navigateToTerminal: false);
            if (ssh is null)
            {
                missing++;
                continue;
            }
            if (!string.IsNullOrWhiteSpace(terminal.Title)) ssh.Rename(terminal.Title);
            prepared.Add(ssh);
        }

        var groups = BuildWorkspaceLayoutGroups(template, prepared);
        var opened = 0;
        foreach (var group in groups)
        {
            _terminalWorkspace.RestoreTab(group, 0, SplitOrientation.Columns, isMaximized: false,
                colorTag: null, isLocked: false, select: opened == 0, layout: WorkspacePaneLayout(template.Layout), gridColumns: template.Columns);
            foreach (var session in group)
            {
                if (session is LocalTerminalViewModel local) _ = local.StartAsync();
            }
            opened++;
        }
        if (prepared.Count > 0) FocusTerminalWorkspace();
        var text = $"已打开工作区「{template.Name}」：{prepared.Count} 个终端";
        if (missing > 0) text += $"，{missing} 个缺失或取消的主机已跳过";
        AppLog.Info("workspace", text);
        ShowStatus(text + "。");
    }

    private static TerminalPaneLayout WorkspacePaneLayout(WorkspaceLayout layout) => layout switch
    {
        WorkspaceLayout.Grid => TerminalPaneLayout.Grid,
        WorkspaceLayout.SingleColumn => TerminalPaneLayout.SingleColumn,
        WorkspaceLayout.MainRight => TerminalPaneLayout.MainRight,
        WorkspaceLayout.MainBottom => TerminalPaneLayout.MainBottom,
        _ => TerminalPaneLayout.Automatic,
    };

    private static IReadOnlyList<IReadOnlyList<TerminalSessionViewModel>> BuildWorkspaceLayoutGroups(
        WorkspaceTemplate template, IReadOnlyList<TerminalSessionViewModel> sessions)
    {
        if (sessions.Count == 0) return [];
        if (template.Layout == WorkspaceLayout.Tabs)
            return sessions.Select(session => (IReadOnlyList<TerminalSessionViewModel>)[session]).ToList();
        return [sessions];
    }

    /// <summary>Builds a template from the current non-sensitive tabs/panes without saving it.</summary>
    public WorkspaceTemplate? CaptureCurrentWorkspaceTemplate(string name, out string error)
    {
        error = string.Empty;
        var visibleTabs = _terminalWorkspace.Tabs
            .Select(tab => tab.Panes.Where(pane => !pane.Session.IsSensitive).ToList())
            .Where(panes => panes.Count > 0)
            .ToList();
        if (visibleTabs.Count == 0)
        {
            error = "没有可保存的终端（敏感登录终端不会写入模板）。";
            return null;
        }
        var terminals = new List<WorkspaceTerminal>();
        WorkspaceLayout layout;
        int columns;
        if (visibleTabs.Count > 1)
        {
            if (visibleTabs.Any(panes => panes.Count > 1))
            {
                error = "当前存在多个标签且包含分屏窗格，无法映射为单一工作区模板；请在单个标签内分屏或只保留单窗格标签。";
                return null;
            }
            layout = WorkspaceLayout.Tabs;
            columns = 1;
            foreach (var panes in visibleTabs)
            {
                var terminal = CaptureWorkspaceTerminal(panes[0].Session);
                if (terminal is not null) terminals.Add(terminal);
            }
        }
        else
        {
            var tab = _terminalWorkspace.Tabs.First(candidate => candidate.Panes.Any(pane => !pane.Session.IsSensitive));
            (layout, columns) = MapTabLayout(tab, visibleTabs[0].Count);
            foreach (var pane in visibleTabs[0])
            {
                var terminal = CaptureWorkspaceTerminal(pane.Session);
                if (terminal is not null) terminals.Add(terminal);
            }
        }
        if (terminals.Count == 0)
        {
            error = "当前终端类型不支持保存为工作区模板。";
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

    public WorkspaceTemplate? SaveCurrentWorkspaceTemplate(string name, out string error)
    {
        var template = CaptureCurrentWorkspaceTemplate(name, out error);
        if (template is null) return null;
        try
        {
            var known = _services.Hosts.List().ToDictionary(host => host.Id, host => host.Label, StringComparer.Ordinal);
            var saved = _services.Workspaces.Add(template, known);
            _workspacesPage.RefreshFromStore();
            return saved;
        }
        catch (Exception ex) when (ex is WorkspaceValidationException or ConfigStoreException or ConfigConflictException)
        {
            error = ex.Message;
            return null;
        }
    }

    private static (WorkspaceLayout Layout, int Columns) MapTabLayout(TerminalTabViewModel tab, int paneCount)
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

    private static WorkspaceTerminal? CaptureWorkspaceTerminal(TerminalSessionViewModel session)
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

    private async Task CaptureCurrentWorkspaceAsync()
    {
        if (_window is null) return;
        var name = await _dialogs.PromptTextAsync("保存当前布局为模板", "我的工作区");
        if (string.IsNullOrWhiteSpace(name)) return;
        var saved = SaveCurrentWorkspaceTemplate(name, out var error);
        if (saved is null)
        {
            _workspacesPage.StatusMessage = "保存工作区模板失败：" + error;
            ShowToast("保存工作区模板失败", error);
            return;
        }
        _workspacesPage.StatusMessage = $"已保存工作区模板「{saved.Name}」（{saved.Terminals.Count} 个终端 · {saved.Layout}）。";
        ShowStatus(_workspacesPage.StatusMessage);
    }

    public string? GetCurrentAiTerminalContext() =>
        _terminalWorkspace.SelectedSession is { IsSensitive: false } session ? session.Engine.GetScreenText() : null;

    public IReadOnlyList<AiMentionTarget> GetAiMentionTargets()
    {
        var list = _terminalWorkspace.Tabs
            .SelectMany(tab => tab.Panes)
            .Where(pane => !pane.Session.IsSensitive)
            .Select(pane => new AiMentionTarget(
                pane.Session.SessionKey,
                pane.Title,
                pane.Session is SshTerminalViewModel ? "SSH" : "本地"))
            .ToList();
        foreach (var title in AiNoteContextProvider.ListNoteTitles(_services.Store))
            list.Add(new AiMentionTarget("note:" + title, "note:" + title, "笔记"));
        return list;
    }

    public string? GetAiMentionContext(string sessionId) =>
        _terminalWorkspace.AllSessions
            .FirstOrDefault(session => string.Equals(session.SessionKey, sessionId, StringComparison.Ordinal) && !session.IsSensitive)?
            .Engine.GetScreenText();

    private async Task RefreshCliAuthAfterLoginAsync(string adapterId, string executablePath)
    {
        var result = await _settingsPage.RefreshCliAuthAsync(adapterId, executablePath);
        var name = AiCliAdapters.Find(adapterId)?.Name ?? adapterId;
        ShowToast($"{name} 登录状态", result.Message);
    }

    public async Task OpenCliLoginTerminalAsync(string adapterId, string executablePath)
    {
        var adapter = AiCliAdapters.Find(adapterId);
        if (adapter is null || string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            _settingsPage.AiCliStatusMessage = "无法打开 CLI 登录终端：适配器或可执行文件不可用。";
            return;
        }
        if (adapter.LoginClearsCredentials &&
            !await _dialogs.ConfirmAsync("CLI 登录会清除已有凭据",
                $"{adapter.Name} 的登录流程会先删除现有凭据并尝试撤销令牌；确定要打开敏感登录终端吗？", "继续登录", "取消"))
        {
            _settingsPage.AiCliStatusMessage = $"已取消 {adapter.Name} 登录。";
            return;
        }
        if (!_terminalWorkspace.CanAddTab)
        {
            ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签。");
            return;
        }
        var launch = new AppLaunchOptions
        {
            Sensitive = true,
            LoginProgram = executablePath,
            LoginArgs = adapter.LoginArgs.ToArray(),
            AiCliAdapterId = adapter.Id,
        };
        _terminalWorkspace.AddLocalTabWithOptions(launch, takePendingLaunch: false);
        FocusTerminalWorkspace();
        _settingsPage.AiCliStatusMessage = $"{adapter.Name}：已打开敏感登录终端（不记录日志/AI上下文/录制/会话恢复）。";
        ShowToast("CLI 登录终端", $"{adapter.Name} 登录终端不会进入日志、AI 上下文、录制或会话恢复。");
    }

    public void ToggleOutputLogging()
    {
        var session = _terminalWorkspace.SelectedSession;
        if (session is null) { ShowToast("输出日志", "请先打开一个终端标签。"); return; }
        if (session.IsSensitive) { ShowToast("输出日志", "敏感登录终端不记录输出日志。"); return; }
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
            var path = StartOutputLoggingForSession(session);
            ShowStatus("正在记录终端输出日志：" + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowToast("输出日志启动失败", ex.Message);
        }
    }

    private string StartOutputLoggingForSession(TerminalSessionViewModel session)
    {
        var settings = _services.Settings;
        var directory = OutputLogFilePlanner.ResolveDirectory(
            _services.DataDirectory, settings.GetString("output_log_directory"));
        var path = OutputLogFilePlanner.NextPath(directory, DateTimeOffset.Now);
        var maxBytes = Math.Clamp(settings.GetInt("output_log_max_mb"), 1, 1024) * 1024L * 1024L;
        var timestamp = settings.GetBool("output_log_timestamp");
        var keepFiles = Math.Clamp(settings.GetInt("output_log_keep_files"), 1, 32);
        session.StartOutputLogging(path, maxBytes, timestamp, keepFiles);
        AppLog.Info("output-log", $"started {path}");
        return path;
    }

    private void TryStartAutoOutputLogging(TerminalSessionViewModel session)
    {
        if (session.IsSensitive) return;
        try
        {
            if (!_services.Settings.GetBool("output_log_auto")) return;
            StartOutputLoggingForSession(session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Attoy.Core.Settings.SettingException)
        {
            AppLog.RecordException("output-log", ex, "auto start failed");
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
            if (!string.IsNullOrWhiteSpace(session.HostUserForAutofill) && !string.IsNullOrWhiteSpace(identity.Username) &&
                !string.Equals(session.HostUserForAutofill, identity.Username, StringComparison.OrdinalIgnoreCase))
                continue;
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
            var windowActive = false;
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                windowActive = _window is { IsActive: true };
            if (!windowActive && ReadSettingBool("notifications_enabled", true))
            {
                LastNotificationText = "终端等待密码输入";
                _notifier.Notify("Attoy · 等待输入密码", "终端会话正在等待密码输入，请返回应用窗口继续。");
            }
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

    public void ToggleRecording() => ToggleRecordingFormat(".cast");

    public void ToggleMottyrecRecording() => ToggleRecordingFormat(".mottyrec");

    private void ToggleRecordingFormat(string extension)
    {
        var session = _terminalWorkspace.SelectedSession;
        if (session is null) { ShowToast("终端录制", "请先打开一个终端标签。"); return; }
        if (session.IsSensitive) { ShowToast("终端录制", "敏感登录终端不参与录制。"); return; }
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
            var path = Path.Combine(dir, $"terminal-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
            session.StartRecording(path);
            AppLog.Info("recording", $"started {path}");
            ShowStatus("正在录制终端输出：" + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast("录制启动失败", ex.Message);
        }
    }

    private void ReloadCommandCatalog()
    {
        _commandCatalogCommands = CommandCatalogStore.Load(CommandCatalogStore.PathFor(_services.DataDirectory)).ToArray();
        ShowStatus($"已加载在线命令库 {_commandCatalogCommands.Length} 条。");
    }

    public async Task ReplayRecordingFileAsync(string path)
    {
        if (_window is null || string.IsNullOrWhiteSpace(path)) return;
        try
        {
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
        await Task.CompletedTask;
    }

    public async Task ReplayRecordingAsync()
    {
        if (_window is null) return;
        try
        {
            var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开终端录制文件（.cast / .mottyrec）",
                AllowMultiple = false,
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) await ReplayRecordingFileAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
        if (!_terminalWorkspace.CanAddTab)
        {
            ShowToast("标签数量已达上限", $"当前窗口最多打开 {_terminalWorkspace.MaxTabs} 个标签，可在设置中调整。");
            return;
        }
        await CreateHostSessionAsync(host, addTab: true, navigateToTerminal: true);
    }

    private async Task<SshTerminalViewModel?> CreateHostSessionAsync(Host host, bool addTab, bool navigateToTerminal)
    {
        var window = _window;
        if (window is null) return null;
        if (host.Protocol != HostProtocol.Ssh)
        {
            _hostsPage.ErrorMessage = $"协议 {host.Protocol} 的连接后端尚未接入，目前仅支持 SSH。";
            return null;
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
        if (credentials is null) return null;

        string? privateKeyData = null;
        string? keyPassphrase = null;
        string? certificateData = null;
        if (!string.IsNullOrEmpty(credentials.KeychainEntryId))
        {
            if (!vaultAvailable) { _hostsPage.ErrorMessage = "保险库已锁定，无法读取密钥链私钥。"; return null; }
            try
            {
                var secret = KeychainValidator.ParseSecret(vault!.GetSecret(KeychainValidator.VaultName(credentials.KeychainEntryId)));
                if (secret is null) { _hostsPage.ErrorMessage = "无法读取密钥链中的私钥。"; return null; }
                privateKeyData = secret.PrivateKey;
                keyPassphrase = secret.Passphrase;
                certificateData = _services.Keychain.Get(credentials.KeychainEntryId)?.Certificate;
            }
            catch (Attoy.Security.VaultException ex)
            {
                _hostsPage.ErrorMessage = "读取密钥链私钥失败：" + ex.Message;
                return null;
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
        var effectiveHost = host;
        if (string.IsNullOrWhiteSpace(host.StartFolder))
        {
            var remembered = _rememberedDirectories.Get(host.Id);
            if (!string.IsNullOrWhiteSpace(remembered)) effectiveHost = host with { StartFolder = remembered };
        }
        try
        {
            var planner = new SshConnectionPlanner(_services, VerifyHostKeyAsync, promptHandler, batchHandler);
            options = planner.Plan(
                effectiveHost,
                new SshConnectionCredentials(credentials.Password, credentials.IdentityFile, effectivePassphrase, credentials.UseAgent,
                    privateKeyData, host.AuthMethod == HostAuthMethod.KerberosGssapi, certificateData),
                stage => terminal?.ReportStage(stage));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            _hostsPage.ErrorMessage = ex.Message;
            return null;
        }
        terminal = new SshTerminalViewModel(effectiveHost, options, _terminalWorkspace.Preferences, loginPassword);
        if (addTab)
        {
            _terminalWorkspace.AddTab(terminal);
            if (navigateToTerminal)
            {
                foreach (var item in NavItems) item.IsSelected = item.Id == "terminal";
                CurrentPage = _terminalWorkspace;
                CurrentPageTitle = _terminalWorkspace.Title;
                CurrentPageSubtitle = _terminalWorkspace.Subtitle;
            }
        }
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
        return terminal;
    }

    private static bool IsOtpPrompt(string? text) => OtpPromptHelper.IsOtpPrompt(text);

    private static bool TryComputeOtp(string secret, out string code) =>
        OtpPromptHelper.TryCompute(secret, DateTimeOffset.UtcNow, out code);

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

    public void Dispose()
    {
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        if (_ownsSessionState && _sessionPersistenceEnabled) PersistSessionState();
        _sessionPersistenceEnabled = false;
        _services.Store.Changed -= OnStoreChanged;
        _terminalWorkspace.FilePanel.TransferQueue.ItemFailed -= OnTransferFailed;
        _mcpServerHost?.Dispose();
        _webService.Dispose();
        _syncDebounceTimer?.Stop();
        _toastTimer?.Stop();
        foreach (var window in _processWindows.Values.ToList())
        {
            try { window.Close(); } catch (Exception) { }
        }
        _processWindows.Clear();
        try { _transferCenterWindow?.Close(); } catch (Exception) { }
        _transferCenterWindow = null;
        foreach (var window in _detachedPanelWindows.Values.ToList())
        {
            try { window.Close(); } catch (Exception) { }
        }
        _detachedPanelWindows.Clear();
        try { _sideTransferViewModel?.Dispose(); } catch (Exception) { }
        _sideTransferViewModel = null;
        try { _sideAiToolHost?.Dispose(); } catch (Exception) { }
        _sideAiToolHost = null;
        _terminalWorkspace.CloseAll();
        _sessionLogs.EndAll();
        _terminalWorkspace.MonitorPanel.Dispose();
        _monitorPage.Dispose();
        _forwardManager.Dispose();
    }
}
