using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Settings;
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
public sealed record ShortcutHelp(string Keys, string Action);
public sealed record ParallelOption(int Value, string Label);
public sealed record ConflictPolicyUiOption(string Value, string Label);
public sealed record SubpageOption(string Value, string Label);

public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly Action<string> _applyTheme;
    private readonly Attoy.Security.VaultStore? _vault;
    private readonly Attoy.Security.AppLockService? _appLock;
    private bool _loading;

    public SettingsPageViewModel(SettingsService settings, Action<string> applyTheme, Attoy.Security.VaultStore? vault = null, Attoy.Security.AppLockService? appLock = null)
    {
        _settings = settings;
        _applyTheme = applyTheme;
        _vault = vault;
        _appLock = appLock;
        ThemeOptions =
        [
            new ThemeOption("system", "跟随系统"),
            new ThemeOption("light", "浅色"),
            new ThemeOption("dark", "深色"),
        ];
        LanguageOptions =
        [
            new ThemeOption("zh-CN", "简体中文"),
            new ThemeOption("zh-TW", "繁體中文"),
            new ThemeOption("en", "English"),
        ];
        ReconnectOptions =
        [
            new ThemeOption("off", "关闭"),
            new ThemeOption("on", "自动重连"),
            new ThemeOption("ask", "询问"),
        ];
        UpdateChannelOptions =
        [
            new ThemeOption("stable", "稳定版"),
            new ThemeOption("beta", "测试版"),
        ];
        TabOrientationOptions =
        [
            new ThemeOption("horizontal", "水平标签栏"),
            new ThemeOption("vertical", "垂直标签栏"),
        ];
        TabDoubleClickOptions =
        [
            new ThemeOption("rename", "重命名标签"),
            new ThemeOption("none", "不操作"),
        ];
        TerminalSchemeOptions =
        [
            new TerminalSchemeOption(string.Empty, "默认（跟随外观）"),
            .. TerminalSchemes.BuiltIn.Select(scheme => new TerminalSchemeOption(scheme.Id, scheme.Name)),
        ];
        FontSizeOptions = Enumerable.Range(9, 20).Select(value => new FontSizeOption(value, value.ToString())).ToList();
        ScrollbackOptions =
        [
            new ScrollbackOption(1000, "1000 行"),
            new ScrollbackOption(5000, "5000 行"),
            new ScrollbackOption(10000, "10000 行"),
            new ScrollbackOption(50000, "50000 行"),
            new ScrollbackOption(100000, "100000 行"),
        ];
        ClipboardPolicyOptions =
        [
            new ThemeOption("block", "阻止远程写入"),
            new ThemeOption("ask", "询问后写入"),
            new ThemeOption("allow", "允许写入"),
        ];
        CursorShapeOptions =
        [
            new CursorShapeOption("block", "方块"),
            new CursorShapeOption("bar", "竖线"),
            new CursorShapeOption("underline", "下划线"),
        ];
        ParallelOptions = Enumerable.Range(1, 4).Select(value => new ParallelOption(value, $"{value} 个并发任务")).ToList();
        ConflictPolicyOptions =
        [
            new ConflictPolicyUiOption("keep_both", "保留两者（自动编号）"),
            new ConflictPolicyUiOption("skip", "跳过冲突文件"),
            new ConflictPolicyUiOption("replace", "覆盖替换"),
        ];
        Categories =
        [
            new SettingCategory("general", "通用", "⚙", "通用 general 通知 notifications 响铃 bell 托盘 tray 关闭 close 热键 hotkey 会话恢复 session restore 窗口 window"),
            new SettingCategory("appearance", "外观", "🎨", "theme 主题 配色 scheme 语言 language 深色 浅色 标签栏 tab 最大标签 max_tabs 悬停 hover 双击 double click"),
            new SettingCategory("terminal", "终端", ">_", "终端 terminal 字体 font 字号 光标 cursor 回滚 scrollback 剪贴板 clipboard shell 自定义 shell 内边距 padding 行高 背景 background 透明度 opacity 补全"),
            new SettingCategory("connection", "连接", "🔌", "连接 connection 超时 timeout 保活 keepalive 重连 reconnect 代理 proxy 跳板 jump"),
            new SettingCategory("files", "文件传输", "📁", "文件 sftp file 传输 transfer 并发 parallel 冲突 conflict 保留时间 压缩 跟随 follow 面板宽度 自动打开"),
            new SettingCategory("security", "安全与密钥", "🔐", "安全 security 应用锁 lock 保险库 vault 主密码 密钥 keychain 凭据"),
            new SettingCategory("backup-sync", "备份与同步", "☁", "备份 backup 同步 sync 恢复 restore 导入 导出 .attoybak"),
            new SettingCategory("ai", "AI 助手", "🤖", "AI 助手 assistant 服务商 model 模型 权限"),
            new SettingCategory("mcp", "MCP", "🔗", "MCP 模型上下文协议 tools 令牌 token 自动化"),
            new SettingCategory("shortcuts", "快捷键", "⌨", "快捷键 shortcut 键盘 key 热键 命令面板 分屏 标签"),
            new SettingCategory("updates", "更新", "⬆", "更新 update 升级 版本 channel 自动检查"),
            new SettingCategory("about", "关于", "ℹ", "关于 about 版本 version 数据目录 运行时 许可"),
        ];
        TerminalSubpageOptions =
        [
            new SubpageOption("display", "显示"),
            new SubpageOption("input", "输入与剪贴板"),
            new SubpageOption("shell", "本地 Shell"),
            new SubpageOption("automation", "行为与自动化"),
        ];
        Shortcuts =
        [
            new ShortcutHelp("Ctrl/Cmd + Shift + P", "打开命令面板"),
            new ShortcutHelp("Ctrl/Cmd + Shift + T", "新建本地终端标签"),
            new ShortcutHelp("Ctrl/Cmd + Shift + N", "新建窗口"),
            new ShortcutHelp("Ctrl/Cmd + W", "关闭当前标签"),
            new ShortcutHelp("Ctrl + Tab / Ctrl + Shift + Tab", "切换下一个 / 上一个标签"),
            new ShortcutHelp("Ctrl/Cmd + 1…9", "切换到指定编号标签"),
            new ShortcutHelp("Ctrl/Cmd + Shift + M", "最大化 / 还原当前窗格"),
            new ShortcutHelp("Ctrl/Cmd + Shift + L", "锁定应用"),
            new ShortcutHelp("Ctrl/Cmd + F", "在终端中查找"),
            new ShortcutHelp("Ctrl/Cmd + +/-/0", "放大 / 缩小 / 重置终端字号"),
        ];
        _loading = true;
        var stored = settings.GetString("theme");
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == stored) ?? ThemeOptions[0];
        _selectedLanguage = LanguageOptions.FirstOrDefault(o => o.Value == settings.GetString("language")) ?? LanguageOptions[0];
        _selectedDarkScheme = FindSchemeOption(settings.GetString("terminal_scheme_dark"));
        _selectedLightScheme = FindSchemeOption(settings.GetString("terminal_scheme_light"));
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
        _sftpPanelWidthText = settings.GetInt("sftp_panel_width").ToString();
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
    }

    public override string Title => "设置";
    public override string Subtitle => "分类设置、搜索、安全与本地数据。";
    public IReadOnlyList<ThemeOption> ThemeOptions { get; }
    public IReadOnlyList<ThemeOption> LanguageOptions { get; }
    public IReadOnlyList<ThemeOption> ReconnectOptions { get; }
    public IReadOnlyList<ThemeOption> UpdateChannelOptions { get; }
    public IReadOnlyList<ThemeOption> TabOrientationOptions { get; }
    public IReadOnlyList<ThemeOption> TabDoubleClickOptions { get; }
    public IReadOnlyList<TerminalSchemeOption> TerminalSchemeOptions { get; }
    public IReadOnlyList<FontSizeOption> FontSizeOptions { get; }
    public IReadOnlyList<ScrollbackOption> ScrollbackOptions { get; }
    public IReadOnlyList<ThemeOption> ClipboardPolicyOptions { get; }
    public IReadOnlyList<CursorShapeOption> CursorShapeOptions { get; }
    public IReadOnlyList<ParallelOption> ParallelOptions { get; }
    public IReadOnlyList<ConflictPolicyUiOption> ConflictPolicyOptions { get; }
    public ObservableCollection<SettingCategory> Categories { get; }
    public IReadOnlyList<SubpageOption> TerminalSubpageOptions { get; }
    public IReadOnlyList<ShortcutHelp> Shortcuts { get; }
    public System.Collections.ObjectModel.ObservableCollection<SettingCategory> FilteredCategories { get; } = [];
    public string DataDirectory { get; init; } = string.Empty;
    public string Version => AppVersion.Value;
    public string LanguageValue => _settings.GetString("language");
    public string TerminalFontSize => _settings.GetInt("terminal_font_size").ToString();
    public string Scrollback => _settings.GetBool("terminal_scrollback_unlimited")
        ? "无限"
        : _settings.GetInt("terminal_scrollback").ToString();
    public string VaultStatus
    {
        get
        {
            if (_vault is null) return "不可用";
            if (!_vault.IsUnlocked)
                return _vault.HasMasterPassword ? "已锁定（需要主密码）" : "已锁定";
            try
            {
                var count = _vault.ListNames().Count;
                return _vault.HasMasterPassword
                    ? $"已解锁 · {count} 条加密条目 · 已设置主密码"
                    : $"已解锁 · {count} 条加密条目 · 未设置主密码";
            }
            catch (Attoy.Security.VaultException) { return "已锁定"; }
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
    public string AppLockStatus => _appLock is null ? "不可用" : !_appLock.HasPassword ? "未设置" : _appLock.IsLocked ? "已锁定" : "已设置 · 未锁定";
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
        "backup-sync" => "加密备份与多端同步属于阶段 3 能力：当前阶段的数据保存在本机 config.db/known_hosts/保险库，设置页已为后续备份/同步入口预留分类。",
        "ai" => "AI 助手、服务商与模型权限属于阶段 2/3 能力，当前阶段未启用模型调用。",
        "mcp" => "MCP 服务端/工具/令牌管理属于阶段 2/3 能力，当前阶段未启用 MCP。",
        _ => string.Empty,
    };
    public bool HasCategoryDescription => !string.IsNullOrEmpty(CurrentCategoryDescription);
    public bool IsShortcutsCategory => SelectedCategory?.Id == "shortcuts";
    public bool IsUpdatesCategory => SelectedCategory?.Id == "updates";
    public bool IsAboutCategory => SelectedCategory?.Id == "about";
    public bool HasCategoryResults => FilteredCategories.Count > 0;
    public string SearchStatus => string.IsNullOrWhiteSpace(SearchQuery)
        ? string.Empty
        : FilteredCategories.Count == 0
            ? "没有匹配的设置分类。"
            : $"匹配 {FilteredCategories.Count} 个分类 · 当前：{SelectedCategory?.Title}";

    public event Action? VaultUnlockRequested;
    public event Action? VaultSetPasswordRequested;
    public event Action? VaultChangePasswordRequested;
    public event Action? VaultRemovePasswordRequested;
    public event Action? AppLockSetRequested;
    public event Action? AppLockClearRequested;
    public event Action? LockAppRequested;
    public event Action? TerminalSchemeChanged;
    public event Action? TerminalPreferencesChanged;
    public event Action? UpdateCheckRequested;
    public event Action? SettingsResetAll;
    public event Action? SftpSettingsChanged;
    public event Action? WorkspaceSettingsChanged;
    public event Action? LanguageChanged;

    [ObservableProperty] private ThemeOption _selectedTheme;
    [ObservableProperty] private ThemeOption _selectedLanguage;
    [ObservableProperty] private TerminalSchemeOption _selectedDarkScheme;
    [ObservableProperty] private TerminalSchemeOption _selectedLightScheme;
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
    [ObservableProperty] private string _sftpPanelWidthText;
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
    [ObservableProperty] private string _updateStatusText = "尚未检查更新。";
    [ObservableProperty] private bool _isRemovePasswordConfirming;
    [ObservableProperty] private bool _isResetAllConfirming;

    private static string FormatNumber(double value) =>
        value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    partial void OnSelectedCategoryChanged(SettingCategory? value)
    {
        NotifyCategoryVisibility();
        OnPropertyChanged(nameof(SearchStatus));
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
    }

    /// <summary>Updates category titles when the UI language changes.</summary>
    public void ApplyLanguage(string language)
    {
        var selectedId = SelectedCategory?.Id;
        for (var i = 0; i < Categories.Count; i++)
        {
            var category = Categories[i];
            var title = Localization.CategoryTitle(language, category.Id, category.Title);
            if (category.Title != title) Categories[i] = category with { Title = title };
        }
        if (selectedId is not null)
            SelectedCategory = Categories.FirstOrDefault(category => category.Id == selectedId) ?? Categories.FirstOrDefault();
        RefreshFilteredCategories();
        OnPropertyChanged(nameof(SearchStatus));
    }

    private static IReadOnlyList<string> KeysForCategory(string id) => id switch
    {
        "general" => ["notifications_enabled", "bell_notifications", "session_restore", "tray_enabled", "close_to_tray", "global_hotkey_show"],
        "appearance" => ["theme", "language", "terminal_scheme_dark", "terminal_scheme_light", "tab_orientation", "max_tabs", "tab_hover_switch", "tab_double_click_action"],
        "terminal" => ["terminal_font_size", "terminal_font_family", "terminal_scrollback", "terminal_scrollback_unlimited",
            "terminal_copy_on_select", "terminal_right_click_paste", "terminal_clipboard", "terminal_padding",
            "terminal_line_height", "terminal_cursor_shape", "terminal_cursor_blink", "terminal_intense_bold",
            "terminal_background_opacity", "terminal_background_image", "local_shell_path", "local_shell_args", "local_shell_env"],
        "connection" => ["connection_timeout_seconds", "connection_keepalive_seconds", "connection_reconnect", "outbound_proxy_profile"],
        "files" => ["sftp_parallel", "sftp_keep_times", "sftp_compress_folders", "sftp_follow", "sftp_terminal_follow", "sftp_panel_width", "sftp_auto_open", "sftp_conflict_policy"],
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
            if (id is "appearance" or "general") WorkspaceSettingsChanged?.Invoke();
            SettingsResetAll?.Invoke();
            StatusMessage = keys.Count == 0 ? "当前分类没有可恢复的本地设置项。" : $"已恢复「{SelectedCategory?.Title}」分类默认设置。";
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "恢复当前分类默认失败：" + ex.Message;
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
        OnPropertyChanged(nameof(SearchStatus));
    }

    private void RefreshFilteredCategories()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        FilteredCategories.Clear();
        foreach (var category in Categories)
        {
            if (query.Length == 0 ||
                category.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                category.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                category.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredCategories.Add(category);
            }
        }
        if (query.Length == 0 && SelectedCategory is not null && !FilteredCategories.Contains(SelectedCategory))
            SelectedCategory = FilteredCategories.FirstOrDefault();
    }

    [RelayCommand]
    private void SelectCategory(SettingCategory? category)
    {
        if (category is not null) SelectedCategory = category;
    }

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        try
        {
            _settings.Set("theme", value.Value);
            _applyTheme(value.Value);
            StatusMessage = $"已保存主题设置：{value.Label}";
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "保存主题失败：" + ex.Message;
        }
    }

    partial void OnSelectedLanguageChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("language", value.Value, $"已保存语言设置：{value.Label}");
        LanguageChanged?.Invoke();
    }

    partial void OnSelectedDarkSchemeChanged(TerminalSchemeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalScheme("terminal_scheme_dark", value);
    }

    partial void OnSelectedLightSchemeChanged(TerminalSchemeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalScheme("terminal_scheme_light", value);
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
            SaveSetting("connection_timeout_seconds", seconds, "已保存连接超时。");
    }

    partial void OnConnectionKeepAliveTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var seconds) && seconds is >= 0 and <= 3600)
            SaveSetting("connection_keepalive_seconds", seconds, "已保存保活间隔。");
    }

    partial void OnSelectedReconnectChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("connection_reconnect", value.Value, "已保存重连策略。");
    }

    partial void OnOutboundProxyProfileChanged(string value)
    {
        if (_loading) return;
        SaveSetting("outbound_proxy_profile", (value ?? string.Empty).Trim(), "已保存全局出站代理配置。");
    }

    partial void OnSelectedParallelChanged(ParallelOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("sftp_parallel", value.Value, "已保存传输并发数。");
    }

    partial void OnSftpKeepTimesChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_keep_times", value ? "on" : "off", "已保存文件时间选项。");
    }

    partial void OnSftpFollowChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_follow", value ? "on" : "off", "已保存目录跟随选项。");
    }

    partial void OnSftpCompressFoldersChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_compress_folders", value, "已保存文件夹压缩选项。");
    }

    partial void OnSftpTerminalFollowChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_terminal_follow", value, "已保存终端目录跟随选项。");
    }

    partial void OnSftpPanelWidthTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var width) && width is >= 260 and <= 900)
            SaveSetting("sftp_panel_width", width, "已保存文件面板宽度。", raiseTerminal: false);
    }

    partial void OnSftpAutoOpenChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_auto_open", value, "已保存自动打开文件面板设置。");
    }

    partial void OnSelectedConflictPolicyChanged(ConflictPolicyUiOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("sftp_conflict_policy", value.Value, "已保存文件冲突策略。");
    }

    partial void OnNotificationsEnabledChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("notifications_enabled", value, "已保存通知设置。");
    }

    partial void OnBellNotificationsChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("bell_notifications", value, "已保存响铃通知设置。");
    }

    partial void OnSessionRestoreChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("session_restore", value, "已保存会话恢复设置。");
    }

    partial void OnTrayEnabledChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("tray_enabled", value, "已保存托盘设置。");
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("close_to_tray", value, "已保存关闭到托盘设置。");
    }

    partial void OnGlobalHotkeyChanged(string value)
    {
        if (_loading) return;
        SaveSetting("global_hotkey_show", (value ?? string.Empty).Trim(), "已保存全局热键。");
    }

    partial void OnSelectedUpdateChannelChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("update_channel", value.Value, "已保存更新通道。");
    }

    partial void OnUpdateAutoCheckChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("update_auto_check", value, "已保存自动检查更新设置。");
    }

    partial void OnMaxTabsTextChanged(string value)
    {
        if (_loading) return;
        if (int.TryParse((value ?? string.Empty).Trim(), out var max) && max is >= 2 and <= 32)
            SaveSetting("max_tabs", max, "已保存标签数量上限。", workspace: true);
    }

    partial void OnTabHoverSwitchChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("tab_hover_switch", value, "已保存悬停切换标签设置。", workspace: true);
    }

    partial void OnSelectedTabOrientationChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("tab_orientation", value.Value, "已保存标签栏方向。", workspace: true);
    }

    partial void OnSelectedTabDoubleClickChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("tab_double_click_action", value.Value, "已保存双击标签行为。", workspace: true);
    }

    private void SaveSetting<T>(string key, T value, string message, bool raiseTerminal = false, bool workspace = false)
    {
        try
        {
            _settings.Set(key, value);
            StatusMessage = message;
            if (raiseTerminal) TerminalPreferencesChanged?.Invoke();
            if (key.StartsWith("sftp_", StringComparison.Ordinal)) SftpSettingsChanged?.Invoke();
            if (workspace || key.StartsWith("tab_", StringComparison.Ordinal) || key == "max_tabs") WorkspaceSettingsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "保存设置失败：" + ex.Message;
        }
    }

    private void SaveTerminalPreference<T>(string key, T value)
    {
        try
        {
            _settings.Set(key, value);
            StatusMessage = "已保存终端设置。";
            TerminalPreferencesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "保存终端设置失败：" + ex.Message;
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
        SelectedLanguage = LanguageOptions.FirstOrDefault(o => o.Value == _settings.GetString("language")) ?? LanguageOptions[0];
        SelectedDarkScheme = FindSchemeOption(_settings.GetString("terminal_scheme_dark"));
        SelectedLightScheme = FindSchemeOption(_settings.GetString("terminal_scheme_light"));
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
        SftpPanelWidthText = _settings.GetInt("sftp_panel_width").ToString();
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
    }

    private void SaveTerminalScheme(string key, TerminalSchemeOption option)
    {
        try
        {
            _settings.Set(key, option.Value);
            StatusMessage = $"已保存终端配色：{option.Label}";
            TerminalSchemeChanged?.Invoke();
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "保存终端配色失败：" + ex.Message;
        }
    }

    private TerminalSchemeOption FindSchemeOption(string? value) =>
        TerminalSchemeOptions.FirstOrDefault(option =>
            string.Equals(option.Value, value ?? string.Empty, StringComparison.Ordinal)) ?? TerminalSchemeOptions[0];

    private void SyncTerminalSchemes()
    {
        _loading = true;
        SelectedDarkScheme = FindSchemeOption(_settings.GetString("terminal_scheme_dark"));
        SelectedLightScheme = FindSchemeOption(_settings.GetString("terminal_scheme_light"));
        _loading = false;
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
            ? "保险库已锁定；可使用主密码解锁。"
            : "保险库已锁定；重启应用会使用系统凭据重新解锁。";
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
        UpdateStatusText = "正在检查更新…";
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
            StatusMessage = "已恢复全部设置的默认值。";
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "恢复全部默认失败：" + ex.Message;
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
                     })
            {
                _settings.Reset(key);
            }
            SyncTerminalSchemes();
            SyncTerminalPreferenceControls();
            OnPropertyChanged(nameof(TerminalFontSize));
            OnPropertyChanged(nameof(Scrollback));
            TerminalSchemeChanged?.Invoke();
            TerminalPreferencesChanged?.Invoke();
            StatusMessage = "已恢复终端默认设置。";
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "恢复默认失败：" + ex.Message;
        }
    }

    public void RefreshFromSettings()
    {
        SyncAllControls();
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
    }

    [RelayCommand]
    private void ReloadValues()
    {
        SyncAllControls();
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
        RefreshVaultState();
        StatusMessage = "已刷新本地设置摘要。";
    }
}
