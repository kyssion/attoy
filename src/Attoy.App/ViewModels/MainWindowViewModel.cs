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

public sealed record PaletteItem(string Title, string Subtitle, string Kind, Action Execute, string? SearchText = null);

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
    private NotesPanelViewModel? _sideNotesPage;
    private NotesPanelViewModel? _notesPage;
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
    private readonly UpdateService _updates;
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
    private MainWindowNotificationCoordinator _notifications = null!;
    private MainWindowTriggerCoordinator _triggers = null!;
    private MainWindowTerminalActionCoordinator _terminalActions = null!;
    private MainWindowWorkspaceTemplateCoordinator _workspaceTemplates = null!;

    public MainWindowViewModel(AppServices services, AppLaunchOptions? launch = null,
        ISystemNotifier? notifier = null, TimeProvider? time = null, UpdateService? updateService = null,
        bool ownsSessionState = true)
    {
        _services = services;
        _launch = launch;
        try { LocalizationManager.Instance.SetLanguage(services.Settings.GetString("language")); }
        catch (Exception) { LocalizationManager.Instance.SetLanguage("zh-CN"); }
        TaskCenter = new BackgroundTaskCenterViewModel(services.BackgroundTasks, () => Select("monitor"), action =>
        {
            if (Application.Current is null || Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action);
        });
        _dialogs = new AvaloniaDialogService(() => _window);
        var resolvedNotifier = notifier ?? new SystemNotifier();
        var resolvedTime = time ?? TimeProvider.System;
        _updates = updateService ?? new UpdateService();
        _ownsSessionState = ownsSessionState;
        DataDirectory = services.DataDirectory;
        NavItems =
        [
            new NavItem { Id = "hosts", Title = Localization.TCurrent("nav.hosts"), Glyph = "🖥" },
            new NavItem { Id = "terminal", Title = Localization.TCurrent("nav.terminal"), Glyph = ">_" },
            new NavItem { Id = "workspaces", Title = Localization.TCurrent("nav.workspaces"), Glyph = "🗂" },
            new NavItem { Id = "monitor", Title = Localization.TCurrent("nav.monitor"), Glyph = "📈" },
            new NavItem { Id = "session-logs", Title = Localization.TCurrent("nav.session-logs"), Glyph = "🧾" },
            new NavItem { Id = "keychain", Title = Localization.TCurrent("nav.keychain"), Glyph = "🔑" },
            new NavItem { Id = "proxies", Title = Localization.TCurrent("nav.proxies"), Glyph = "🧭" },
            new NavItem { Id = "proxy-profiles", Title = Localization.TCurrent("nav.proxy-profiles"), Glyph = "🌐" },
            new NavItem { Id = "forwards", Title = Localization.TCurrent("nav.forwards"), Glyph = "🔀" },
            new NavItem { Id = "known-hosts", Title = Localization.TCurrent("nav.known-hosts"), Glyph = "🛡" },
            new NavItem { Id = "snippets", Title = Localization.TCurrent("nav.snippets"), Glyph = "⚡" },
            new NavItem { Id = "notes", Title = Localization.TCurrent("nav.notes"), Glyph = "📝" },
            new NavItem { Id = "settings", Title = Localization.TCurrent("nav.settings"), Glyph = "⚙" },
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
        _settingsPage.About.DiagnosticsPreviewRequested += () => _settingsPage.About.SetDiagnosticsPreview(DiagnosticsService.CreateReport(_services, maxLogLines: 80));
        _settingsPage.ClearCommandHistoryRequested += ClearCommandHistory;
        _settingsPage.ClearSessionLogsRequested += ClearSessionLogs;
        _settingsPage.ClearFinishedTransfersRequested += ClearFinishedTransfers;
        _settingsPage.SftpSettingsChanged += ApplySftpSettings;
        _settingsPage.HighlightRulesChanged += () => _triggers.ApplyHighlightRules();
        _settingsPage.TriggerRulesChanged += () => _triggers.ApplyTriggerRules();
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
            Highlighter = HighlightRuleService.Create(services.Highlights.List(), MainWindowTriggerCoordinator.ReadDisabledHighlightBuiltins(services)),
            TriggerEngine = TriggerRuleService.Create(services.Triggers.List()),
        };
        _notifications = new MainWindowNotificationCoordinator(resolvedNotifier, resolvedTime, _terminalWorkspace, ShowToast, ReadSettingBool, FocusNotificationTarget);
        _triggers = new MainWindowTriggerCoordinator(services, _terminalWorkspace, ShowToast, ShowStatus, ReadSettingBool,
            text => _notifications.LastNotificationText = text, _notifications.NotifyWithFocus,
            uri => { if (_window is not null) _ = _window.Launcher.LaunchUriAsync(uri); });
        _terminalActions = new MainWindowTerminalActionCoordinator(services, _terminalWorkspace, () => _window, _dialogs,
            ShowToast, ShowStatus, ReadSettingBool, text => _notifications.LastNotificationText = text, _notifications.NotifyWithFocus);
        _workspaceTemplates = new MainWindowWorkspaceTemplateCoordinator(services, _terminalWorkspace, _workspacesPage, () => _window, _dialogs,
            CreateHostSessionAsync, ShowToast, ShowStatus, FocusTerminalWorkspace);
        _terminalWorkspace.SidePanels.PropertyChanged += (_, _) => SyncSidePanelState();
        _terminalWorkspace.ToolbarError += message => ShowToast(Localization.TCurrent("main.toast.toolbar_layout"), message);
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
        _terminalWorkspace.SessionCreated += _terminalActions.TryStartAutoOutputLogging;
        _terminalWorkspace.SessionCreated += session => session.TriggerFired += firing => _triggers.OnTriggerFired(session, firing);
        _terminalWorkspace.SessionCreated += session => session.PasswordPromptDetected += prompt => _ = _terminalActions.OnPasswordPromptDetectedAsync(session, prompt);
        _terminalWorkspace.BroadcastTargetsRequested += () => _ = _terminalActions.ChooseBroadcastTargetsAsync();
        _terminalWorkspace.SessionCreated += session => session.UserFontSizeChanged += ApplyUserFontSize;
        _terminalWorkspace.OpenDualPaneRequested += OpenFileDualPane;
        _terminalWorkspace.ProcessManagerRequested += OpenRemoteProcesses;
        _terminalWorkspace.SidePanels.ActionRequested += OnSidePanelAction;
        _terminalWorkspace.OpenTransferCenterRequested += OpenTransferCenter;
        _terminalWorkspace.NewTabPickerRequested += () => _ = ShowNewTabPickerAsync();
        _terminalWorkspace.BellRequested += _notifications.OnBellRequested;
        _terminalWorkspace.CloseBlocked += tab =>
            ShowToast(Localization.TCurrent("main.toast.tab_locked"), Localization.FormatCurrent("main.toast.tab_locked_body_format", tab.TabTitle));
        _terminalWorkspace.TabLimitReached += () =>
            ShowToast(Localization.TCurrent("main.toast.tab_limit"), Localization.FormatCurrent("main.toast.tab_limit_settings_format", _terminalWorkspace.MaxTabs));
        _terminalWorkspace.MoveTabToNewWindowRequested += state => MoveTabToNewWindowRequested?.Invoke(state);
        _settingsPage.WorkspaceSettingsChanged += ApplyWorkspaceTabSettings;
        _settingsPage.LanguageChanged += ApplyLanguage;
        _settingsPage.LocalOnlyModeChanged += ApplyNavigationPreferences;
        ApplyWorkspaceTabSettings();
        _terminalWorkspace.SessionStateChanged += OnWorkspaceSessionStateChanged;
        _monitorPage = new MonitorPageViewModel(() => _terminalWorkspace.AllSessions, tasks: services.BackgroundTasks);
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
            ["notes"] = _notesPage = CreateNotesPage(),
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
    public BackgroundTaskCenterViewModel TaskCenter { get; }
    public CommandRegistry Commands { get; } = new();
    public TerminalWorkspaceViewModel Workspace => _terminalWorkspace;
    public SidePanelController SidePanels => _terminalWorkspace.SidePanels;
    public ForwardManager Forwards => _forwardManager;
    public string Version => AppVersion.Value;
    public string DataDirectory { get; }
    public ObservableCollection<NavItem> NavItems { get; }
    [ObservableProperty] private PageViewModel _currentPage;
    [ObservableProperty] private string _currentPageTitle = Localization.TCurrent("nav.hosts");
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
    public string LastNotificationText => _notifications.LastNotificationText;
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
            : Localization.TCurrent("main.no_active_ssh"),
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
            _settingsPage.SetMcpStatus(Localization.FormatCurrent("main.status.mcp_read_failed_format", ex.Message), false);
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
                    if (_terminalWorkspace.Tabs.Any(tab => tab.Panes.Any(pane => pane.Sessions.OfType<SshTerminalViewModel>().Any(ssh => ssh.HostId == host.Id))))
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
        ShowToast(Localization.TCurrent("main.toast.backup_imported"), Localization.TCurrent("main.toast.backup_imported_body"));
    }

    private void OnSyncCompleted()
    {
        RefreshAfterDataChange();
        ShowStatus(Localization.TCurrent("main.status.sync_completed"));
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
        _triggers.ApplyTriggerRules();
        _triggers.ApplyHighlightRules();
        ApplyPrivacyMask();
        _hostsPage.RefreshFromStore();
        _snippetsPage.RefreshFromStore();
        _notesPage?.RefreshFromStore();
        if (_sideNotesPage is not null && !ReferenceEquals(_sideNotesPage, _notesPage)) _sideNotesPage.RefreshFromStore();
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
            ShowToast(Localization.TCurrent("main.toast.update_available"), Localization.FormatCurrent("main.toast.update_available_body_format", latest.Tag, Version));
            if (!silent) _notifications.LastNotificationText = result.Message;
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
            var paneLists = new List<IReadOnlyList<TerminalSessionViewModel>>();
            var activeTabIndexes = new List<int>();
            var created = new List<TerminalSessionViewModel>();
            foreach (var pane in tabState.Panes)
            {
                var paneTabStates = pane.Tabs is { Count: > 0 } ? pane.Tabs : [pane];
                var paneSessions = new List<TerminalSessionViewModel>();
                foreach (var paneTab in paneTabStates)
                {
                    var session = (factory ?? CreateRestoredSession)(paneTab with { Tabs = null, ActiveTabIndex = 0 });
                    if (session is null) continue;
                    if (!string.IsNullOrWhiteSpace(paneTab.Title)) session.Rename(paneTab.Title);
                    paneSessions.Add(session);
                    created.Add(session);
                }
                if (paneSessions.Count == 0) continue;
                paneLists.Add(paneSessions);
                activeTabIndexes.Add(Math.Clamp(pane.ActiveTabIndex, 0, paneSessions.Count - 1));
            }
            if (paneLists.Count == 0) continue;
            var orientation = string.Equals(tabState.SplitOrientation, nameof(SplitOrientation.Rows), StringComparison.OrdinalIgnoreCase)
                ? SplitOrientation.Rows
                : SplitOrientation.Columns;
            var activeIndex = Math.Clamp(tabState.ActivePaneIndex, 0, paneLists.Count - 1);
            var layout = Enum.TryParse<TerminalPaneLayout>(tabState.Layout, ignoreCase: true, out var parsedLayout)
                ? parsedLayout
                : TerminalPaneLayout.Automatic;
            _terminalWorkspace.RestoreTab(paneLists, activeTabIndexes, activeIndex, orientation, tabState.IsMaximized,
                tabState.ColorTag, tabState.IsLocked, select: false, tabState.ColumnRatio, tabState.RowRatio,
                layout, tabState.GridColumns);
            foreach (var session in created)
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
        var body = Localization.FormatCurrent("main.transfer.failed_body_format", item.DirectionText, item.Name, item.ErrorMessage);
        _notifications.LastNotificationText = body;
        ShowToast(Localization.TCurrent("main.toast.transfer_failed"), body);
        if (ReadSettingBool("notifications_enabled", true))
            _notifications.NotifyWithFocus(Localization.TCurrent("main.notify.transfer_failed_title"), body, null);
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
            ShowToast(Localization.TCurrent("main.toast.deploy_key"), Localization.TCurrent("main.toast.deploy_key_no_ssh"));
            return;
        }
        try
        {
            var sftp = await ssh.GetSftpAsync();
            var count = await AuthorizedKeysDeployer.AppendAsync(sftp, item.PublicKey);
            _keychainPage.StatusMessage = Localization.FormatCurrent("main.keychain.deployed_format", ssh.Subtitle, count);
            ShowToast(Localization.TCurrent("main.toast.deploy_key_success"), Localization.FormatCurrent("main.toast.deploy_key_success_body_format", ssh.Subtitle));
        }
        catch (Exception ex)
        {
            _keychainPage.ErrorMessage = Localization.FormatCurrent("main.keychain.deploy_failed_format", ex.Message);
        }
    }

    private async Task StartForwardAsync(Attoy.Core.Forwards.ForwardRule rule)
    {
        var session = FindConnectedSsh(rule.HostId);
        if (session is null)
        {
            _forwardManager.MarkWaiting(rule.Id, Localization.TCurrent("main.forward.waiting_ssh"));
            return;
        }
        await _forwardManager.StartAsync(rule, session.Session);
    }

    private SshTerminalViewModel? FindConnectedSsh(string hostId)
    {
        if (_terminalWorkspace.SelectedTab is { } selected)
        {
            var active = selected.Panes.SelectMany(pane => pane.Sessions).OfType<SshTerminalViewModel>()
                .FirstOrDefault(ssh => ssh.HostId == hostId && ssh.IsConnected);
            if (active is not null) return active;
        }
        return _terminalWorkspace.Tabs
            .SelectMany(tab => tab.Panes.SelectMany(pane => pane.Sessions))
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
            var dialog = new VaultPasswordDialog(mode, error, Localization.TCurrent("main.dialog.app_lock"));
            var result = await dialog.ShowDialog<VaultPasswordSubmission?>(window);
            if (result is null) return;
            try
            {
                if (hasPassword)
                {
                    if (!_services.Lock.ChangePassword(result.CurrentPassword ?? string.Empty, result.NewPassword!))
                    {
                        error = Localization.TCurrent("main.error.app_lock_wrong");
                        continue;
                    }
                }
                else
                {
                    _services.Lock.SetPassword(result.NewPassword!);
                }
                _settingsPage.RefreshAppLockState();
                _settingsPage.StatusMessage = Localization.TCurrent(hasPassword ? "main.status.app_lock_changed" : "main.status.app_lock_set");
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
        if (!await _dialogs.ConfirmAsync(Localization.TCurrent("main.dialog.remove_app_lock"), Localization.TCurrent("main.dialog.remove_app_lock_message"), Localization.TCurrent("main.dialog.remove_action"), Localization.TCurrent("common.cancel"))) return;
        _services.Lock.ClearPassword();
        IsAppLocked = false;
        _settingsPage.RefreshAppLockState();
        _settingsPage.StatusMessage = Localization.TCurrent("main.status.app_lock_removed");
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
            throw new InvalidOperationException(Localization.TCurrent("main.ai_attachment.need_ssh"));
        var attachment = item.Attachment;
        var remoteDir = await _dialogs.PromptTextAsync(Localization.TCurrent("main.ai_attachment.prompt_dir"), "./attoy-uploads");
        if (remoteDir is null) return null;
        remoteDir = remoteDir.Trim();
        if (remoteDir.Length == 0) throw new InvalidOperationException(Localization.TCurrent("main.ai_attachment.dir_required"));
        var confirmed = await _dialogs.ConfirmAsync(Localization.TCurrent("main.ai_attachment.confirm_title"),
            Localization.FormatCurrent("main.ai_attachment.confirm_message_format", attachment.Name, attachment.SizeBytes, remoteDir),
            Localization.TCurrent("main.ai_attachment.upload_action"), Localization.TCurrent("common.cancel"));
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
            return Localization.FormatCurrent("main.ai_attachment.uploaded_format", attachment.Name, remotePath);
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
            _settingsPage.StatusMessage = Localization.TCurrent("main.status.command_history_cleared");
            ShowStatus(_settingsPage.StatusMessage);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("privacy", ex);
            _settingsPage.StatusMessage = Localization.FormatCurrent("main.status.command_history_clear_failed_format", ex.Message);
        }
    }

    public void ClearSessionLogs()
    {
        try
        {
            _services.SessionLogs.Clear();
            _sessionLogsPage.Refresh();
            _settingsPage.StatusMessage = Localization.TCurrent("main.status.session_logs_cleared");
            ShowStatus(_settingsPage.StatusMessage);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("privacy", ex);
            _settingsPage.StatusMessage = Localization.FormatCurrent("main.status.session_logs_clear_failed_format", ex.Message);
        }
    }

    public void ClearFinishedTransfers()
    {
        try
        {
            _terminalWorkspace.FilePanel.TransferQueue.ClearFinished();
            _settingsPage.StatusMessage = Localization.TCurrent("main.status.transfer_history_cleared");
            ShowStatus(_settingsPage.StatusMessage);
        }
        catch (Exception ex)
        {
            AppLog.RecordException("privacy", ex);
            _settingsPage.StatusMessage = Localization.FormatCurrent("main.status.transfer_history_clear_failed_format", ex.Message);
        }
    }

    public void ExportDiagnostics()
    {
        try
        {
            var path = DiagnosticsService.WriteReport(_services);
            _settingsPage.StatusMessage = Localization.FormatCurrent("main.status.diagnostics_exported_format", path);
            ShowStatus(Localization.FormatCurrent("main.status.diagnostics_exported_format", path));
        }
        catch (Exception ex)
        {
            AppLog.RecordException("diagnostics", ex);
            _settingsPage.StatusMessage = Localization.FormatCurrent("main.status.diagnostics_export_failed_format", ex.Message);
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
        AppLockError = Localization.TCurrent("main.error.app_lock_wrong_short");
        return false;
    }

    public event Action<NotesPanelViewModel>? NotesWindowRequested;
    public event Action? NewWindowRequested;
    public event Action<SessionTabState>? MoveTabToNewWindowRequested;
    public event Action? ExitRequested;

    private NotesPanelViewModel CreateNotesPage()
    {
        var page = new NotesPanelViewModel(_services.Notes, _services.Hosts, dataDirectory: _services.DataDirectory);
        page.OpenIndependentWindowRequested += () => NotesWindowRequested?.Invoke(page);
        return page;
    }

    private void OpenNoteFromPalette(string id)
    {
        Select("notes");
        var page = _notesPage;
        if (page is null) return;
        page.Reload();
        page.SelectNoteById(id);
    }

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
            case NewTabSelectionKind.QuickConnect when selection.QuickHost is not null:
                await ConnectToHostAsync(selection.QuickHost);
                break;
            case NewTabSelectionKind.Host when selection.Host is not null:
                await ConnectToHostAsync(selection.Host);
                break;
            default:
                if (!_terminalWorkspace.CanAddTab) { ShowToast(Localization.TCurrent("main.toast.tab_limit"), Localization.FormatCurrent("main.toast.tab_limit_settings_format", _terminalWorkspace.MaxTabs)); break; }
                _terminalWorkspace.AddLocalTab(selection.ShellId);
                FocusTerminalWorkspace();
                break;
        }
    }

    public void ToggleBroadcastInput()
    {
        _terminalWorkspace.IsBroadcastInput = !_terminalWorkspace.IsBroadcastInput;
        ShowToast(Localization.TCurrent("main.toast.broadcast_title"), Localization.TCurrent(_terminalWorkspace.IsBroadcastInput ? "main.toast.broadcast_on" : "main.toast.broadcast_off"));
    }

    public void ToggleSelectedTabLocked()
    {
        if (_terminalWorkspace.SelectedTab is not { } tab) return;
        var next = !tab.IsLocked;
        _terminalWorkspace.SetTabLocked(tab, next);
        ShowToast(Localization.TCurrent(next ? "main.toast.tab_locked" : "main.toast.tab_unlocked"), tab.TabTitle);
    }

    public void ToggleSelectedTabBellCleared()
    {
        if (_terminalWorkspace.SelectedTab is { } tab) tab.HasBellAlert = false;
    }

    public void CloseOtherTabs()
    {
        if (_terminalWorkspace.SelectedTab is not { } tab) return;
        var closed = _terminalWorkspace.CloseOtherTabs(tab);
        ShowStatus(Localization.FormatCurrent("main.status.closed_other_tabs_format", closed));
    }

    public void CloseTabsToRight()
    {
        if (_terminalWorkspace.SelectedTab is not { } tab) return;
        var closed = _terminalWorkspace.CloseTabsToRight(tab);
        ShowStatus(Localization.FormatCurrent("main.status.closed_right_tabs_format", closed));
    }

    public void SetSelectedTabColor(string? color)
    {
        if (_terminalWorkspace.SelectedTab is { } tab) _terminalWorkspace.SetTabColor(tab, color);
    }

    private bool ReadSettingBool(string key, bool fallback)
    {
        try { return _services.Settings.GetBool(key); }
        catch (Exception) { return fallback; }
    }

    public Task SendSnippetAsync(Snippet snippet) => _terminalActions.SendSnippetAsync(snippet);

    public Task OpenWorkspaceTemplateAsync(WorkspaceTemplate template,
        Func<WorkspaceTerminal, Task<TerminalSessionViewModel?>>? factory = null) =>
        _workspaceTemplates.OpenWorkspaceTemplateAsync(template, factory);

    /// <summary>Builds a template from the current non-sensitive tabs/panes without saving it.</summary>
    public WorkspaceTemplate? CaptureCurrentWorkspaceTemplate(string name, out string error) =>
        _workspaceTemplates.CaptureCurrentWorkspaceTemplate(name, out error);

    public WorkspaceTemplate? SaveCurrentWorkspaceTemplate(string name, out string error) =>
        _workspaceTemplates.SaveCurrentWorkspaceTemplate(name, out error);

    private Task CaptureCurrentWorkspaceAsync() => _workspaceTemplates.CaptureCurrentWorkspaceAsync();

    public string? GetCurrentAiTerminalContext() =>
        _terminalWorkspace.SelectedSession is { IsSensitive: false } session ? session.Engine.GetScreenText() : null;

    public IReadOnlyList<AiMentionTarget> GetAiMentionTargets()
    {
        var list = _terminalWorkspace.Tabs
            .SelectMany(tab => tab.Panes.SelectMany(pane => pane.Sessions.Select(session => (pane, session))))
            .Where(item => !item.session.IsSensitive)
            .Select(item => new AiMentionTarget(
                item.session.SessionKey,
                item.session.Title,
                item.session is SshTerminalViewModel ? Localization.TCurrent("main.ai_context.ssh") : Localization.TCurrent("main.ai_context.local")))
            .ToList();
        foreach (var title in AiNoteContextProvider.ListNoteTitles(_services.Store))
            list.Add(new AiMentionTarget("note:" + title, "note:" + title, Localization.TCurrent("main.ai_context.note")));
        return list;
    }

    public string? GetAiMentionContext(string sessionId) =>
        _terminalWorkspace.AllSessions
            .FirstOrDefault(session => string.Equals(session.SessionKey, sessionId, StringComparison.Ordinal) && !session.IsSensitive)?
            .Engine.GetScreenText();

    private async Task RefreshCliAuthAfterLoginAsync(string adapterId, string executablePath)
    {
        var result = await _settingsPage.Ai.RefreshCliAuthAsync(adapterId, executablePath);
        var name = AiCliAdapters.Find(adapterId)?.Name ?? adapterId;
        ShowToast(Localization.FormatCurrent("main.toast.cli_login_status_format", name), result.Message);
    }

    public async Task OpenCliLoginTerminalAsync(string adapterId, string executablePath)
    {
        var adapter = AiCliAdapters.Find(adapterId);
        if (adapter is null || string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            _settingsPage.Ai.AiCliStatusMessage = Localization.TCurrent("main.ai.cli_login_no_binary");
            return;
        }
        if (adapter.LoginClearsCredentials &&
            !await _dialogs.ConfirmAsync(Localization.TCurrent("main.dialog.cli_login_clear_credentials"),
                Localization.FormatCurrent("main.dialog.cli_login_clear_credentials_message_format", adapter.Name),
                Localization.TCurrent("main.dialog.continue_login"), Localization.TCurrent("common.cancel")))
        {
            _settingsPage.Ai.AiCliStatusMessage = Localization.FormatCurrent("main.ai.cli_login_cancelled_format", adapter.Name);
            return;
        }
        if (!_terminalWorkspace.CanAddTab)
        {
            ShowToast(Localization.TCurrent("main.toast.tab_limit"), Localization.FormatCurrent("main.toast.tab_limit_simple_format", _terminalWorkspace.MaxTabs));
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
        _settingsPage.Ai.AiCliStatusMessage = Localization.FormatCurrent("main.ai.cli_login_opened_format", adapter.Name);
        ShowToast(Localization.TCurrent("main.toast.cli_login_terminal"), Localization.FormatCurrent("main.toast.cli_login_terminal_body_format", adapter.Name));
    }

    public void ToggleOutputLogging() => _terminalActions.ToggleOutputLogging();

    public IReadOnlyList<AutofillCandidate> ResolveAutofillCandidates(TerminalSessionViewModel session, string promptText) =>
        _terminalActions.ResolveAutofillCandidates(session, promptText);

    public Task OnPasswordPromptDetectedAsync(TerminalSessionViewModel session, string promptText) =>
        _terminalActions.OnPasswordPromptDetectedAsync(session, promptText);

    public Task ChooseBroadcastTargetsAsync() => _terminalActions.ChooseBroadcastTargetsAsync();

    public void OpenRemoteProcesses()
    {
        if (_window is null) return;
        if (_terminalWorkspace.SelectedSession is not SshTerminalViewModel { IsConnected: true } ssh)
        {
            ShowToast(Localization.TCurrent("main.toast.remote_processes"), Localization.TCurrent("main.toast.remote_processes_no_ssh"));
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

    public void OpenCommandHistory() => _terminalActions.OpenCommandHistory();

    public void OpenCommandCompletion() => _terminalActions.OpenCommandCompletion();

    public void ToggleRecording() => _terminalActions.ToggleRecording();

    public void ToggleMottyrecRecording() => _terminalActions.ToggleMottyrecRecording();

    private void ReloadCommandCatalog()
    {
        _commandCatalogCommands = CommandCatalogStore.Load(CommandCatalogStore.PathFor(_services.DataDirectory)).ToArray();
        ShowStatus(Localization.FormatCurrent("main.status.command_catalog_loaded_format", _commandCatalogCommands.Length));
    }

    public Task ReplayRecordingFileAsync(string path) => _terminalActions.ReplayRecordingFileAsync(path);

    public Task ReplayRecordingAsync() => _terminalActions.ReplayRecordingAsync();

    public Task CopyLastCommandBlockToClipboardAsync() => _terminalActions.CopyLastCommandBlockToClipboardAsync();

    public void ShowStatus(string message)
    {
        StatusMessage = message;
        IsStatusVisible = !string.IsNullOrEmpty(message);
    }

    public void NewLocalTerminalShortcut()
    {
        if (!_terminalWorkspace.CanAddTab) { ShowToast(Localization.TCurrent("main.toast.tab_limit"), Localization.FormatCurrent("main.toast.tab_limit_settings_format", _terminalWorkspace.MaxTabs)); return; }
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
            ShowToast(Localization.TCurrent("main.toast.tab_limit"), Localization.FormatCurrent("main.toast.tab_limit_settings_format", _terminalWorkspace.MaxTabs));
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
            _hostsPage.ErrorMessage = Localization.FormatCurrent("main.error.protocol_unsupported_format", host.Protocol);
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
            if (!vaultAvailable) { _hostsPage.ErrorMessage = Localization.TCurrent("main.error.vault_locked_keychain"); return null; }
            try
            {
                var secret = KeychainValidator.ParseSecret(vault!.GetSecret(KeychainValidator.VaultName(credentials.KeychainEntryId)));
                if (secret is null) { _hostsPage.ErrorMessage = Localization.TCurrent("main.error.keychain_private_key_missing"); return null; }
                privateKeyData = secret.PrivateKey;
                keyPassphrase = secret.Passphrase;
                certificateData = _services.Keychain.Get(credentials.KeychainEntryId)?.Certificate;
            }
            catch (Attoy.Security.VaultException ex)
            {
                _hostsPage.ErrorMessage = Localization.FormatCurrent("main.error.keychain_read_failed_format", ex.Message);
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
                _settingsPage.StatusMessage = Localization.TCurrent("main.status.vault_unlocked_master");
                return;
            }
            catch (Attoy.Security.VaultLockedException)
            {
                error = Localization.TCurrent("main.error.master_password_wrong");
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
                    ? Localization.TCurrent("main.status.master_password_changed")
                    : Localization.TCurrent("main.status.master_password_set");
                return;
            }
            catch (Attoy.Security.VaultLockedException)
            {
                error = Localization.TCurrent(change ? "main.error.current_master_password_wrong" : "main.error.vault_not_unlocked_master");
                if (!change) return;
            }
            catch (Exception ex) when (ex is Attoy.Security.VaultException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                error = Localization.FormatCurrent("main.error.operation_failed_format", ex.Message);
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
            _settingsPage.StatusMessage = Localization.TCurrent("main.status.master_password_removed");
        }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or IOException or UnauthorizedAccessException)
        {
            _settingsPage.RefreshVaultState();
            _settingsPage.StatusMessage = Localization.FormatCurrent("main.status.master_password_remove_failed_format", ex.Message);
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
        TaskCenter.Dispose();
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
