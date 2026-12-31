using System.Collections.ObjectModel;
using Attoy.App.Services;
using System.Text;
using System.Text.Json;
using Attoy.Core.Highlights;
using Attoy.Ai;
using Attoy.Core.Identities;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
using Attoy.Infrastructure.Storage;
using Attoy.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record ThemeOption(string Value, string Label);
public sealed record TerminalSchemeOption(string Value, string Label);
public sealed record FontSizeOption(int Value, string Label);
public sealed record ScrollbackOption(int Value, string Label);
public sealed record CursorShapeOption(string Value, string Label);
public sealed record SettingCategory(string Id, string Title, string Glyph, string Keywords);
public sealed record SettingSearchItem(string Title, string CategoryId, string? Subpage, string Keywords, string? Key = null);
public sealed partial class SidebarPageItem : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public bool CanHide { get; init; } = true;
    [ObservableProperty] private bool _isVisible = true;
    internal Action<SidebarPageItem>? Changed;
    partial void OnIsVisibleChanged(bool value) => Changed?.Invoke(this);
}
public sealed record AiProviderKindOption(AiProviderKind Value, string Label);
public sealed record AiReasoningOption(string Value, string Label);
public sealed record AiCliAdapterOption(string Id, string Name, string Program, string Description);
public sealed record AiCliAdapterStatusItem(
    string Id,
    string Name,
    string Program,
    string ExecutablePath,
    bool Installed,
    string AuthLabel)
{
    public string StatusText => Installed
        ? Localization.FormatCurrent("settings.cli.discovered_format", ExecutablePath)
        : Localization.TCurrent("settings.cli.not_installed");
    public string Summary => Installed
        ? Localization.FormatCurrent("settings.cli.summary_installed_format", StatusText, AuthLabel)
        : $"{StatusText} · {AuthLabel}";
}
public sealed record AiProviderItem(AiProvider Provider)
{
    public string Id => Provider.Id;
    public string Name => Provider.Name;
    public string Summary => Provider.Kind == AiProviderKind.LocalCli
        ? Localization.FormatCurrent("settings.ai.local_cli_summary_format",
            AiCliAdapters.Find(Provider.CliAdapterId)?.Name ?? Provider.CliAdapterId,
            string.IsNullOrWhiteSpace(Provider.CliPath) ? Localization.TCurrent("settings.ai.auto_find_cli") : Provider.CliPath,
            Provider.Model)
        : $"{Provider.Kind} · {Provider.Model} · {Provider.Endpoint}" +
          (string.IsNullOrWhiteSpace(Provider.ReasoningEffort) ? string.Empty : Localization.FormatCurrent("settings.ai.reasoning_suffix_format", Provider.ReasoningEffort));
}
public sealed record ShortcutBindingItem(string CommandId, string Title, string Category, string Gesture, string DefaultGesture)
{
    public string GestureDisplay => string.IsNullOrEmpty(Gesture) ? Localization.TCurrent("settings.shortcut.unbound") : Gesture;
    public string DefaultDisplay => string.IsNullOrEmpty(DefaultGesture) ? Localization.TCurrent("settings.shortcut.none") : DefaultGesture;
}
public sealed record ShortcutHelp(string Keys, string Action);
public sealed record ParallelOption(int Value, string Label);
public sealed record ConflictPolicyUiOption(string Value, string Label);
public sealed record SubpageOption(string Value, string Label);
public sealed record IdentityListItem(Identity Identity)
{
    public string Id => Identity.Id;
    public string Name => Identity.Name;
    public string Username => Identity.Username;
    public string Summary => string.IsNullOrEmpty(Identity.Username) ? Identity.Name : $"{Identity.Name} · {Identity.Username}";
}
public sealed record AutofillIdentityOption(string Value, string Label);
public sealed record AutofillActionOption(AutofillActionKind Value, string Label);
public sealed record AutofillRuleItem(AutofillRule Rule, string IdentityLabel)
{
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string Summary
    {
        get
        {
            var state = Rule.Enabled ? Localization.TCurrent("settings.autofill.enabled") : Localization.TCurrent("settings.autofill.disabled");
            var scope = string.IsNullOrEmpty(Rule.Scope)
                ? Localization.TCurrent("settings.autofill.scope_all")
                : Localization.FormatCurrent("settings.autofill.scope_format", Rule.Scope);
            var confirm = Rule.SendWithoutConfirm
                ? Localization.TCurrent("settings.autofill.send_without_confirm")
                : Localization.TCurrent("settings.autofill.send_with_confirm");
            return Localization.FormatCurrent("settings.autofill.summary_base_format", Rule.Action, Rule.Priority, state) + scope + confirm;
        }
    }
    public string Detail => $"{(string.IsNullOrEmpty(Rule.Pattern) ? Localization.TCurrent("settings.autofill.any_prompt") : Rule.Pattern)} → {IdentityLabel}" +
        (string.IsNullOrEmpty(Rule.Text) ? string.Empty : $" / {Rule.Text}");
}
public sealed record TriggerRuleItem(TriggerRule Rule)
{
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string Pattern => Rule.Pattern;
    public string Summary => Localization.FormatCurrent("settings.trigger.summary_format",
        TriggerValidator.ActionLabel(Rule.Actions[0].Kind),
        Rule.Enabled ? Localization.TCurrent("settings.autofill.enabled") : Localization.TCurrent("settings.autofill.disabled"),
        Rule.IsRegex ? Localization.TCurrent("settings.trigger.regex") : Localization.TCurrent("settings.trigger.text"),
        Rule.OncePerSession ? Localization.TCurrent("settings.trigger.once_per_session_suffix") : string.Empty);
}
public sealed record TriggerActionOption(TriggerActionKind Value, string Label);
public sealed record HighlightRuleListItem(HighlightRule Rule)
{
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string Summary => Localization.FormatCurrent("settings.highlight.summary_format",
        Rule.IsRegex ? Localization.TCurrent("settings.trigger.regex") : Localization.TCurrent("settings.trigger.text"),
        Rule.Enabled ? Localization.TCurrent("settings.autofill.enabled") : Localization.TCurrent("settings.autofill.disabled"),
        Rule.Color, Rule.Priority);
    public string Pattern => Rule.Pattern;
}

public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly ConfigStore? _store;
    private readonly Action<string> _applyTheme;
    private readonly Attoy.Security.VaultStore? _vault;
    private readonly Attoy.Security.AppLockService? _appLock;
    private readonly AiProviderCatalog? _aiProviders;
    private readonly IAiProviderClient? _aiClient;
    private CommandRegistry? _commands;
    private CommandShortcutStore? _shortcutStore;
    private Action? _applySidebar;
    private bool _loadingSidebar;
    private bool _loading;

    public SettingsPageViewModel(SettingsService settings, Action<string> applyTheme, Attoy.Security.VaultStore? vault = null, Attoy.Security.AppLockService? appLock = null, HighlightCatalog? highlights = null, TriggerCatalog? triggers = null, IdentityCatalog? identities = null, AutofillCatalog? autofill = null, AiProviderCatalog? aiProviders = null, IAiProviderClient? aiClient = null, ConfigStore? store = null, Attoy.Mcp.McpTokenStore? mcpTokens = null, Attoy.Core.Hosts.HostCatalog? hosts = null)
    {
        _settings = settings;
        _applyTheme = applyTheme;
        _vault = vault;
        _appLock = appLock;
        _aiProviders = aiProviders;
        _aiClient = aiClient;
        _store = store;
        CommandCatalog = new CommandCatalogSettingsViewModel(settings, SetSettingObject, () => DataDirectory);
        CommandCatalog.Updated += () => CommandCatalogUpdated?.Invoke();
        BackupSync = new BackupSyncSettingsViewModel(settings, vault, store, SetSettingObject, ReadStringList, () => DataDirectory, RefreshFromSettings);
        BackupSync.BackupImported += () => BackupImported?.Invoke();
        BackupSync.SyncCompleted += () => SyncCompleted?.Invoke();
        Mcp = new McpSettingsViewModel(settings, vault, mcpTokens, SetSettingObject, BackupSync.ReadVaultSecret);
        Mcp.SettingsChanged += () => McpSettingsChanged?.Invoke();
        Automation = new AutomationSettingsViewModel(settings, vault, highlights, triggers, identities, autofill, hosts,
            SetSettingObject, message => StatusMessage = message);
        Automation.HighlightRulesChanged += () => HighlightRulesChanged?.Invoke();
        Automation.TriggerRulesChanged += () => TriggerRulesChanged?.Invoke();
        var defaults = SettingsOptionCatalog.Create();
        ToastPositionOptions = defaults.ToastPositionOptions;
        ThemeOptions = defaults.ThemeOptions;
        LanguageOptions = defaults.LanguageOptions;
        ReconnectOptions = defaults.ReconnectOptions;
        UpdateChannelOptions = defaults.UpdateChannelOptions;
        TabOrientationOptions = defaults.TabOrientationOptions;
        TabDoubleClickOptions = defaults.TabDoubleClickOptions;
        CloseOnEndOptions = defaults.CloseOnEndOptions;
        FontSizeOptions = defaults.FontSizeOptions;
        ScrollbackOptions = defaults.ScrollbackOptions;
        ClipboardPolicyOptions = defaults.ClipboardPolicyOptions;
        CursorShapeOptions = defaults.CursorShapeOptions;
        ParallelOptions = defaults.ParallelOptions;
        ConflictPolicyOptions = defaults.ConflictPolicyOptions;
        Categories = new ObservableCollection<SettingCategory>(defaults.Categories.Select(c => new SettingCategory(c.Id, c.Title, c.Glyph, c.Keywords)));
        TerminalSubpageOptions = defaults.TerminalSubpageOptions;
        Shortcuts = defaults.Shortcuts;
        Theme = new ThemeSettingsViewModel(settings, SetSettingObject, applyTheme, SyncTheme, message => StatusMessage = message);
        Theme.ThemeChanged += () => ThemeChanged?.Invoke();
        Theme.TerminalSchemeChanged += () => TerminalSchemeChanged?.Invoke();
        General = new GeneralSettingsViewModel(settings, hosts, SetSettingObject, () => TerminalPreferencesChanged?.Invoke(), message => StatusMessage = message);
        About = new AboutSettingsViewModel(settings, store,
            () => DataDirectory, () => LogDirectory, SetSettingObject, SyncAllControls, applyTheme,
            KeysForCategory, () => SelectedCategory?.Id, message => StatusMessage = message);
        About.SettingsResetAll += () => SettingsResetAll?.Invoke();
        Manage = new ManageSettingsViewModel(settings, store,
            () => Categories,
            () => SelectedCategory?.Id,
            id => SelectedCategory = Categories.FirstOrDefault(c => c.Id == id),
            () => SearchQuery = string.Empty,
            value => TerminalSubpageOptions.FirstOrDefault(o => o.Value == value),
            sub => TerminalSubpage = sub,
            key => SettingEntries.FirstOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal))?.Title,
            message => StatusMessage = message,
            key => About.ResetSingleSetting(key));
        Ai = new AiSettingsViewModel(settings, vault, aiProviders, aiClient,
            defaults.AiProviderKindOptions, defaults.AiReasoningOptions, SetSettingObject,
            message => StatusMessage = message);
        Ai.OpenCliLoginRequested += (adapterId, path) => OpenCliLoginRequested?.Invoke(adapterId, path);
        _loading = true;
        var stored = settings.GetString("theme");
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == stored) ?? ThemeOptions[0];
        _selectedToastPosition = ToastPositionOptions.FirstOrDefault(o => o.Value == settings.GetString("toast_position")) ?? ToastPositionOptions[0];
        _selectedLanguage = LanguageOptions.FirstOrDefault(o => o.Value == settings.GetString("language")) ?? LanguageOptions[0];
        _selectedFontSize = FontSizeOptions.FirstOrDefault(option => option.Value == settings.GetInt("terminal_font_size"))
            ?? FontSizeOptions.First(option => option.Value == 13);
        var scrollback = settings.GetInt("terminal_scrollback");
        _selectedScrollback = ScrollbackOptions.FirstOrDefault(option => option.Value == scrollback) ?? ScrollbackOptions[1];
        _unlimitedScrollback = settings.GetBool("terminal_scrollback_unlimited");
        _copyOnSelect = settings.GetBool("terminal_copy_on_select");
        _rightClickPaste = settings.GetBool("terminal_right_click_paste");
        var clipboardPolicy = settings.GetString("terminal_clipboard");
        _selectedClipboardPolicy = ClipboardPolicyOptions.FirstOrDefault(option => option.Value == clipboardPolicy) ?? ClipboardPolicyOptions[1];
        _terminalFontFamily = settings.GetString("terminal_font_family");
        _terminalPaddingText = settings.GetInt("terminal_padding").ToString();
        double lineHeight;
        try { lineHeight = settings.Get<double>("terminal_line_height"); }
        catch (Exception) { lineHeight = 1.0; }
        _terminalLineHeightText = lineHeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var cursorShape = settings.GetString("terminal_cursor_shape");
        _selectedCursorShape = CursorShapeOptions.FirstOrDefault(option => option.Value == cursorShape) ?? CursorShapeOptions[0];
        _cursorBlink = settings.GetBool("terminal_cursor_blink");
        _intenseBold = settings.GetBool("terminal_intense_bold");
        double bgOpacity;
        try { bgOpacity = settings.Get<double>("terminal_background_opacity"); }
        catch (Exception) { bgOpacity = 1.0; }
        _terminalBackgroundOpacityText = bgOpacity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        _terminalBackgroundImage = settings.GetString("terminal_background_image");
        _localShellPath = settings.GetString("local_shell_path");
        _localShellArgs = settings.GetString("local_shell_args");
        _localShellEnv = settings.GetString("local_shell_env");
        _connectionTimeoutText = settings.GetInt("connection_timeout_seconds").ToString();
        _connectionKeepAliveText = settings.GetInt("connection_keepalive_seconds").ToString();
        _selectedReconnect = ReconnectOptions.FirstOrDefault(o => o.Value == settings.GetString("connection_reconnect")) ?? ReconnectOptions[1];
        _outboundProxyProfile = settings.GetString("outbound_proxy_profile");
        _selectedParallel = ParallelOptions.FirstOrDefault(o => o.Value == settings.GetInt("sftp_parallel")) ?? ParallelOptions[1];
        _sftpKeepTimes = settings.GetString("sftp_keep_times") == "on";
        _sftpFollow = settings.GetString("sftp_follow") == "on";
        _sftpCompressFolders = settings.GetBool("sftp_compress_folders");
        _sftpTerminalFollow = settings.GetBool("sftp_terminal_follow");
        _sftpDownloadArchive = settings.GetBool("sftp_download_archive");
        _sftpDownloadDirectory = settings.GetString("sftp_download_directory");
        _localOnlyMode = settings.GetBool("local_only_mode");
        _knownHostsAcceptNew = settings.GetBool("known_hosts_accept_new");
        _shellIntegration = settings.GetBool("shell_integration");
        _inputCompatibility = settings.GetBool("input_compatibility");
        _autoDetectLinks = settings.GetBool("terminal_auto_links");
        _terminalFollowFilePanel = settings.GetBool("terminal_follow_file_panel");
        _sessionLogInput = settings.GetBool("session_log_input");
        _sessionLogRetentionDaysText = settings.GetInt("session_log_retention_days").ToString();
        _commandHistoryEnabled = settings.GetBool("command_history_enabled");
        _outputLogAuto = settings.GetBool("output_log_auto");
        _outputLogDirectory = settings.GetString("output_log_directory");
        _outputLogTimestamp = settings.GetBool("output_log_timestamp");
        _outputLogMaxMbText = settings.GetInt("output_log_max_mb").ToString();
        _outputLogKeepFilesText = settings.GetInt("output_log_keep_files").ToString();
        _sftpPanelWidthText = settings.GetInt("sftp_panel_width").ToString();
        _filePreviewLimitText = settings.GetInt("file_preview_limit_mb").ToString();
        _sftpAutoOpen = settings.GetBool("sftp_auto_open");
        var conflictPolicy = settings.GetString("sftp_conflict_policy");
        _selectedConflictPolicy = ConflictPolicyOptions.FirstOrDefault(option => option.Value == conflictPolicy) ?? ConflictPolicyOptions[0];
        _notificationsEnabled = settings.GetBool("notifications_enabled");
        _bellNotifications = settings.GetBool("bell_notifications");
        _sessionRestore = settings.GetBool("session_restore");
        _trayEnabled = settings.GetBool("tray_enabled");
        _closeToTray = settings.GetBool("close_to_tray");
        _globalHotkey = settings.GetString("global_hotkey_show");
        _selectedUpdateChannel = UpdateChannelOptions.FirstOrDefault(o => o.Value == settings.GetString("update_channel")) ?? UpdateChannelOptions[0];
        _updateAutoCheck = settings.GetBool("update_auto_check");
        _maxTabsText = settings.GetInt("max_tabs").ToString();
        _tabHoverSwitch = settings.GetBool("tab_hover_switch");
        _selectedTabOrientation = TabOrientationOptions.FirstOrDefault(o => o.Value == settings.GetString("tab_orientation")) ?? TabOrientationOptions[0];
        _selectedTabDoubleClick = TabDoubleClickOptions.FirstOrDefault(o => o.Value == settings.GetString("tab_double_click_action")) ?? TabDoubleClickOptions[0];
        _loading = false;
        RefreshFilteredCategories();
        _selectedCategory = Categories[0];
        _terminalSubpage = TerminalSubpageOptions[0];
        NotifyCategoryVisibility();
        RefreshVaultEntries();
        Ai.InitializeCliAdapters();
        Ai.RefreshAiProviders();
        BackupSync.RefreshControls();
        Mcp.RefreshControls();
        Ai.InitializeTransfer();
        CommandCatalog.Initialize();
        InitializeAuditSettings();
    }

    public override string Title => Localization.TCurrent("settings.title");
    public override string Subtitle => Localization.TCurrent("settings.subtitle");
    public IReadOnlyList<ThemeOption> ThemeOptions { get; private set; }
    public IReadOnlyList<ThemeOption> LanguageOptions { get; private set; }
    public IReadOnlyList<ThemeOption> ReconnectOptions { get; private set; }
    public IReadOnlyList<ThemeOption> UpdateChannelOptions { get; private set; }
    public IReadOnlyList<ThemeOption> TabOrientationOptions { get; private set; }
    public IReadOnlyList<ThemeOption> TabDoubleClickOptions { get; private set; }
    public IReadOnlyList<ThemeOption> CloseOnEndOptions { get; private set; }
    public IReadOnlyList<FontSizeOption> FontSizeOptions { get; private set; }
    public IReadOnlyList<ScrollbackOption> ScrollbackOptions { get; private set; }
    public IReadOnlyList<ThemeOption> ClipboardPolicyOptions { get; private set; }
    public IReadOnlyList<CursorShapeOption> CursorShapeOptions { get; private set; }
    public IReadOnlyList<ParallelOption> ParallelOptions { get; private set; }
    public IReadOnlyList<ConflictPolicyUiOption> ConflictPolicyOptions { get; private set; }
    public ObservableCollection<SettingCategory> Categories { get; }
    public IReadOnlyList<SubpageOption> TerminalSubpageOptions { get; private set; }
    public IReadOnlyList<ShortcutHelp> Shortcuts { get; private set; }
    public System.Collections.ObjectModel.ObservableCollection<SettingCategory> FilteredCategories { get; } = [];
    public System.Collections.ObjectModel.ObservableCollection<SettingSearchItem> FilteredSettingItems { get; } = [];
    public IReadOnlyList<SettingSearchItem> SettingEntries => SettingsSearchService.Entries;
    public string DataDirectory { get; init; } = string.Empty;
    public string Version => AppVersion.Value;
    public string LanguageValue => _settings.GetString("language");
    public string TerminalFontSize => _settings.GetInt("terminal_font_size").ToString();
    public string Scrollback => _settings.GetBool("terminal_scrollback_unlimited")
        ? Localization.TCurrent("settings.vault.unlimited")
        : _settings.GetInt("terminal_scrollback").ToString();
    public string VaultStatus
    {
        get
        {
            if (_vault is null) return Localization.TCurrent("settings.vault.unavailable");
            if (!_vault.IsUnlocked)
                return _vault.HasMasterPassword ? Localization.TCurrent("settings.vault.locked_master") : Localization.TCurrent("settings.vault.locked");
            try
            {
                var count = _vault.ListNames().Count;
                return _vault.HasMasterPassword
                    ? Localization.FormatCurrent("settings.vault.unlocked_with_master_format", count)
                    : Localization.FormatCurrent("settings.vault.unlocked_without_master_format", count);
            }
            catch (Attoy.Security.VaultException) { return Localization.TCurrent("settings.vault.locked"); }
        }
    }

    public bool IsVaultUnlocked => _vault is { IsUnlocked: true };
    public bool IsVaultLocked => _vault is { IsUnlocked: false };
    public bool HasMasterPassword => _vault is { HasMasterPassword: true };
    public bool CanLockVault => IsVaultUnlocked;
    public bool CanUnlockVault => IsVaultLocked && HasMasterPassword;
    public bool CanSetMasterPassword => IsVaultUnlocked && !HasMasterPassword;
    public bool CanChangeMasterPassword => IsVaultUnlocked && HasMasterPassword;
    public bool CanRemoveMasterPassword => IsVaultUnlocked && HasMasterPassword;
    public bool HasAppLock => _appLock is { HasPassword: true };
    public bool IsAppLocked => _appLock is { HasPassword: true, IsLocked: true };
    public string AppLockStatus => _appLock is null
        ? Localization.TCurrent("settings.app_lock.unavailable")
        : !_appLock.HasPassword
            ? Localization.TCurrent("settings.app_lock.unset")
            : _appLock.IsLocked ? Localization.TCurrent("settings.app_lock.locked") : Localization.TCurrent("settings.app_lock.set_unlocked");
    public string RuntimeDescription => $".NET {Environment.Version} · Avalonia 12";

    public bool IsAppearanceCategory => SelectedCategory?.Id == "appearance";
    public bool IsTerminalCategory => SelectedCategory?.Id == "terminal";
    public bool IsConnectionCategory => SelectedCategory?.Id == "connection";
    public bool IsFilesCategory => SelectedCategory?.Id == "files";
    public bool IsGeneralCategory => SelectedCategory?.Id == "general";
    public bool IsSecurityCategory => SelectedCategory?.Id == "security";
    public bool IsBackupSyncCategory => SelectedCategory?.Id == "backup-sync";
    public bool IsAiCategory => SelectedCategory?.Id == "ai";
    public bool IsMcpCategory => SelectedCategory?.Id == "mcp";
    public bool IsTerminalDisplay => IsTerminalCategory && TerminalSubpage?.Value == "display";
    public bool IsTerminalInput => IsTerminalCategory && TerminalSubpage?.Value == "input";
    public bool IsTerminalShell => IsTerminalCategory && TerminalSubpage?.Value == "shell";
    public bool IsTerminalAutomation => IsTerminalCategory && TerminalSubpage?.Value == "automation";
    public string CurrentCategoryDescription => SelectedCategory?.Id switch
    {
        "backup-sync" => Localization.TCurrent("settings.category.backup_sync.description"),
        "mcp" => Localization.TCurrent("settings.category.mcp.description"),
        _ => string.Empty,
    };
    public bool HasCategoryDescription => !string.IsNullOrEmpty(CurrentCategoryDescription);
    public bool IsShortcutsCategory => SelectedCategory?.Id == "shortcuts";
    public bool IsUpdatesCategory => SelectedCategory?.Id == "updates";
    public bool IsAboutCategory => SelectedCategory?.Id == "about";
    public bool HasCategoryResults => FilteredCategories.Count > 0;
    public string SearchStatus => string.IsNullOrWhiteSpace(SearchQuery)
        ? string.Empty
        : FilteredCategories.Count == 0 && FilteredSettingItems.Count == 0
            ? Localization.TCurrent("settings.search.no_matches")
            : Localization.FormatCurrent("settings.search.matches_format", FilteredCategories.Count, FilteredSettingItems.Count, SelectedCategory?.Title);
    public bool HasFilteredSettingItems => FilteredSettingItems.Count > 0;

    public CommandCatalogSettingsViewModel CommandCatalog { get; }
    public AiSettingsViewModel Ai { get; }
    public ThemeSettingsViewModel Theme { get; }
    public GeneralSettingsViewModel General { get; }
    public AboutSettingsViewModel About { get; }
    public ManageSettingsViewModel Manage { get; }
    public AutomationSettingsViewModel Automation { get; }
    public event Action? CommandCatalogUpdated;
    public BackupSyncSettingsViewModel BackupSync { get; }
    public event Action? BackupImported;
    public event Action? SyncCompleted;
    public Task SyncNowAsync(bool silent = false) => BackupSync.SyncNowAsync(silent);
    public void ExportBackup(string path, string password) => BackupSync.ExportBackup(path, password);
    public void ImportBackup(string path, string password) => BackupSync.ImportBackup(path, password);
    public void ImportMottyData(string mottyDataDirectory) => BackupSync.ImportMottyData(mottyDataDirectory);
    public McpSettingsViewModel Mcp { get; }
    public event Action? McpSettingsChanged;
    private void SetSettingObject(string key, object value)
    {
        switch (value)
        {
            case int intValue: SetSetting(key, intValue); break;
            case bool boolValue: SetSetting(key, boolValue); break;
            case IEnumerable<string> stringList: SetSetting(key, stringList.ToList()); break;
            default: SetSetting(key, value.ToString() ?? string.Empty); break;
        }
    }
    public void SetMcpStatus(string message, bool running) => Mcp.SetMcpStatus(message, running);
    public event Action? VaultUnlockRequested;
    public event Action? VaultSetPasswordRequested;
    public event Action? VaultChangePasswordRequested;
    public event Action? VaultRemovePasswordRequested;
    public event Action? AppLockSetRequested;
    public event Action? AppLockClearRequested;
    public event Action? LockAppRequested;
    public event Action? TerminalSchemeChanged;
    public event Action? ThemeChanged;
    public event Action? TerminalPreferencesChanged;
    public event Action? UpdateCheckRequested;
    public event Action<string, string>? OpenCliLoginRequested;
    public event Action? SettingsResetAll;
    public event Action? SftpSettingsChanged;
    public event Action? WorkspaceSettingsChanged;
    public event Action? LanguageChanged;
    public event Action? ExportDiagnosticsRequested;
    public event Action? HighlightRulesChanged;
    public event Action? TriggerRulesChanged;
    public event Action? ClearCommandHistoryRequested;
    public event Action? ClearSessionLogsRequested;
    public event Action? ClearFinishedTransfersRequested;
    public event Action<string>? SettingChanged;

    private void SetSetting<T>(string key, T value)
    {
        _settings.Set(key, value);
        SettingChanged?.Invoke(key);
    }

    [ObservableProperty] private ThemeOption _selectedTheme;
    [ObservableProperty] private ThemeOption _selectedToastPosition;
    public IReadOnlyList<ThemeOption> ToastPositionOptions { get; }
    [ObservableProperty] private ThemeOption _selectedLanguage;
    [ObservableProperty] private FontSizeOption _selectedFontSize;
    [ObservableProperty] private ScrollbackOption _selectedScrollback;
    [ObservableProperty] private bool _unlimitedScrollback;
    [ObservableProperty] private bool _copyOnSelect;
    [ObservableProperty] private bool _rightClickPaste;
    [ObservableProperty] private ThemeOption _selectedClipboardPolicy;
    [ObservableProperty] private string _terminalFontFamily;
    [ObservableProperty] private string _terminalPaddingText;
    [ObservableProperty] private string _terminalLineHeightText;
    [ObservableProperty] private CursorShapeOption _selectedCursorShape;
    [ObservableProperty] private bool _cursorBlink;
    [ObservableProperty] private bool _intenseBold;
    [ObservableProperty] private string _terminalBackgroundOpacityText;
    [ObservableProperty] private string _terminalBackgroundImage;
    [ObservableProperty] private string _localShellPath;
    [ObservableProperty] private string _localShellArgs;
    [ObservableProperty] private string _localShellEnv;
    [ObservableProperty] private string _connectionTimeoutText;
    [ObservableProperty] private string _connectionKeepAliveText;
    [ObservableProperty] private ThemeOption _selectedReconnect;
    [ObservableProperty] private string _outboundProxyProfile;
    [ObservableProperty] private ParallelOption _selectedParallel;
    [ObservableProperty] private bool _sftpKeepTimes;
    [ObservableProperty] private bool _sftpFollow;
    [ObservableProperty] private bool _sftpCompressFolders;
    [ObservableProperty] private bool _sftpTerminalFollow;
    [ObservableProperty] private bool _sftpDownloadArchive;
    [ObservableProperty] private string _sftpDownloadDirectory = string.Empty;
    [ObservableProperty] private bool _localOnlyMode;
    public ObservableCollection<string> VaultEntries { get; } = [];
    [ObservableProperty] private string _vaultEntrySearch = string.Empty;
    [ObservableProperty] private string? _selectedVaultEntry;
    [ObservableProperty] private string _vaultEntryStatus = string.Empty;
    public bool HasVaultEntries => VaultEntries.Count > 0;
    public bool HasVaultEntryStatus => !string.IsNullOrWhiteSpace(VaultEntryStatus);
    public event Action? LocalOnlyModeChanged;
    [ObservableProperty] private bool _knownHostsAcceptNew;
    [ObservableProperty] private bool _shellIntegration;
    [ObservableProperty] private bool _inputCompatibility;
    [ObservableProperty] private bool _autoDetectLinks = true;
    [ObservableProperty] private bool _terminalFollowFilePanel;
    [ObservableProperty] private bool _sessionLogInput;
    [ObservableProperty] private string _sessionLogRetentionDaysText = "0";
    [ObservableProperty] private bool _commandHistoryEnabled;
    [ObservableProperty] private bool _outputLogAuto;
    [ObservableProperty] private string _outputLogDirectory = string.Empty;
    [ObservableProperty] private bool _outputLogTimestamp;
    [ObservableProperty] private string _outputLogMaxMbText = "4";
    [ObservableProperty] private string _outputLogKeepFilesText = "4";
    public ObservableCollection<SidebarPageItem> SidebarPages { get; } = [];
    public ObservableCollection<ShortcutBindingItem> EditableShortcuts { get; } = [];
    [ObservableProperty] private ShortcutBindingItem? _selectedShortcut;
    [ObservableProperty] private string _shortcutGestureInput = string.Empty;
    [ObservableProperty] private string _shortcutStatusMessage = string.Empty;
    public bool HasShortcutStatus => !string.IsNullOrWhiteSpace(ShortcutStatusMessage);
    [ObservableProperty] private string _locatedSettingTitle = string.Empty;
    public string LocatedSettingTitleLabel => string.IsNullOrWhiteSpace(LocatedSettingTitle)
        ? string.Empty
        : Localization.FormatCurrent("settings.located_format", LocatedSettingTitle);
    [ObservableProperty] private string _sftpPanelWidthText;
    [ObservableProperty] private string _filePreviewLimitText = "20";
    [ObservableProperty] private bool _sftpAutoOpen;
    [ObservableProperty] private ConflictPolicyUiOption _selectedConflictPolicy;
    [ObservableProperty] private bool _notificationsEnabled;
    [ObservableProperty] private bool _bellNotifications;
    [ObservableProperty] private bool _sessionRestore;
    [ObservableProperty] private bool _trayEnabled;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private string _globalHotkey;
    [ObservableProperty] private ThemeOption _selectedUpdateChannel;
    [ObservableProperty] private bool _updateAutoCheck;
    [ObservableProperty] private string _maxTabsText;
    [ObservableProperty] private bool _tabHoverSwitch;
    [ObservableProperty] private ThemeOption _selectedTabOrientation;
    [ObservableProperty] private ThemeOption _selectedTabDoubleClick;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private SettingCategory? _selectedCategory;
    [ObservableProperty] private SubpageOption _terminalSubpage;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _updateStatusText = Localization.TCurrent("settings.update.not_checked");
    [ObservableProperty] private bool _isRemovePasswordConfirming;
    [ObservableProperty] private bool _isResetAllConfirming;

    private static string FormatNumber(double value) =>
        value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    partial void OnSelectedCategoryChanged(SettingCategory? value)
    {
        NotifyCategoryVisibility();
        Manage.NotifyCategoryChanged();
        OnPropertyChanged(nameof(SearchStatus));
        About.NotifySelectionChanged();
    }

    partial void OnTerminalSubpageChanged(SubpageOption value)
    {
        OnPropertyChanged(nameof(IsTerminalDisplay));
        OnPropertyChanged(nameof(IsTerminalInput));
        OnPropertyChanged(nameof(IsTerminalShell));
        OnPropertyChanged(nameof(IsTerminalAutomation));
    }

    [RelayCommand]
    private void SelectTerminalSubpage(SubpageOption? option)
    {
        if (option is not null) TerminalSubpage = option;
    }

    private void NotifyCategoryVisibility()
    {
        OnPropertyChanged(nameof(IsAppearanceCategory));
        OnPropertyChanged(nameof(IsTerminalCategory));
        OnPropertyChanged(nameof(IsConnectionCategory));
        OnPropertyChanged(nameof(IsFilesCategory));
        OnPropertyChanged(nameof(IsGeneralCategory));
        OnPropertyChanged(nameof(IsSecurityCategory));
        OnPropertyChanged(nameof(IsBackupSyncCategory));
        OnPropertyChanged(nameof(IsAiCategory));
        OnPropertyChanged(nameof(IsMcpCategory));
        OnPropertyChanged(nameof(IsShortcutsCategory));
        OnPropertyChanged(nameof(IsUpdatesCategory));
        OnPropertyChanged(nameof(IsAboutCategory));
        OnPropertyChanged(nameof(IsTerminalDisplay));
        OnPropertyChanged(nameof(IsTerminalInput));
        OnPropertyChanged(nameof(IsTerminalShell));
        OnPropertyChanged(nameof(IsTerminalAutomation));
        OnPropertyChanged(nameof(CurrentCategoryDescription));
        OnPropertyChanged(nameof(HasCategoryDescription));
        OnPropertyChanged(nameof(HasCategoryResults));
        About.NotifySelectionChanged();
    }

    /// <summary>Updates category titles when the UI language changes.</summary>
    public void ApplyLanguage(string language)
    {
        LocalizationManager.Instance.SetLanguage(language);
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(LocatedSettingTitleLabel));
        RefreshLocalizedOptionCatalog(language);
        Manage.RefreshShortcuts();
        About.RefreshDiagnosticsAuditItems();
        var selectedId = SelectedCategory?.Id;
        if (selectedId is not null)
            SelectedCategory = Categories.FirstOrDefault(category => category.Id == selectedId) ?? Categories.FirstOrDefault();
        RefreshFilteredCategories();
        OnPropertyChanged(nameof(SearchStatus));
    }

    private void RefreshLocalizedOptionCatalog(string language)
    {
        var themeValue = SelectedTheme?.Value;
        var toastValue = SelectedToastPosition?.Value;
        var reconnectValue = SelectedReconnect?.Value;
        var updateValue = SelectedUpdateChannel?.Value;
        var orientationValue = SelectedTabOrientation?.Value;
        var doubleClickValue = SelectedTabDoubleClick?.Value;
        var fontSizeValue = SelectedFontSize?.Value;
        var scrollbackValue = SelectedScrollback?.Value;
        var clipboardValue = SelectedClipboardPolicy?.Value;
        var cursorValue = SelectedCursorShape?.Value;
        var parallelValue = SelectedParallel?.Value;
        var conflictValue = SelectedConflictPolicy?.Value;
        var subpageValue = TerminalSubpage?.Value;
        var selectedId = SelectedCategory?.Id;
        var defaults = SettingsOptionCatalog.Create();
        _loading = true;
        try
        {
            ThemeOptions = defaults.ThemeOptions;
            LanguageOptions = defaults.LanguageOptions;
            ReconnectOptions = defaults.ReconnectOptions;
            UpdateChannelOptions = defaults.UpdateChannelOptions;
            TabOrientationOptions = defaults.TabOrientationOptions;
            TabDoubleClickOptions = defaults.TabDoubleClickOptions;
            CloseOnEndOptions = defaults.CloseOnEndOptions;
            FontSizeOptions = defaults.FontSizeOptions;
            ScrollbackOptions = defaults.ScrollbackOptions;
            ClipboardPolicyOptions = defaults.ClipboardPolicyOptions;
            CursorShapeOptions = defaults.CursorShapeOptions;
            ParallelOptions = defaults.ParallelOptions;
            ConflictPolicyOptions = defaults.ConflictPolicyOptions;
            TerminalSubpageOptions = defaults.TerminalSubpageOptions;
            Shortcuts = defaults.Shortcuts;
            foreach (var name in new[]
            {
                nameof(ThemeOptions), nameof(LanguageOptions), nameof(ReconnectOptions), nameof(UpdateChannelOptions),
                nameof(TabOrientationOptions), nameof(TabDoubleClickOptions), nameof(CloseOnEndOptions),
                nameof(FontSizeOptions), nameof(ScrollbackOptions), nameof(ClipboardPolicyOptions),
                nameof(CursorShapeOptions), nameof(ParallelOptions), nameof(ConflictPolicyOptions),
                nameof(TerminalSubpageOptions), nameof(Shortcuts),
            }) OnPropertyChanged(name);
            SelectedTheme = ThemeOptions.FirstOrDefault(o => o.Value == themeValue) ?? ThemeOptions[0];
            SelectedToastPosition = ToastPositionOptions.FirstOrDefault(o => o.Value == toastValue) ?? ToastPositionOptions[0];
            SelectedLanguage = LanguageOptions.FirstOrDefault(o => o.Value == language) ?? LanguageOptions[0];
            SelectedReconnect = ReconnectOptions.FirstOrDefault(o => o.Value == reconnectValue) ?? ReconnectOptions[1];
            SelectedUpdateChannel = UpdateChannelOptions.FirstOrDefault(o => o.Value == updateValue) ?? UpdateChannelOptions[0];
            SelectedTabOrientation = TabOrientationOptions.FirstOrDefault(o => o.Value == orientationValue) ?? TabOrientationOptions[0];
            SelectedTabDoubleClick = TabDoubleClickOptions.FirstOrDefault(o => o.Value == doubleClickValue) ?? TabDoubleClickOptions[0];
            SelectedFontSize = FontSizeOptions.FirstOrDefault(o => o.Value == fontSizeValue) ?? FontSizeOptions.First(o => o.Value == 13);
            SelectedScrollback = ScrollbackOptions.FirstOrDefault(o => o.Value == scrollbackValue) ?? ScrollbackOptions[1];
            SelectedClipboardPolicy = ClipboardPolicyOptions.FirstOrDefault(o => o.Value == clipboardValue) ?? ClipboardPolicyOptions[1];
            SelectedCursorShape = CursorShapeOptions.FirstOrDefault(o => o.Value == cursorValue) ?? CursorShapeOptions[0];
            SelectedParallel = ParallelOptions.FirstOrDefault(o => o.Value == parallelValue) ?? ParallelOptions[1];
            SelectedConflictPolicy = ConflictPolicyOptions.FirstOrDefault(o => o.Value == conflictValue) ?? ConflictPolicyOptions[0];
            TerminalSubpage = TerminalSubpageOptions.FirstOrDefault(o => o.Value == subpageValue) ?? TerminalSubpageOptions[0];
            Categories.Clear();
            foreach (var category in defaults.Categories)
                Categories.Add(category);
            SelectedCategory = selectedId is null ? Categories.FirstOrDefault() : Categories.FirstOrDefault(c => c.Id == selectedId) ?? Categories.FirstOrDefault();
        }
        finally { _loading = false; }
        General.RefreshAll();
        Theme.NotifyLocalizationChanged();
        Ai.NotifyLocalizationChanged();
        Automation.NotifyLocalizationChanged();
    }

    private static IReadOnlyList<string> KeysForCategory(string id) => id switch
    {
        "general" => ["notifications_enabled", "bell_notifications", "session_restore", "tray_enabled", "close_to_tray", "global_hotkey_show",
            "close_on_end", "show_terminal_rtt", "window_title_follow_session", "tray_show_status", "startup_hosts"],
        "appearance" => ["theme", "language", "toast_position", "local_only_mode", "terminal_scheme_dark", "terminal_scheme_light", "tab_orientation", "max_tabs", "tab_hover_switch", "tab_double_click_action",
            "custom_themes", "custom_theme_active", "ui_font_family", "ui_font_size", "theme_corner_radius", "logo_color", "logo_size", "follow_terminal_scheme"],
        "security" => ["privacy_mask", "log_retention_days"],
        "terminal" => ["terminal_font_size", "terminal_font_family", "terminal_scrollback", "terminal_scrollback_unlimited",
            "terminal_copy_on_select", "terminal_right_click_paste", "terminal_clipboard", "terminal_auto_links", "terminal_padding",
            "terminal_line_height", "terminal_cursor_shape", "terminal_cursor_blink", "terminal_intense_bold",
            "terminal_background_opacity", "terminal_background_image", "local_shell_path", "local_shell_args", "local_shell_env",
            "output_log_auto", "output_log_directory", "output_log_timestamp", "output_log_max_mb", "output_log_keep_files",
            "session_log_input", "terminal_follow_file_panel",
            "session_log_retention_days", "terminal_ligatures", "terminal_cursor_trail", "terminal_scrollbar_width",
            "terminal_predictive_echo", "terminal_word_delimiters", "terminal_background_blur", "command_catalog_url",
            "terminal_sixel_advertise", "terminal_force_cursor_style"],
        "connection" => ["connection_timeout_seconds", "connection_keepalive_seconds", "connection_reconnect", "outbound_proxy_profile", "known_hosts_accept_new"],
        "files" => ["sftp_parallel", "sftp_keep_times", "sftp_compress_folders", "sftp_follow", "sftp_terminal_follow", "sftp_download_archive", "sftp_download_directory", "sftp_panel_width", "file_preview_limit_mb", "sftp_auto_open", "sftp_conflict_policy"],
        "updates" => ["update_channel", "update_auto_check"],
        _ => [],
    };

    /// <summary>Restores defaults for only the currently selected settings category.</summary>
    public void ResetCurrentCategory()
    {
        var id = SelectedCategory?.Id ?? string.Empty;
        var keys = KeysForCategory(id);
        try
        {
            foreach (var key in keys) _settings.Reset(key);
            SyncAllControls();
            if (id == "appearance") _applyTheme(_settings.GetString("theme"));
            if (id is "appearance" or "terminal") TerminalSchemeChanged?.Invoke();
            if (id == "terminal") TerminalPreferencesChanged?.Invoke();
            if (id == "files") SftpSettingsChanged?.Invoke();
            if (id == "terminal") SftpSettingsChanged?.Invoke();
            if (id is "appearance" or "general") WorkspaceSettingsChanged?.Invoke();
            SettingsResetAll?.Invoke();
            StatusMessage = keys.Count == 0
                ? Localization.TCurrent("settings.status.no_category_defaults")
                : Localization.FormatCurrent("settings.status.category_defaults_restored_format", SelectedCategory?.Title);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.status.reset_category_failed_format", ex.Message);
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        RefreshFilteredCategories();
        if (!string.IsNullOrWhiteSpace(value) && FilteredCategories.Count > 0)
        {
            if (SelectedCategory is null || !FilteredCategories.Contains(SelectedCategory))
                SelectedCategory = FilteredCategories[0];
        }
        OnPropertyChanged(nameof(HasCategoryResults));
        OnPropertyChanged(nameof(HasFilteredSettingItems));
        OnPropertyChanged(nameof(SearchStatus));
    }

    private void RefreshFilteredCategories()
    {
        var result = SettingsSearchService.Filter(SearchQuery, Categories);
        FilteredCategories.Clear();
        foreach (var category in result.Categories) FilteredCategories.Add(category);
        if (string.IsNullOrWhiteSpace(SearchQuery) && SelectedCategory is not null && !FilteredCategories.Contains(SelectedCategory))
            SelectedCategory = FilteredCategories.FirstOrDefault();
        FilteredSettingItems.Clear();
        foreach (var item in result.Items) FilteredSettingItems.Add(item);
        OnPropertyChanged(nameof(HasFilteredSettingItems));
    }

    [RelayCommand]
    private void SelectCategory(SettingCategory? category)
    {
        if (category is not null) SelectedCategory = category;
    }

    [RelayCommand]
    private void SelectSettingItem(SettingSearchItem? item)
    {
        if (item is null) return;
        var category = Categories.FirstOrDefault(c => c.Id == item.CategoryId);
        if (category is not null) SelectedCategory = category;
        LocatedSettingTitle = item.Title;
        LocatedSettingKey = item.Key ?? string.Empty;
        ResetLocatedSettingCommand.NotifyCanExecuteChanged();
        About.NotifySelectionChanged();
        if (item.CategoryId == "terminal" && item.Subpage is not null)
        {
            var subpage = TerminalSubpageOptions.FirstOrDefault(o => o.Value == item.Subpage);
            if (subpage is not null) TerminalSubpage = subpage;
        }
    }

    partial void OnSelectedToastPositionChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("toast_position", value.Value, Localization.FormatCurrent("settings.status.toast_saved_format", value.Label));
    }

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        try
        {
            SetSetting("theme", value.Value);
            _applyTheme(value.Value);
            StatusMessage = Localization.FormatCurrent("settings.status.theme_saved_format", value.Label);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.status.theme_save_failed_format", ex.Message);
        }
    }

    partial void OnSelectedLanguageChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("language", value.Value, Localization.FormatCurrent("settings.status.language_saved_format", value.Label));
        LanguageChanged?.Invoke();
    }

    partial void OnSelectedFontSizeChanged(FontSizeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalPreference("terminal_font_size", value.Value);
    }

    partial void OnSelectedScrollbackChanged(ScrollbackOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalPreference("terminal_scrollback", value.Value);
    }

    partial void OnUnlimitedScrollbackChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_scrollback_unlimited", value);
    }

    partial void OnCopyOnSelectChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_copy_on_select", value);
    }

    partial void OnRightClickPasteChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_right_click_paste", value);
    }

    partial void OnSelectedClipboardPolicyChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalPreference("terminal_clipboard", value.Value);
    }

    partial void OnTerminalFontFamilyChanged(string value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_font_family", (value ?? string.Empty).Trim());
    }

    partial void OnTerminalPaddingTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var padding) && padding is >= 0 and <= 32)
            SaveTerminalPreference("terminal_padding", padding);
    }

    partial void OnTerminalLineHeightTextChanged(string value)
    {
        if (_loading) return;
        if (double.TryParse((value ?? string.Empty).Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var height) && height is >= 0.8 and <= 2.0)
            SaveTerminalPreference("terminal_line_height", height);
    }

    partial void OnSelectedCursorShapeChanged(CursorShapeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalPreference("terminal_cursor_shape", value.Value);
    }

    partial void OnCursorBlinkChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_cursor_blink", value);
    }

    partial void OnIntenseBoldChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_intense_bold", value);
    }

    partial void OnTerminalBackgroundOpacityTextChanged(string value)
    {
        if (_loading) return;
        if (double.TryParse((value ?? string.Empty).Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var opacity) && opacity is >= 0.2 and <= 1.0)
            SaveTerminalPreference("terminal_background_opacity", opacity);
    }

    partial void OnTerminalBackgroundImageChanged(string value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_background_image", (value ?? string.Empty).Trim());
    }

    partial void OnLocalShellPathChanged(string value)
    {
        if (_loading) return;
        SaveTerminalPreference("local_shell_path", (value ?? string.Empty).Trim());
    }

    partial void OnLocalShellArgsChanged(string value)
    {
        if (_loading) return;
        SaveTerminalPreference("local_shell_args", (value ?? string.Empty).Trim());
    }

    partial void OnLocalShellEnvChanged(string value)
    {
        if (_loading) return;
        SaveTerminalPreference("local_shell_env", (value ?? string.Empty).Trim());
    }

    partial void OnConnectionTimeoutTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var seconds) && seconds is >= 1 and <= 300)
            SaveSetting("connection_timeout_seconds", seconds, Localization.TCurrent("settings.status.connection_timeout_saved"));
    }

    partial void OnConnectionKeepAliveTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var seconds) && seconds is >= 0 and <= 3600)
            SaveSetting("connection_keepalive_seconds", seconds, Localization.TCurrent("settings.status.keepalive_saved"));
    }

    partial void OnSelectedReconnectChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("connection_reconnect", value.Value, Localization.TCurrent("settings.status.reconnect_saved"));
    }

    partial void OnOutboundProxyProfileChanged(string value)
    {
        if (_loading) return;
        SaveSetting("outbound_proxy_profile", (value ?? string.Empty).Trim(), Localization.TCurrent("settings.status.outbound_proxy_saved"));
    }

    partial void OnSelectedParallelChanged(ParallelOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("sftp_parallel", value.Value, Localization.TCurrent("settings.status.sftp_parallel_saved"));
    }

    partial void OnSftpKeepTimesChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_keep_times", value ? "on" : "off", Localization.TCurrent("settings.status.sftp_keep_times_saved"));
    }

    partial void OnSftpFollowChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_follow", value ? "on" : "off", Localization.TCurrent("settings.status.sftp_follow_saved"));
    }

    partial void OnSftpCompressFoldersChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_compress_folders", value, Localization.TCurrent("settings.status.sftp_compress_saved"));
    }

    partial void OnShellIntegrationChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("shell_integration", value);
        StatusMessage = Localization.TCurrent(value ? "settings.status.shell_integration_enabled" : "settings.status.shell_integration_disabled");
    }

    partial void OnInputCompatibilityChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("input_compatibility", value);
        StatusMessage = Localization.TCurrent(value ? "settings.status.input_compat_enabled" : "settings.status.input_compat_disabled");
    }

    partial void OnAutoDetectLinksChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_auto_links", value);
        StatusMessage = Localization.TCurrent(value ? "settings.status.auto_links_enabled" : "settings.status.auto_links_disabled");
    }

    partial void OnCommandHistoryEnabledChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("command_history_enabled", value, Localization.TCurrent(value ? "settings.status.command_history_enabled" : "settings.status.command_history_disabled"));
    }

    partial void OnOutputLogAutoChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("output_log_auto", value, Localization.TCurrent(value ? "settings.status.output_log_auto_enabled" : "settings.status.output_log_auto_disabled"));
    }

    partial void OnOutputLogDirectoryChanged(string value)
    {
        if (_loading) return;
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length > 1024 || trimmed.Any(char.IsControl))
        {
            StatusMessage = Localization.TCurrent("settings.status.output_log_dir_invalid");
            return;
        }
        SaveSetting("output_log_directory", trimmed,
            trimmed.Length == 0 ? Localization.TCurrent("settings.status.output_log_dir_default") : Localization.FormatCurrent("settings.status.output_log_dir_saved_format", trimmed));
    }

    partial void OnOutputLogTimestampChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("output_log_timestamp", value, Localization.TCurrent(value ? "settings.status.output_log_timestamp_enabled" : "settings.status.output_log_timestamp_disabled"));
    }

    partial void OnOutputLogMaxMbTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var megabytes) && megabytes is >= 1 and <= 1024)
            SaveSetting("output_log_max_mb", megabytes, Localization.FormatCurrent("settings.status.output_log_max_saved_format", megabytes));
        else if (!string.IsNullOrWhiteSpace(value))
            StatusMessage = Localization.TCurrent("settings.status.output_log_max_invalid");
    }

    partial void OnOutputLogKeepFilesTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var count) && count is >= 1 and <= 32)
            SaveSetting("output_log_keep_files", count, Localization.FormatCurrent("settings.status.output_log_keep_saved_format", count));
        else if (!string.IsNullOrWhiteSpace(value))
            StatusMessage = Localization.TCurrent("settings.status.output_log_keep_invalid");
    }

    partial void OnSessionLogInputChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("session_log_input", value, Localization.TCurrent(value ? "settings.status.session_log_input_enabled" : "settings.status.session_log_input_disabled"));
    }

    partial void OnSessionLogRetentionDaysTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var days) && days is >= 0 and <= 3650)
            SaveSetting("session_log_retention_days", days,
                days == 0 ? Localization.TCurrent("settings.status.session_log_retention_none") : Localization.FormatCurrent("settings.status.session_log_retention_days_format", days));
        else if (!string.IsNullOrWhiteSpace(value))
            StatusMessage = Localization.TCurrent("settings.status.session_log_retention_invalid");
    }

    partial void OnTerminalFollowFilePanelChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("terminal_follow_file_panel", value, Localization.TCurrent("settings.status.terminal_follow_file_panel_saved"));
    }

    partial void OnLocalOnlyModeChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("local_only_mode", value, Localization.TCurrent(value ? "settings.status.local_only_enabled" : "settings.status.local_only_disabled"));
        LocalOnlyModeChanged?.Invoke();
    }

    partial void OnVaultEntrySearchChanged(string value) => RefreshVaultEntries();
    partial void OnVaultEntryStatusChanged(string value) => OnPropertyChanged(nameof(HasVaultEntryStatus));

    public void RefreshVaultEntries()
    {
        VaultEntries.Clear();
        if (_vault is { IsUnlocked: true })
        {
            try
            {
                var query = VaultEntrySearch.Trim();
                foreach (var name in _vault.ListNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    if (query.Length == 0 || name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        VaultEntries.Add(name);
                }
            }
            catch (Exception ex) { VaultEntryStatus = Localization.FormatCurrent("settings.vault.read_failed_format", ex.Message); }
        }
        OnPropertyChanged(nameof(HasVaultEntries));
    }

    [RelayCommand]
    private void DeleteVaultEntry()
    {
        if (_vault is null || !_vault.IsUnlocked) { VaultEntryStatus = Localization.TCurrent("settings.vault.locked_warning"); return; }
        if (string.IsNullOrWhiteSpace(SelectedVaultEntry)) { VaultEntryStatus = Localization.TCurrent("settings.vault.select_delete"); return; }
        try
        {
            var name = SelectedVaultEntry;
            _vault.DeleteSecret(name);
            SelectedVaultEntry = null;
            RefreshVaultEntries();
            VaultEntryStatus = Localization.FormatCurrent("settings.vault.entry_deleted_format", name);
        }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Security.VaultLockedException)
        {
            VaultEntryStatus = Localization.FormatCurrent("settings.vault.delete_failed_format", ex.Message);
        }
    }

    partial void OnSftpDownloadArchiveChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_download_archive", value, Localization.TCurrent(value ? "settings.status.download_archive_enabled" : "settings.status.download_archive_disabled"));
    }

    partial void OnSftpDownloadDirectoryChanged(string value)
    {
        if (_loading) return;
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length > 1024)
        {
            StatusMessage = Localization.TCurrent("settings.status.download_dir_too_long");
            return;
        }
        SaveSetting("sftp_download_directory", trimmed,
            trimmed.Length == 0 ? Localization.TCurrent("settings.status.download_dir_cleared") : Localization.FormatCurrent("settings.status.download_dir_saved_format", trimmed));
    }

    partial void OnKnownHostsAcceptNewChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("known_hosts_accept_new", value, Localization.TCurrent(value ? "settings.status.accept_new_enabled" : "settings.status.accept_new_disabled"));
    }

    partial void OnSftpTerminalFollowChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_terminal_follow", value, Localization.TCurrent("settings.status.terminal_dir_follow_saved"));
    }

    partial void OnSftpPanelWidthTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var width) && width is >= 260 and <= 900)
            SaveSetting("sftp_panel_width", width, Localization.TCurrent("settings.status.panel_width_saved"), raiseTerminal: false);
    }

    partial void OnFilePreviewLimitTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var megabytes) && megabytes is >= 0 and <= 10240)
        {
            SaveSetting("file_preview_limit_mb", megabytes,
                megabytes == 0 ? Localization.TCurrent("settings.status.preview_limit_unlimited") : Localization.FormatCurrent("settings.status.preview_limit_saved_format", megabytes), workspace: false);
            SftpSettingsChanged?.Invoke();
        }
        else if (!string.IsNullOrWhiteSpace(value))
        {
            StatusMessage = Localization.TCurrent("settings.status.preview_limit_invalid");
        }
    }

    partial void OnSftpAutoOpenChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_auto_open", value, Localization.TCurrent("settings.status.auto_open_saved"));
    }

    partial void OnSelectedConflictPolicyChanged(ConflictPolicyUiOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("sftp_conflict_policy", value.Value, Localization.TCurrent("settings.status.conflict_policy_saved"));
    }

    partial void OnNotificationsEnabledChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("notifications_enabled", value, Localization.TCurrent("settings.status.notifications_saved"));
    }

    partial void OnBellNotificationsChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("bell_notifications", value, Localization.TCurrent("settings.status.bell_saved"));
    }

    partial void OnSessionRestoreChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("session_restore", value, Localization.TCurrent("settings.status.session_restore_saved"));
    }

    partial void OnTrayEnabledChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("tray_enabled", value, Localization.TCurrent("settings.status.tray_saved"));
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("close_to_tray", value, Localization.TCurrent("settings.status.close_to_tray_saved"));
    }

    partial void OnGlobalHotkeyChanged(string value)
    {
        if (_loading) return;
        SaveSetting("global_hotkey_show", (value ?? string.Empty).Trim(), Localization.TCurrent("settings.status.global_hotkey_saved"));
    }

    partial void OnSelectedUpdateChannelChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("update_channel", value.Value, Localization.TCurrent("settings.status.update_channel_saved"));
    }

    partial void OnUpdateAutoCheckChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("update_auto_check", value, Localization.TCurrent("settings.status.update_auto_check_saved"));
    }

    partial void OnMaxTabsTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var max) && max is >= 2 and <= 32)
            SaveSetting("max_tabs", max, Localization.TCurrent("settings.status.max_tabs_saved"), workspace: true);
    }

    partial void OnTabHoverSwitchChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("tab_hover_switch", value, Localization.TCurrent("settings.status.tab_hover_switch_saved"), workspace: true);
    }

    partial void OnSelectedTabOrientationChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("tab_orientation", value.Value, Localization.TCurrent("settings.status.tab_orientation_saved"), workspace: true);
    }

    partial void OnSelectedTabDoubleClickChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("tab_double_click_action", value.Value, Localization.TCurrent("settings.status.tab_double_click_saved"), workspace: true);
    }

    private void SaveSetting<T>(string key, T value, string message, bool raiseTerminal = false, bool workspace = false)
    {
        try
        {
            SetSetting(key, value);
            StatusMessage = message;
            if (raiseTerminal) TerminalPreferencesChanged?.Invoke();
            if (key.StartsWith("sftp_", StringComparison.Ordinal) || key == "terminal_follow_file_panel" || key == "sftp_terminal_follow") SftpSettingsChanged?.Invoke();
            if (workspace || key.StartsWith("tab_", StringComparison.Ordinal) || key == "max_tabs") WorkspaceSettingsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.status.save_failed_format", ex.Message);
        }
    }

    private void SaveTerminalPreference<T>(string key, T value)
    {
        try
        {
            SetSetting(key, value);
            StatusMessage = Localization.TCurrent("settings.status.terminal_saved");
            TerminalPreferencesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.status.terminal_save_failed_format", ex.Message);
        }
    }

    private void SyncTerminalPreferenceControls()
    {
        _loading = true;
        var fontSize = _settings.GetInt("terminal_font_size");
        SelectedFontSize = FontSizeOptions.FirstOrDefault(option => option.Value == fontSize) ?? FontSizeOptions[0];
        var scrollback = _settings.GetInt("terminal_scrollback");
        SelectedScrollback = ScrollbackOptions.FirstOrDefault(option => option.Value == scrollback) ?? ScrollbackOptions[1];
        UnlimitedScrollback = _settings.GetBool("terminal_scrollback_unlimited");
        CopyOnSelect = _settings.GetBool("terminal_copy_on_select");
        RightClickPaste = _settings.GetBool("terminal_right_click_paste");
        var clipboardPolicy = _settings.GetString("terminal_clipboard");
        SelectedClipboardPolicy = ClipboardPolicyOptions.FirstOrDefault(option => option.Value == clipboardPolicy) ?? ClipboardPolicyOptions[1];
        TerminalFontFamily = _settings.GetString("terminal_font_family");
        TerminalPaddingText = _settings.GetInt("terminal_padding").ToString();
        double lineHeight;
        try { lineHeight = _settings.Get<double>("terminal_line_height"); }
        catch (Exception) { lineHeight = 1.0; }
        TerminalLineHeightText = FormatNumber(lineHeight);
        var cursorShape = _settings.GetString("terminal_cursor_shape");
        SelectedCursorShape = CursorShapeOptions.FirstOrDefault(option => option.Value == cursorShape) ?? CursorShapeOptions[0];
        CursorBlink = _settings.GetBool("terminal_cursor_blink");
        IntenseBold = _settings.GetBool("terminal_intense_bold");
        double bgOpacity;
        try { bgOpacity = _settings.Get<double>("terminal_background_opacity"); }
        catch (Exception) { bgOpacity = 1.0; }
        TerminalBackgroundOpacityText = bgOpacity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        TerminalBackgroundImage = _settings.GetString("terminal_background_image");
        LocalShellPath = _settings.GetString("local_shell_path");
        LocalShellArgs = _settings.GetString("local_shell_args");
        LocalShellEnv = _settings.GetString("local_shell_env");
        _loading = false;
    }

    private void SyncAllControls()
    {
        _loading = true;
        SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == _settings.GetString("theme")) ?? ThemeOptions[0];
        SelectedToastPosition = ToastPositionOptions.FirstOrDefault(o => o.Value == _settings.GetString("toast_position")) ?? ToastPositionOptions[0];
        SelectedLanguage = LanguageOptions.FirstOrDefault(o => o.Value == _settings.GetString("language")) ?? LanguageOptions[0];
        _loading = false;
        SyncTerminalPreferenceControls();
        _loading = true;
        ConnectionTimeoutText = _settings.GetInt("connection_timeout_seconds").ToString();
        ConnectionKeepAliveText = _settings.GetInt("connection_keepalive_seconds").ToString();
        SelectedReconnect = ReconnectOptions.FirstOrDefault(o => o.Value == _settings.GetString("connection_reconnect")) ?? ReconnectOptions[1];
        OutboundProxyProfile = _settings.GetString("outbound_proxy_profile");
        SelectedParallel = ParallelOptions.FirstOrDefault(o => o.Value == _settings.GetInt("sftp_parallel")) ?? ParallelOptions[1];
        SftpKeepTimes = _settings.GetString("sftp_keep_times") == "on";
        SftpFollow = _settings.GetString("sftp_follow") == "on";
        SftpCompressFolders = _settings.GetBool("sftp_compress_folders");
        SftpTerminalFollow = _settings.GetBool("sftp_terminal_follow");
        SftpDownloadArchive = _settings.GetBool("sftp_download_archive");
        SftpDownloadDirectory = _settings.GetString("sftp_download_directory");
        LocalOnlyMode = _settings.GetBool("local_only_mode");
        KnownHostsAcceptNew = _settings.GetBool("known_hosts_accept_new");
        ShellIntegration = _settings.GetBool("shell_integration");
        InputCompatibility = _settings.GetBool("input_compatibility");
        AutoDetectLinks = _settings.GetBool("terminal_auto_links");
        TerminalFollowFilePanel = _settings.GetBool("terminal_follow_file_panel");
        SessionLogInput = _settings.GetBool("session_log_input");
        SessionLogRetentionDaysText = _settings.GetInt("session_log_retention_days").ToString();
        CommandHistoryEnabled = _settings.GetBool("command_history_enabled");
        OutputLogAuto = _settings.GetBool("output_log_auto");
        OutputLogDirectory = _settings.GetString("output_log_directory");
        OutputLogTimestamp = _settings.GetBool("output_log_timestamp");
        OutputLogMaxMbText = _settings.GetInt("output_log_max_mb").ToString();
        OutputLogKeepFilesText = _settings.GetInt("output_log_keep_files").ToString();
        SftpPanelWidthText = _settings.GetInt("sftp_panel_width").ToString();
        FilePreviewLimitText = _settings.GetInt("file_preview_limit_mb").ToString();
        SftpAutoOpen = _settings.GetBool("sftp_auto_open");
        var conflictPolicy = _settings.GetString("sftp_conflict_policy");
        SelectedConflictPolicy = ConflictPolicyOptions.FirstOrDefault(option => option.Value == conflictPolicy) ?? ConflictPolicyOptions[0];
        NotificationsEnabled = _settings.GetBool("notifications_enabled");
        BellNotifications = _settings.GetBool("bell_notifications");
        SessionRestore = _settings.GetBool("session_restore");
        TrayEnabled = _settings.GetBool("tray_enabled");
        CloseToTray = _settings.GetBool("close_to_tray");
        GlobalHotkey = _settings.GetString("global_hotkey_show");
        SelectedUpdateChannel = UpdateChannelOptions.FirstOrDefault(o => o.Value == _settings.GetString("update_channel")) ?? UpdateChannelOptions[0];
        UpdateAutoCheck = _settings.GetBool("update_auto_check");
        MaxTabsText = _settings.GetInt("max_tabs").ToString();
        TabHoverSwitch = _settings.GetBool("tab_hover_switch");
        SelectedTabOrientation = TabOrientationOptions.FirstOrDefault(o => o.Value == _settings.GetString("tab_orientation")) ?? TabOrientationOptions[0];
        SelectedTabDoubleClick = TabDoubleClickOptions.FirstOrDefault(o => o.Value == _settings.GetString("tab_double_click_action")) ?? TabDoubleClickOptions[0];
        _loading = false;
        General.RefreshAll();
        Theme.RefreshFromSettings();
        Theme.SyncSchemes();
        Ai.RefreshSettings();
    }

    public void SyncTheme()
    {
        _loading = true;
        var stored = _settings.GetString("theme");
        SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == stored) ?? ThemeOptions[0];
        _loading = false;
    }

    public void RefreshVaultState()
    {
        RefreshVaultEntries();
        IsRemovePasswordConfirming = false;
        OnPropertyChanged(nameof(VaultStatus));
        OnPropertyChanged(nameof(IsVaultUnlocked));
        OnPropertyChanged(nameof(IsVaultLocked));
        OnPropertyChanged(nameof(HasMasterPassword));
        OnPropertyChanged(nameof(CanLockVault));
        OnPropertyChanged(nameof(CanUnlockVault));
        OnPropertyChanged(nameof(CanSetMasterPassword));
        OnPropertyChanged(nameof(CanChangeMasterPassword));
        OnPropertyChanged(nameof(CanRemoveMasterPassword));
        RefreshAppLockState();
    }

    public void RefreshAppLockState()
    {
        OnPropertyChanged(nameof(HasAppLock));
        OnPropertyChanged(nameof(IsAppLocked));
        OnPropertyChanged(nameof(AppLockStatus));
    }

    [RelayCommand] private void SetAppLock() { if (_appLock is not null) AppLockSetRequested?.Invoke(); }
    [RelayCommand] private void ClearAppLock() { if (_appLock is { HasPassword: true }) AppLockClearRequested?.Invoke(); }
    [RelayCommand] private void LockApp() { if (_appLock is { HasPassword: true }) LockAppRequested?.Invoke(); }

    [RelayCommand]
    private void LockVault()
    {
        if (_vault is null) return;
        _vault.Lock();
        RefreshVaultState();
        StatusMessage = _vault.HasMasterPassword
            ? Localization.TCurrent("settings.vault.locked_master_hint")
            : Localization.TCurrent("settings.vault.locked_restart_hint");
    }

    [RelayCommand] private void UnlockVault() { if (CanUnlockVault) VaultUnlockRequested?.Invoke(); }
    [RelayCommand] private void SetMasterPassword() { if (CanSetMasterPassword) VaultSetPasswordRequested?.Invoke(); }
    [RelayCommand] private void ChangeMasterPassword() { if (CanChangeMasterPassword) VaultChangePasswordRequested?.Invoke(); }
    [RelayCommand] private void RequestRemoveMasterPassword() { if (CanRemoveMasterPassword) IsRemovePasswordConfirming = true; }
    [RelayCommand] private void CancelRemoveMasterPassword() => IsRemovePasswordConfirming = false;

    [RelayCommand]
    private void ConfirmRemoveMasterPassword()
    {
        if (!CanRemoveMasterPassword) return;
        IsRemovePasswordConfirming = false;
        VaultRemovePasswordRequested?.Invoke();
    }

    [RelayCommand]
    private void CheckUpdates()
    {
        UpdateStatusText = Localization.TCurrent("settings.status.checking_updates");
        UpdateCheckRequested?.Invoke();
    }

    public void SetUpdateStatus(string text) => UpdateStatusText = text;

    [RelayCommand]
    private void RequestResetAll() => IsResetAllConfirming = true;

    [RelayCommand]
    private void CancelResetAll() => IsResetAllConfirming = false;

    [RelayCommand]
    private void ConfirmResetAll()
    {
        IsResetAllConfirming = false;
        try
        {
            foreach (var definition in _settings.Registry.All)
                _settings.Reset(definition.Key);
            SyncAllControls();
            _applyTheme(_settings.GetString("theme"));
            OnPropertyChanged(nameof(LanguageValue));
            OnPropertyChanged(nameof(TerminalFontSize));
            OnPropertyChanged(nameof(Scrollback));
            TerminalSchemeChanged?.Invoke();
            TerminalPreferencesChanged?.Invoke();
            SettingsResetAll?.Invoke();
            StatusMessage = Localization.TCurrent("settings.status.all_defaults_restored");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.status.all_defaults_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void ResetTerminalDefaults()
    {
        try
        {
            foreach (var key in new[]
                     {
                         "terminal_font_size", "terminal_font_family", "terminal_scrollback",
                         "terminal_scrollback_unlimited", "terminal_copy_on_select", "terminal_right_click_paste",
                         "terminal_clipboard", "terminal_scheme_dark", "terminal_scheme_light",
                         "terminal_padding", "terminal_line_height", "terminal_cursor_shape", "terminal_cursor_blink",
                         "terminal_intense_bold", "terminal_background_opacity", "terminal_background_image",
                         "local_shell_path", "local_shell_args", "local_shell_env",
                         "terminal_auto_links", "terminal_ligatures", "terminal_cursor_trail",
                         "terminal_scrollbar_width", "terminal_predictive_echo", "terminal_word_delimiters",
                         "terminal_background_blur", "shell_integration", "input_compatibility",
                         "command_catalog_url", "terminal_sixel_advertise", "terminal_force_cursor_style",
                     })
            {
                _settings.Reset(key);
            }
            Theme.SyncSchemes();
            SyncTerminalPreferenceControls();
            OnPropertyChanged(nameof(TerminalFontSize));
            OnPropertyChanged(nameof(Scrollback));
            TerminalSchemeChanged?.Invoke();
            TerminalPreferencesChanged?.Invoke();
            StatusMessage = Localization.TCurrent("settings.status.terminal_defaults_restored");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.status.terminal_defaults_failed_format", ex.Message);
        }
    }


    public void ConfigureSidebar(IEnumerable<NavItem> items, Action apply)
    {
        _applySidebar = apply;
        _loadingSidebar = true;
        var hidden = ReadStringList("nav_hidden_pages");
        var order = ReadStringList("nav_order");
        var list = items.Where(i => !i.IsFeatureHidden).ToList();
        var ordered = order.Select(id => list.FirstOrDefault(i => i.Id == id)).Where(i => i is not null).Select(i => i!).ToList();
        ordered.AddRange(list.Where(i => !order.Contains(i.Id)));
        SidebarPages.Clear();
        foreach (var item in ordered)
        {
            var page = new SidebarPageItem
            {
                Id = item.Id,
                Title = item.Title,
                CanHide = item.Id is not ("hosts" or "settings"),
                IsVisible = item.Id is "hosts" or "settings" || !hidden.Contains(item.Id),
            };
            page.Changed = OnSidebarPageVisibilityChanged;
            SidebarPages.Add(page);
        }
        _loadingSidebar = false;
    }

    private void OnSidebarPageVisibilityChanged(SidebarPageItem item)
    {
        if (_loadingSidebar) return;
        if (!item.CanHide && !item.IsVisible)
        {
            _loadingSidebar = true;
            item.IsVisible = true;
            _loadingSidebar = false;
            return;
        }
        var hidden = ReadStringList("nav_hidden_pages");
        if (item.IsVisible) hidden.Remove(item.Id);
        else if (!hidden.Contains(item.Id)) hidden.Add(item.Id);
        SaveStringList("nav_hidden_pages", hidden, Localization.FormatCurrent(item.IsVisible ? "settings.sidebar.page_shown_format" : "settings.sidebar.page_hidden_format", item.Title));
        _applySidebar?.Invoke();
    }

    [RelayCommand]
    private void MoveSidebarUp(SidebarPageItem? item) => MoveSidebarPage(item, -1);

    [RelayCommand]
    private void MoveSidebarDown(SidebarPageItem? item) => MoveSidebarPage(item, 1);

    private void MoveSidebarPage(SidebarPageItem? item, int delta)
    {
        if (item is null) return;
        var index = SidebarPages.IndexOf(item);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= SidebarPages.Count) return;
        _loadingSidebar = true;
        SidebarPages.Move(index, next);
        _loadingSidebar = false;
        var order = SidebarPages.Select(p => p.Id).ToList();
        SaveStringList("nav_order", order, Localization.FormatCurrent("settings.sidebar.order_saved_format", item.Title));
        _applySidebar?.Invoke();
    }

    private List<string> ReadStringList(string key)
    {
        try { return _settings.Get<List<string>>(key) ?? []; }
        catch (Exception) { return []; }
    }

    private void SaveStringList(string key, List<string> values, string message)
    {
        try
        {
            SetSetting(key, values);
            StatusMessage = message;
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = Localization.FormatCurrent("settings.sidebar.layout_failed_format", ex.Message);
        }
    }

    public void ConfigureShortcuts(CommandRegistry commands, CommandShortcutStore store)
    {
        _commands = commands;
        _shortcutStore = store;
        foreach (var (id, gesture) in store.Load())
            commands.SetGestureOverride(id, gesture);
        RefreshEditableShortcuts();
    }

    public void RefreshEditableShortcuts()
    {
        var selectedId = SelectedShortcut?.CommandId;
        EditableShortcuts.Clear();
        if (_commands is null) return;
        foreach (var command in _commands.All.OrderBy(c => c.Category, StringComparer.Ordinal).ThenBy(c => c.Title, StringComparer.Ordinal))
        {
            var gesture = _commands.EffectiveGesture(command.Id) ?? string.Empty;
            EditableShortcuts.Add(new ShortcutBindingItem(command.Id, command.Title, command.Category, gesture, command.DefaultGesture ?? string.Empty));
        }
        if (selectedId is not null)
            SelectedShortcut = EditableShortcuts.FirstOrDefault(s => s.CommandId == selectedId);
    }

    partial void OnSelectedShortcutChanged(ShortcutBindingItem? value)
    {
        if (value is not null) ShortcutGestureInput = value.Gesture;
    }

    [RelayCommand]
    private void SaveShortcut()
    {
        if (_commands is null || _shortcutStore is null || SelectedShortcut is null)
        {
            ShortcutStatusMessage = Localization.TCurrent("settings.shortcut.select_command");
            return;
        }
        var input = ShortcutGestureInput.Trim();
        if (input.Length == 0)
        {
            ResetShortcut();
            return;
        }
        if (!CommandRegistry.TryParseGesture(input, out var key, out var mods))
        {
            ShortcutStatusMessage = Localization.TCurrent("settings.shortcut.invalid_format");
            return;
        }
        foreach (var other in _commands.All)
        {
            if (other.Id == SelectedShortcut.CommandId) continue;
            var gesture = _commands.EffectiveGesture(other.Id);
            if (gesture is not null && CommandRegistry.Matches(gesture, key, mods))
            {
                ShortcutStatusMessage = Localization.FormatCurrent("settings.shortcut.conflict_format", other.Title, gesture);
                return;
            }
        }
        try
        {
            _commands.SetGestureOverride(SelectedShortcut.CommandId, input);
            _shortcutStore.SetOverride(SelectedShortcut.CommandId, input);
            RefreshEditableShortcuts();
            ShortcutStatusMessage = Localization.FormatCurrent("settings.shortcut.saved_format", SelectedShortcut?.Title, input);
        }
        catch (Exception ex) when (ex is IOException or Attoy.Core.Records.ConfigStoreException)
        {
            ShortcutStatusMessage = Localization.FormatCurrent("settings.shortcut.save_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void ResetShortcut()
    {
        if (_commands is null || _shortcutStore is null || SelectedShortcut is null)
        {
            ShortcutStatusMessage = Localization.TCurrent("settings.shortcut.select_reset");
            return;
        }
        try
        {
            _commands.SetGestureOverride(SelectedShortcut.CommandId, null);
            _shortcutStore.SetOverride(SelectedShortcut.CommandId, null);
            RefreshEditableShortcuts();
            ShortcutGestureInput = SelectedShortcut?.Gesture ?? string.Empty;
            ShortcutStatusMessage = Localization.FormatCurrent("settings.shortcut.reset_format", SelectedShortcut?.Title);
        }
        catch (Exception ex) when (ex is IOException or Attoy.Core.Records.ConfigStoreException)
        {
            ShortcutStatusMessage = Localization.FormatCurrent("settings.shortcut.reset_failed_format", ex.Message);
        }
    }

    public void RefreshFromSettings()
    {
        SyncAllControls();
        About.RefreshSettings();
        BackupSync.RefreshControls();
        Mcp.RefreshControls();
        Manage.RefreshOverriddenSettings();
        Automation.RefreshHighlightRules();
        Automation.RefreshTriggerRules();
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
    }

    public string LogDirectory => string.IsNullOrEmpty(DataDirectory) ? string.Empty : System.IO.Path.Combine(DataDirectory, "logs");

    [RelayCommand]
    private void ExportDiagnostics() => ExportDiagnosticsRequested?.Invoke();

    [RelayCommand]
    private void ClearCommandHistory() => ClearCommandHistoryRequested?.Invoke();

    [RelayCommand]
    private void ClearSessionLogs() => ClearSessionLogsRequested?.Invoke();

    [RelayCommand]
    private void ClearFinishedTransfers() => ClearFinishedTransfersRequested?.Invoke();

    [RelayCommand]
    private void ReloadValues()
    {
        SyncAllControls();
        BackupSync.RefreshControls();
        Mcp.RefreshControls();
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
        RefreshVaultState();
        StatusMessage = Localization.TCurrent("settings.status.summary_refreshed");
    }

    [ObservableProperty] private string _locatedSettingKey = string.Empty;

    private bool CanResetLocatedSetting => !string.IsNullOrWhiteSpace(LocatedSettingKey);

    [RelayCommand(CanExecute = nameof(CanResetLocatedSetting))]
    private void ResetLocatedSetting()
    {
        if (string.IsNullOrWhiteSpace(LocatedSettingKey)) return;
        About.ResetSingleSetting(LocatedSettingKey);
        LocatedSettingTitle = string.Empty;
        LocatedSettingKey = string.Empty;
        ResetLocatedSettingCommand.NotifyCanExecuteChanged();
    }

    private void InitializeAuditSettings()
    {
        General.RefreshAll();
        Automation.RefreshTriggerHostOptions();
        Automation.RefreshHighlightRules();
        Automation.RefreshTriggerRules();
        Manage.RefreshShortcuts();
        About.RefreshDiagnosticsAuditItems();
        Theme.RecomputeThemePreview();
    }
}
