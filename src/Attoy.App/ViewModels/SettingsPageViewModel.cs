using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Highlights;
using Attoy.Ai;
using Attoy.Core.Identities;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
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
public sealed record SettingSearchItem(string Title, string CategoryId, string? Subpage, string Keywords);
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
public sealed record AiProviderItem(AiProvider Provider)
{
    public string Id => Provider.Id;
    public string Name => Provider.Name;
    public string Summary => $"{Provider.Kind} · {Provider.Model} · {Provider.Endpoint}";
}
public sealed record ShortcutBindingItem(string CommandId, string Title, string Category, string Gesture, string DefaultGesture)
{
    public string GestureDisplay => string.IsNullOrEmpty(Gesture) ? "(未绑定)" : Gesture;
    public string DefaultDisplay => string.IsNullOrEmpty(DefaultGesture) ? "(无)" : DefaultGesture;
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
    public string Summary => $"{Rule.Action} · 优先级 {Rule.Priority} · {(Rule.Enabled ? "启用" : "停用")}" +
        (string.IsNullOrEmpty(Rule.Scope) ? " · 全部主机" : $" · 范围 {Rule.Scope}") +
        (Rule.SendWithoutConfirm ? " · 免确认" : " · 发送前确认");
    public string Detail => $"{(string.IsNullOrEmpty(Rule.Pattern) ? "(任意提示)" : Rule.Pattern)} → {IdentityLabel}" +
        (string.IsNullOrEmpty(Rule.Text) ? string.Empty : $" / {Rule.Text}");
}
public sealed record TriggerRuleItem(TriggerRule Rule)
{
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string Pattern => Rule.Pattern;
    public string Summary => $"{TriggerValidator.ActionLabel(Rule.Actions[0].Kind)} · {(Rule.Enabled ? "启用" : "停用")} · {(Rule.IsRegex ? "正则" : "文本")}" +
        (Rule.OncePerSession ? " · 每会话一次" : string.Empty);
}
public sealed record TriggerActionOption(TriggerActionKind Value, string Label);
public sealed record HighlightRuleListItem(HighlightRule Rule)
{
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string Summary => $"{(Rule.IsRegex ? "正则" : "文本")} · {(Rule.Enabled ? "启用" : "停用")} · {Rule.Color} · 优先级 {Rule.Priority}";
    public string Pattern => Rule.Pattern;
}

public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly Action<string> _applyTheme;
    private readonly Attoy.Security.VaultStore? _vault;
    private readonly Attoy.Security.AppLockService? _appLock;
    private readonly HighlightCatalog? _highlights;
    private readonly TriggerCatalog? _triggers;
    private readonly IdentityCatalog? _identities;
    private readonly AutofillCatalog? _autofill;
    private readonly AiProviderCatalog? _aiProviders;
    private readonly IAiProviderClient? _aiClient;
    private CommandRegistry? _commands;
    private CommandShortcutStore? _shortcutStore;
    private Action? _applySidebar;
    private bool _loadingSidebar;
    private bool _loading;

    public SettingsPageViewModel(SettingsService settings, Action<string> applyTheme, Attoy.Security.VaultStore? vault = null, Attoy.Security.AppLockService? appLock = null, HighlightCatalog? highlights = null, TriggerCatalog? triggers = null, IdentityCatalog? identities = null, AutofillCatalog? autofill = null, AiProviderCatalog? aiProviders = null, IAiProviderClient? aiClient = null)
    {
        _settings = settings;
        _applyTheme = applyTheme;
        _vault = vault;
        _appLock = appLock;
        _highlights = highlights;
        _triggers = triggers;
        _identities = identities;
        _autofill = autofill;
        _aiProviders = aiProviders;
        _aiClient = aiClient;
        AiProviderKindOptions =
        [
            new(AiProviderKind.OpenAiCompatible, "OpenAI 兼容"),
            new(AiProviderKind.Anthropic, "Anthropic"),
        ];
        _selectedAiProviderKind = AiProviderKindOptions[0];
        _selectedTriggerAction = TriggerActionOptions[0];
        _selectedAutofillAction = AutofillActionOptions[0];
        _selectedAutofillIdentity = new AutofillIdentityOption(string.Empty, "无（使用固定文本）");
        ToastPositionOptions =
        [
            new ThemeOption("top-right", "右上"),
            new ThemeOption("top-center", "顶部居中"),
            new ThemeOption("top-left", "左上"),
            new ThemeOption("bottom-right", "右下"),
            new ThemeOption("bottom-center", "底部居中"),
            new ThemeOption("bottom-left", "左下"),
        ];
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
        _selectedToastPosition = ToastPositionOptions.FirstOrDefault(o => o.Value == settings.GetString("toast_position")) ?? ToastPositionOptions[0];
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
        _sftpDownloadArchive = settings.GetBool("sftp_download_archive");
        _localOnlyMode = settings.GetBool("local_only_mode");
        _knownHostsAcceptNew = settings.GetBool("known_hosts_accept_new");
        _shellIntegration = settings.GetBool("shell_integration");
        _inputCompatibility = settings.GetBool("input_compatibility");
        _terminalFollowFilePanel = settings.GetBool("terminal_follow_file_panel");
        _sessionLogInput = settings.GetBool("session_log_input");
        _commandHistoryEnabled = settings.GetBool("command_history_enabled");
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
        RefreshVaultEntries();
        RefreshAiProviders();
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
    public System.Collections.ObjectModel.ObservableCollection<SettingSearchItem> FilteredSettingItems { get; } = [];
    public IReadOnlyList<SettingSearchItem> SettingEntries { get; } =
    [
        new("界面主题", "appearance", null, "theme 主题 深色 浅色 跟随系统"),
        new("界面语言", "appearance", null, "language 语言 中文 英文"),
        new("应用内提示位置", "appearance", null, "toast 提示 位置"),
        new("纯本地终端模式", "appearance", null, "local only 本地 精简"),
        new("终端配色", "appearance", null, "scheme 配色 dracula nord"),
        new("标签栏方向 / 最大标签数", "appearance", null, "tab 标签 垂直 水平 数量"),
        new("终端字号 / 字体", "terminal", "display", "font 字号 字体 回滚 光标 内边距 行高 背景"),
        new("选中复制 / 右键粘贴 / OSC 52", "terminal", "input", "clipboard 剪贴板 粘贴 复制"),
        new("本地 Shell / 环境变量", "terminal", "shell", "shell 本地 wsl 自定义 环境变量"),
        new("Shell 集成 / 输入兼容 / 命令历史", "terminal", "automation", "shell integration 命令块 输入 历史 自动填充 高亮 触发器"),
        new("连接超时 / 保活 / 重连", "connection", null, "timeout keepalive reconnect 连接"),
        new("出站代理 / accept-new", "connection", null, "proxy 代理 accept-new known_hosts"),
        new("文件传输并发 / 冲突策略", "files", null, "sftp parallel conflict 冲突 并发"),
        new("下载归档 / 目录跟随", "files", null, "download archive 归档 跟随"),
        new("应用锁 / 保险库", "security", null, "lock vault 应用锁 保险库 主密码"),
        new("密码身份 / 自动填充规则", "security", null, "identity autofill 身份 自动填充"),
        new("备份与同步", "backup-sync", null, "backup sync 备份 同步"),
        new("AI 助手", "ai", null, "ai assistant 服务商 模型"),
        new("MCP", "mcp", null, "mcp token 令牌"),
        new("快捷键", "shortcuts", null, "shortcut 快捷键"),
        new("更新", "updates", null, "update 更新 自动检查"),
        new("关于 / 诊断 / 隐私清理", "about", null, "about diagnostics privacy 诊断 清理 日志"),
    ];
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
        : FilteredCategories.Count == 0 && FilteredSettingItems.Count == 0
            ? "没有匹配的设置分类或设置项。"
            : $"匹配 {FilteredCategories.Count} 个分类 · {FilteredSettingItems.Count} 个设置项 · 当前：{SelectedCategory?.Title}";
    public bool HasFilteredSettingItems => FilteredSettingItems.Count > 0;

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
    public event Action? ExportDiagnosticsRequested;
    public event Action? HighlightRulesChanged;
    public event Action? TriggerRulesChanged;
    public event Action? ClearCommandHistoryRequested;
    public event Action? ClearSessionLogsRequested;
    public event Action? ClearFinishedTransfersRequested;

    [ObservableProperty] private ThemeOption _selectedTheme;
    [ObservableProperty] private ThemeOption _selectedToastPosition;
    public IReadOnlyList<ThemeOption> ToastPositionOptions { get; }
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
    [ObservableProperty] private bool _sftpDownloadArchive;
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
    [ObservableProperty] private bool _terminalFollowFilePanel;
    [ObservableProperty] private bool _sessionLogInput;
    [ObservableProperty] private bool _commandHistoryEnabled;
    public ObservableCollection<SidebarPageItem> SidebarPages { get; } = [];
    public ObservableCollection<AiProviderItem> AiProviders { get; } = [];
    public IReadOnlyList<AiProviderKindOption> AiProviderKindOptions { get; }
    [ObservableProperty] private AiProviderItem? _selectedAiProvider;
    [ObservableProperty] private string _aiProviderName = string.Empty;
    [ObservableProperty] private AiProviderKindOption _selectedAiProviderKind;
    [ObservableProperty] private string _aiProviderEndpoint = "https://api.openai.com/v1";
    [ObservableProperty] private string _aiProviderModel = string.Empty;
    [ObservableProperty] private string _aiProviderApiKey = string.Empty;
    [ObservableProperty] private string _aiProviderStatusMessage = string.Empty;
    [ObservableProperty] private string _aiProviderModelsStatus = string.Empty;
    public ObservableCollection<string> AiModels { get; } = [];
    public bool HasAiProviderStatus => !string.IsNullOrWhiteSpace(AiProviderStatusMessage);
    public bool HasAiProviderModelsStatus => !string.IsNullOrWhiteSpace(AiProviderModelsStatus);
    partial void OnAiProviderModelsStatusChanged(string value) => OnPropertyChanged(nameof(HasAiProviderModelsStatus));
    public ObservableCollection<ShortcutBindingItem> EditableShortcuts { get; } = [];
    [ObservableProperty] private ShortcutBindingItem? _selectedShortcut;
    [ObservableProperty] private string _shortcutGestureInput = string.Empty;
    [ObservableProperty] private string _shortcutStatusMessage = string.Empty;
    public bool HasShortcutStatus => !string.IsNullOrWhiteSpace(ShortcutStatusMessage);
    public ObservableCollection<HighlightRuleListItem> HighlightRules { get; } = [];
    [ObservableProperty] private HighlightRuleListItem? _selectedHighlightRule;
    [ObservableProperty] private string _highlightName = string.Empty;
    [ObservableProperty] private string _highlightPattern = string.Empty;
    [ObservableProperty] private string _highlightColor = "yellow";
    [ObservableProperty] private bool _highlightRegex;
    [ObservableProperty] private bool _highlightCaseSensitive;
    [ObservableProperty] private string _highlightStatusMessage = string.Empty;
    public bool HasHighlightStatus => !string.IsNullOrWhiteSpace(HighlightStatusMessage);
    public int BuiltInHighlightCount => BuiltInHighlightRules.All.Count;
    public ObservableCollection<TriggerRuleItem> TriggerRules { get; } = [];
    [ObservableProperty] private TriggerRuleItem? _selectedTriggerRule;
    [ObservableProperty] private string _triggerName = string.Empty;
    [ObservableProperty] private string _triggerPattern = string.Empty;
    [ObservableProperty] private bool _triggerRegex = true;
    [ObservableProperty] private bool _triggerCaseSensitive;
    [ObservableProperty] private bool _triggerInstant;
    [ObservableProperty] private bool _triggerOncePerSession;
    [ObservableProperty] private string _triggerCooldownText = "0";
    [ObservableProperty] private TriggerActionOption _selectedTriggerAction;
    [ObservableProperty] private string _triggerActionText = string.Empty;
    [ObservableProperty] private bool _triggerActionAppendEnter;
    [ObservableProperty] private string _triggerStatusMessage = string.Empty;
    public bool HasTriggerStatus => !string.IsNullOrWhiteSpace(TriggerStatusMessage);
    public ObservableCollection<IdentityListItem> Identities { get; } = [];
    [ObservableProperty] private IdentityListItem? _selectedIdentity;
    [ObservableProperty] private string _identityName = string.Empty;
    [ObservableProperty] private string _identityUsername = string.Empty;
    [ObservableProperty] private string _identityPassword = string.Empty;
    [ObservableProperty] private string _identityStatusMessage = string.Empty;
    public bool HasIdentityStatus => !string.IsNullOrWhiteSpace(IdentityStatusMessage);
    public ObservableCollection<AutofillRuleItem> AutofillRules { get; } = [];
    public ObservableCollection<AutofillIdentityOption> AutofillIdentityOptions { get; } = [];
    [ObservableProperty] private AutofillRuleItem? _selectedAutofillRule;
    [ObservableProperty] private string _autofillName = string.Empty;
    [ObservableProperty] private string _autofillPattern = string.Empty;
    [ObservableProperty] private bool _autofillRegex;
    [ObservableProperty] private AutofillActionOption _selectedAutofillAction;
    [ObservableProperty] private AutofillIdentityOption _selectedAutofillIdentity;
    [ObservableProperty] private string _autofillText = string.Empty;
    [ObservableProperty] private string _autofillScope = string.Empty;
    [ObservableProperty] private bool _autofillSendWithoutConfirm;
    [ObservableProperty] private string _autofillPriorityText = "10";
    [ObservableProperty] private string _autofillStatusMessage = string.Empty;
    public bool HasAutofillStatus => !string.IsNullOrWhiteSpace(AutofillStatusMessage);
    public IReadOnlyList<AutofillActionOption> AutofillActionOptions { get; } =
    [
        new(AutofillActionKind.Password, "发送密码"),
        new(AutofillActionKind.Text, "发送固定文本"),
        new(AutofillActionKind.Totp, "发送 TOTP 验证码"),
    ];
    public IReadOnlyList<TriggerActionOption> TriggerActionOptions { get; } =
    [
        new(TriggerActionKind.Notify, "发送通知"),
        new(TriggerActionKind.Alert, "弹出提示"),
        new(TriggerActionKind.SendText, "发送文本"),
        new(TriggerActionKind.RingBell, "响铃"),
        new(TriggerActionKind.SetTitle, "设置标题"),
    ];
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
        "appearance" => ["theme", "language", "toast_position", "local_only_mode", "terminal_scheme_dark", "terminal_scheme_light", "tab_orientation", "max_tabs", "tab_hover_switch", "tab_double_click_action"],
        "terminal" => ["terminal_font_size", "terminal_font_family", "terminal_scrollback", "terminal_scrollback_unlimited",
            "terminal_copy_on_select", "terminal_right_click_paste", "terminal_clipboard", "terminal_padding",
            "terminal_line_height", "terminal_cursor_shape", "terminal_cursor_blink", "terminal_intense_bold",
            "terminal_background_opacity", "terminal_background_image", "local_shell_path", "local_shell_args", "local_shell_env"],
        "connection" => ["connection_timeout_seconds", "connection_keepalive_seconds", "connection_reconnect", "outbound_proxy_profile", "known_hosts_accept_new"],
        "files" => ["sftp_parallel", "sftp_keep_times", "sftp_compress_folders", "sftp_follow", "sftp_terminal_follow", "sftp_download_archive", "sftp_panel_width", "sftp_auto_open", "sftp_conflict_policy"],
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
        OnPropertyChanged(nameof(HasFilteredSettingItems));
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
        FilteredSettingItems.Clear();
        if (query.Length > 0)
        {
            foreach (var item in SettingEntries)
            {
                if (item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    item.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase))
                    FilteredSettingItems.Add(item);
            }
        }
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
        if (item.CategoryId == "terminal" && item.Subpage is not null)
        {
            var subpage = TerminalSubpageOptions.FirstOrDefault(o => o.Value == item.Subpage);
            if (subpage is not null) TerminalSubpage = subpage;
        }
    }

    partial void OnSelectedToastPositionChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("toast_position", value.Value, $"已保存 toast 位置：{value.Label}。");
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

    partial void OnShellIntegrationChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("shell_integration", value);
        StatusMessage = value ? "已启用 Shell 集成（新开的本地终端生效）。" : "已关闭 Shell 集成（新开的本地终端生效）。";
    }

    partial void OnInputCompatibilityChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("input_compatibility", value);
        StatusMessage = value ? "已启用输入兼容性检查。" : "已关闭输入兼容性检查。";
    }

    partial void OnCommandHistoryEnabledChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("command_history_enabled", value, value ? "已开启本地命令历史记录。" : "已关闭命令历史记录。");
    }

    partial void OnSessionLogInputChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("session_log_input", value, value ? "已开启会话日志输入采集（仅本机）。" : "已关闭会话日志输入采集。");
    }

    partial void OnTerminalFollowFilePanelChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("terminal_follow_file_panel", value, "已保存终端跟随文件面板选项。");
    }

    partial void OnLocalOnlyModeChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("local_only_mode", value, value ? "已进入纯本地终端模式（SSH 标签保持连接）。" : "已退出纯本地终端模式。");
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
            catch (Exception ex) { VaultEntryStatus = "读取保险库条目失败：" + ex.Message; }
        }
        OnPropertyChanged(nameof(HasVaultEntries));
    }

    [RelayCommand]
    private void DeleteVaultEntry()
    {
        if (_vault is null || !_vault.IsUnlocked) { VaultEntryStatus = "保险库未解锁。"; return; }
        if (string.IsNullOrWhiteSpace(SelectedVaultEntry)) { VaultEntryStatus = "请选择要删除的保险库条目。"; return; }
        try
        {
            var name = SelectedVaultEntry;
            _vault.DeleteSecret(name);
            SelectedVaultEntry = null;
            RefreshVaultEntries();
            VaultEntryStatus = "已删除保险库条目：" + name;
        }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Security.VaultLockedException)
        {
            VaultEntryStatus = "删除失败：" + ex.Message;
        }
    }

    partial void OnSftpDownloadArchiveChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("sftp_download_archive", value, value ? "下载将按服务器地址和日期归档。" : "下载将保存到当前本地目录。");
    }

    partial void OnKnownHostsAcceptNewChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("known_hosts_accept_new", value, value ? "已启用 accept-new：仅新主机自动信任，变更仍提示。" : "已关闭 accept-new：未知主机需手动确认。");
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
            if (key.StartsWith("sftp_", StringComparison.Ordinal) || key == "terminal_follow_file_panel" || key == "sftp_terminal_follow") SftpSettingsChanged?.Invoke();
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
        SelectedToastPosition = ToastPositionOptions.FirstOrDefault(o => o.Value == _settings.GetString("toast_position")) ?? ToastPositionOptions[0];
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
        SftpDownloadArchive = _settings.GetBool("sftp_download_archive");
        LocalOnlyMode = _settings.GetBool("local_only_mode");
        KnownHostsAcceptNew = _settings.GetBool("known_hosts_accept_new");
        ShellIntegration = _settings.GetBool("shell_integration");
        InputCompatibility = _settings.GetBool("input_compatibility");
        TerminalFollowFilePanel = _settings.GetBool("terminal_follow_file_panel");
        SessionLogInput = _settings.GetBool("session_log_input");
        CommandHistoryEnabled = _settings.GetBool("command_history_enabled");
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

    public void RefreshHighlightRules()
    {
        HighlightRules.Clear();
        if (_highlights is null) return;
        try
        {
            foreach (var rule in _highlights.List()) HighlightRules.Add(new HighlightRuleListItem(rule));
        }
        catch (Exception ex)
        {
            HighlightStatusMessage = "读取高亮规则失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void AddHighlightRule()
    {
        if (_highlights is null) { HighlightStatusMessage = "高亮规则不可用。"; return; }
        try
        {
            var rule = new HighlightRule
            {
                Name = HighlightName,
                Pattern = HighlightPattern,
                IsRegex = HighlightRegex,
                CaseSensitive = HighlightCaseSensitive,
                Color = HighlightColor,
                Priority = 10,
            };
            var saved = _highlights.Add(rule);
            RefreshHighlightRules();
            HighlightName = string.Empty;
            HighlightPattern = string.Empty;
            HighlightStatusMessage = $"已添加高亮规则：{saved.Name}";
            HighlightRulesChanged?.Invoke();
        }
        catch (HighlightValidationException ex)
        {
            HighlightStatusMessage = string.Join("；", ex.Errors);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigStoreException)
        {
            HighlightStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteHighlightRule()
    {
        if (_highlights is null || SelectedHighlightRule is null) { HighlightStatusMessage = "请选择要删除的自定义规则。"; return; }
        try
        {
            _highlights.Delete(SelectedHighlightRule.Id);
            SelectedHighlightRule = null;
            RefreshHighlightRules();
            HighlightStatusMessage = "高亮规则已删除。";
            HighlightRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            HighlightStatusMessage = "删除失败：" + ex.Message;
        }
    }

    public void ImportHighlightRules(string path)
    {
        if (_highlights is null) { HighlightStatusMessage = "高亮规则不可用。"; return; }
        try
        {
            var parsed = HighlightRuleImportExport.Parse(File.ReadAllText(path));
            var existing = _highlights.List();
            var added = 0;
            foreach (var rule in parsed.Rules)
            {
                if (existing.Any(e => e.Pattern == rule.Pattern && e.IsRegex == rule.IsRegex && e.CaseSensitive == rule.CaseSensitive)) continue;
                _highlights.Add(rule);
                added++;
            }
            RefreshHighlightRules();
            HighlightRulesChanged?.Invoke();
            HighlightStatusMessage = $"已导入 {added} 条高亮规则" + (parsed.Skipped > 0 ? $"，跳过 {parsed.Skipped} 条" : string.Empty) +
                (parsed.Messages.Count > 0 ? " · " + string.Join("；", parsed.Messages.Take(2)) : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HighlightValidationException or System.Text.Json.JsonException)
        {
            HighlightStatusMessage = "导入失败：" + ex.Message;
        }
    }

    public void ExportHighlightRules(string path)
    {
        if (_highlights is null) { HighlightStatusMessage = "高亮规则不可用。"; return; }
        try
        {
            File.WriteAllText(path, HighlightRuleImportExport.ExportJson(_highlights.List()));
            HighlightStatusMessage = "已导出高亮规则：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HighlightStatusMessage = "导出失败：" + ex.Message;
        }
    }

    public void RefreshTriggerRules()
    {
        TriggerRules.Clear();
        if (_triggers is null) return;
        try
        {
            foreach (var rule in _triggers.List()) TriggerRules.Add(new TriggerRuleItem(rule));
        }
        catch (Exception ex) { TriggerStatusMessage = "读取触发器失败：" + ex.Message; }
    }

    [RelayCommand]
    private void AddTriggerRule()
    {
        if (_triggers is null) { TriggerStatusMessage = "触发器不可用。"; return; }
        if (!int.TryParse(TriggerCooldownText.Trim(), out var cooldown) || cooldown is < 0 or > 3600)
        {
            TriggerStatusMessage = "冷却时间必须是 0–3600 的整数。";
            return;
        }
        try
        {
            var rule = new TriggerRule
            {
                Name = TriggerName,
                Pattern = TriggerPattern,
                IsRegex = TriggerRegex,
                CaseSensitive = TriggerCaseSensitive,
                Instant = TriggerInstant,
                OncePerSession = TriggerOncePerSession,
                CooldownSeconds = cooldown,
                Actions = [new TriggerAction { Kind = SelectedTriggerAction.Value, Text = TriggerActionText, AppendEnter = TriggerActionAppendEnter }],
            };
            var saved = _triggers.Add(rule);
            RefreshTriggerRules();
            TriggerName = string.Empty;
            TriggerPattern = string.Empty;
            TriggerActionText = string.Empty;
            TriggerStatusMessage = $"已添加触发器：{saved.Name}";
            TriggerRulesChanged?.Invoke();
        }
        catch (TriggerValidationException ex) { TriggerStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            TriggerStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteTriggerRule()
    {
        if (_triggers is null || SelectedTriggerRule is null) { TriggerStatusMessage = "请选择要删除的触发器。"; return; }
        try
        {
            _triggers.Delete(SelectedTriggerRule.Id);
            SelectedTriggerRule = null;
            RefreshTriggerRules();
            TriggerStatusMessage = "触发器已删除。";
            TriggerRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            TriggerStatusMessage = "删除失败：" + ex.Message;
        }
    }

    public void ImportTriggerRules(string path)
    {
        if (_triggers is null) { TriggerStatusMessage = "触发器不可用。"; return; }
        try
        {
            var parsed = TriggerImportExport.Parse(File.ReadAllText(path));
            var existing = _triggers.List();
            var added = 0;
            foreach (var rule in parsed.Rules)
            {
                if (existing.Any(e => e.Pattern == rule.Pattern && e.Actions.Count == rule.Actions.Count && e.Actions[0].Kind == rule.Actions[0].Kind)) continue;
                _triggers.Add(rule);
                added++;
            }
            RefreshTriggerRules();
            TriggerRulesChanged?.Invoke();
            TriggerStatusMessage = $"已导入 {added} 条触发器" + (parsed.Skipped > 0 ? $"，跳过 {parsed.Skipped} 条" : string.Empty) +
                (parsed.Messages.Count > 0 ? " · " + string.Join("；", parsed.Messages.Take(2)) : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TriggerValidationException or System.Text.Json.JsonException)
        {
            TriggerStatusMessage = "导入失败：" + ex.Message;
        }
    }

    public void ExportTriggerRules(string path)
    {
        if (_triggers is null) { TriggerStatusMessage = "触发器不可用。"; return; }
        try
        {
            File.WriteAllText(path, TriggerImportExport.ExportJson(_triggers.List()));
            TriggerStatusMessage = "已导出触发器：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TriggerStatusMessage = "导出失败：" + ex.Message;
        }
    }

    public void RefreshIdentityAndAutofill()
    {
        Identities.Clear();
        if (_identities is not null)
        {
            try
            {
                foreach (var identity in _identities.List()) Identities.Add(new IdentityListItem(identity));
            }
            catch (Exception ex) { IdentityStatusMessage = "读取密码身份失败：" + ex.Message; }
        }
        var previousIdentity = SelectedAutofillIdentity?.Value ?? string.Empty;
        AutofillIdentityOptions.Clear();
        AutofillIdentityOptions.Add(new AutofillIdentityOption(string.Empty, "无（使用固定文本）"));
        foreach (var item in Identities) AutofillIdentityOptions.Add(new AutofillIdentityOption(item.Id, item.Summary));
        SelectedAutofillIdentity = AutofillIdentityOptions.FirstOrDefault(o => o.Value == previousIdentity) ?? AutofillIdentityOptions[0];

        AutofillRules.Clear();
        if (_autofill is not null)
        {
            try
            {
                foreach (var rule in _autofill.List())
                {
                    var identityLabel = rule.IdentityId is null ? "(固定文本)" : Identities.FirstOrDefault(i => i.Id == rule.IdentityId)?.Summary ?? "(未知身份)";
                    AutofillRules.Add(new AutofillRuleItem(rule, identityLabel));
                }
            }
            catch (Exception ex) { AutofillStatusMessage = "读取自动填充规则失败：" + ex.Message; }
        }
    }

    [RelayCommand]
    private void AddIdentity()
    {
        if (_identities is null) { IdentityStatusMessage = "密码身份不可用。"; return; }
        if (string.IsNullOrWhiteSpace(IdentityName)) { IdentityStatusMessage = "名称不能为空。"; return; }
        if (string.IsNullOrEmpty(IdentityPassword)) { IdentityStatusMessage = "密码不能为空。"; return; }
        if (_vault is null || !_vault.IsUnlocked) { IdentityStatusMessage = "保险库未解锁，无法保存密码身份。"; return; }
        try
        {
            var saved = _identities.Add(new Identity { Name = IdentityName, Username = IdentityUsername });
            _vault.SetSecret(saved.VaultName, IdentitySecret.Serialize(new IdentitySecret(IdentityPassword)));
            IdentityName = string.Empty;
            IdentityUsername = string.Empty;
            IdentityPassword = string.Empty;
            RefreshIdentityAndAutofill();
            IdentityStatusMessage = $"已保存密码身份：{saved.Name}";
        }
        catch (Exception ex) when (ex is IdentityValidationException or Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException)
        {
            IdentityStatusMessage = "保存失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteIdentity()
    {
        if (_identities is null || SelectedIdentity is null) { IdentityStatusMessage = "请选择要删除的密码身份。"; return; }
        try
        {
            _identities.Delete(SelectedIdentity.Id);
            try { _vault?.DeleteSecret(SelectedIdentity.Identity.VaultName); } catch (Exception) { }
            SelectedIdentity = null;
            RefreshIdentityAndAutofill();
            IdentityStatusMessage = "密码身份已删除。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            IdentityStatusMessage = "删除失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void AddAutofillRule()
    {
        if (_autofill is null) { AutofillStatusMessage = "自动填充规则不可用。"; return; }
        if (!int.TryParse(AutofillPriorityText.Trim(), out var priority) || priority is < -1000 or > 1000)
        {
            AutofillStatusMessage = "优先级必须是 -1000–1000 的整数。";
            return;
        }
        try
        {
            var rule = new AutofillRule
            {
                Name = AutofillName,
                Pattern = AutofillPattern,
                IsRegex = AutofillRegex,
                Action = SelectedAutofillAction.Value,
                IdentityId = string.IsNullOrEmpty(SelectedAutofillIdentity.Value) ? null : SelectedAutofillIdentity.Value,
                Text = AutofillText,
                Scope = AutofillScope,
                SendWithoutConfirm = AutofillSendWithoutConfirm,
                Priority = priority,
            };
            var saved = _autofill.Add(rule);
            AutofillName = string.Empty;
            AutofillPattern = string.Empty;
            AutofillText = string.Empty;
            AutofillScope = string.Empty;
            RefreshIdentityAndAutofill();
            AutofillStatusMessage = $"已添加自动填充规则：{saved.Name}";
        }
        catch (AutofillValidationException ex) { AutofillStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AutofillStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteAutofillRule()
    {
        if (_autofill is null || SelectedAutofillRule is null) { AutofillStatusMessage = "请选择要删除的自动填充规则。"; return; }
        try
        {
            _autofill.Delete(SelectedAutofillRule.Id);
            SelectedAutofillRule = null;
            RefreshIdentityAndAutofill();
            AutofillStatusMessage = "自动填充规则已删除。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AutofillStatusMessage = "删除失败：" + ex.Message;
        }
    }

    public void RefreshAiProviders()
    {
        AiProviders.Clear();
        if (_aiProviders is null) return;
        try
        {
            foreach (var provider in _aiProviders.List()) AiProviders.Add(new AiProviderItem(provider));
        }
        catch (Exception ex) { AiProviderStatusMessage = "读取 AI 服务商失败：" + ex.Message; }
    }

    partial void OnSelectedAiProviderChanged(AiProviderItem? value)
    {
        if (value is null) return;
        _loading = true;
        AiProviderName = value.Provider.Name;
        SelectedAiProviderKind = AiProviderKindOptions.FirstOrDefault(o => o.Value == value.Provider.Kind) ?? AiProviderKindOptions[0];
        AiProviderEndpoint = value.Provider.Endpoint;
        AiProviderModel = value.Provider.Model;
        AiProviderApiKey = string.Empty;
        AiModels.Clear();
        AiProviderModelsStatus = string.Empty;
        _loading = false;
    }

    [RelayCommand]
    private void UpdateAiProvider()
    {
        if (_aiProviders is null || SelectedAiProvider is null)
        {
            AiProviderStatusMessage = "请选择要更新的 AI 服务商。";
            return;
        }
        var id = SelectedAiProvider.Id;
        var existing = _aiProviders.Get(id);
        var revision = _aiProviders.GetRevision(id);
        if (existing is null || revision is null)
        {
            AiProviderStatusMessage = "AI 服务商不存在或已被删除。";
            return;
        }
        if (!string.IsNullOrEmpty(AiProviderApiKey) && _vault is not { IsUnlocked: true })
        {
            AiProviderStatusMessage = "保险库未解锁，无法保存 API Key；请先解锁保险库或留空 Key。";
            return;
        }
        try
        {
            var updated = _aiProviders.Update(existing with
            {
                Name = AiProviderName,
                Kind = SelectedAiProviderKind.Value,
                Endpoint = AiProviderEndpoint,
                Model = AiProviderModel,
            }, revision);
            if (!string.IsNullOrEmpty(AiProviderApiKey) && _vault is { IsUnlocked: true })
                _vault.SetSecret(updated.ApiKeyVaultName, AiProviderApiKey);
            AiProviderApiKey = string.Empty;
            RefreshAiProviders();
            SelectedAiProvider = AiProviders.FirstOrDefault(p => p.Id == updated.Id);
            AiProviderStatusMessage = "已更新 AI 服务商：" + updated.Name;
        }
        catch (AiProviderValidationException ex) { AiProviderStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AiProviderStatusMessage = "更新失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private async Task RefreshAiModelsAsync()
    {
        if (_aiClient is null) { AiProviderModelsStatus = "AI 客户端不可用。"; return; }
        var endpoint = AiProviderEndpoint?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
        {
            AiProviderModelsStatus = "请先填写有效的 Endpoint。";
            return;
        }
        var apiKey = AiProviderApiKey;
        if (string.IsNullOrWhiteSpace(apiKey) && SelectedAiProvider is not null && _vault is { IsUnlocked: true })
        {
            try { apiKey = _vault.GetSecret(SelectedAiProvider.Provider.ApiKeyVaultName); }
            catch (Exception) { }
        }
        var provider = new AiProvider
        {
            Id = SelectedAiProvider?.Id ?? string.Empty,
            Name = string.IsNullOrWhiteSpace(AiProviderName) ? "model-refresh" : AiProviderName,
            Kind = SelectedAiProviderKind.Value,
            Endpoint = endpoint,
            Model = string.IsNullOrWhiteSpace(AiProviderModel) ? "pending" : AiProviderModel,
        };
        AiProviderModelsStatus = "正在获取模型列表…";
        try
        {
            var models = await _aiClient.ListModelsAsync(provider, string.IsNullOrWhiteSpace(apiKey) ? null : apiKey);
            AiModels.Clear();
            foreach (var model in models) AiModels.Add(model);
            if (AiModels.Count > 0 && (string.IsNullOrWhiteSpace(AiProviderModel) || !AiModels.Contains(AiProviderModel)))
                AiProviderModel = AiModels[0];
            AiProviderModelsStatus = $"已获取 {AiModels.Count} 个模型。";
        }
        catch (OperationCanceledException)
        {
            AiProviderModelsStatus = "获取模型列表已取消。";
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or NotSupportedException or IOException)
        {
            AiProviderModelsStatus = "获取模型失败：" + (ex is TaskCanceledException ? "请求超时" : ex.Message);
        }
    }

    [RelayCommand]
    private void AddAiProvider()
    {
        if (_aiProviders is null) { AiProviderStatusMessage = "AI 服务商目录不可用。"; return; }
        if (SelectedAiProvider is not null)
        {
            AiProviderStatusMessage = "请先取消选择或点击「新建」再添加。";
            return;
        }
        try
        {
            var provider = _aiProviders.Add(new AiProvider
            {
                Name = AiProviderName,
                Kind = SelectedAiProviderKind.Value,
                Endpoint = AiProviderEndpoint,
                Model = AiProviderModel,
            });
            if (!string.IsNullOrEmpty(AiProviderApiKey))
            {
                if (_vault is not { IsUnlocked: true })
                {
                    _aiProviders.Delete(provider.Id);
                    AiProviderStatusMessage = "保险库未解锁，无法保存 API Key；请先解锁保险库或留空 Key。";
                    return;
                }
                _vault.SetSecret(provider.ApiKeyVaultName, AiProviderApiKey);
            }
            AiProviderName = string.Empty;
            AiProviderModel = string.Empty;
            AiProviderApiKey = string.Empty;
            SelectedAiProvider = null;
            RefreshAiProviders();
            AiProviderStatusMessage = "已添加 AI 服务商：" + provider.Name;
        }
        catch (AiProviderValidationException ex) { AiProviderStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException)
        {
            AiProviderStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteAiProvider()
    {
        if (_aiProviders is null || SelectedAiProvider is null) { AiProviderStatusMessage = "请选择要删除的 AI 服务商。"; return; }
        try
        {
            var id = SelectedAiProvider.Id;
            var vaultName = SelectedAiProvider.Provider.ApiKeyVaultName;
            _aiProviders.Delete(id);
            try { if (_vault is { IsUnlocked: true } && !string.IsNullOrEmpty(vaultName)) _vault.DeleteSecret(vaultName); } catch (Exception) { }
            SelectedAiProvider = null;
            RefreshAiProviders();
            AiProviderStatusMessage = "AI 服务商已删除。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AiProviderStatusMessage = "删除失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void NewAiProvider()
    {
        SelectedAiProvider = null;
        AiProviderName = string.Empty;
        AiProviderModel = string.Empty;
        AiProviderApiKey = string.Empty;
        AiProviderStatusMessage = string.Empty;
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
        SaveStringList("nav_hidden_pages", hidden, item.IsVisible ? $"已显示页面：{item.Title}" : $"已隐藏页面：{item.Title}");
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
        SaveStringList("nav_order", order, $"已调整页面顺序：{item.Title}");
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
            _settings.Set(key, values);
            StatusMessage = message;
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "保存页面布局失败：" + ex.Message;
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
            ShortcutStatusMessage = "请选择要修改的命令。";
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
            ShortcutStatusMessage = "快捷键格式无效（示例：CtrlOrCmd+Shift+P、Alt+F1）。";
            return;
        }
        foreach (var other in _commands.All)
        {
            if (other.Id == SelectedShortcut.CommandId) continue;
            var gesture = _commands.EffectiveGesture(other.Id);
            if (gesture is not null && CommandRegistry.Matches(gesture, key, mods))
            {
                ShortcutStatusMessage = $"快捷键与「{other.Title}」冲突：{gesture}";
                return;
            }
        }
        try
        {
            _commands.SetGestureOverride(SelectedShortcut.CommandId, input);
            _shortcutStore.SetOverride(SelectedShortcut.CommandId, input);
            RefreshEditableShortcuts();
            ShortcutStatusMessage = $"已保存快捷键：{SelectedShortcut?.Title} → {input}";
        }
        catch (Exception ex) when (ex is IOException or Attoy.Core.Records.ConfigStoreException)
        {
            ShortcutStatusMessage = "保存快捷键失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void ResetShortcut()
    {
        if (_commands is null || _shortcutStore is null || SelectedShortcut is null)
        {
            ShortcutStatusMessage = "请选择要恢复的命令。";
            return;
        }
        try
        {
            _commands.SetGestureOverride(SelectedShortcut.CommandId, null);
            _shortcutStore.SetOverride(SelectedShortcut.CommandId, null);
            RefreshEditableShortcuts();
            ShortcutGestureInput = SelectedShortcut?.Gesture ?? string.Empty;
            ShortcutStatusMessage = $"已恢复默认快捷键：{SelectedShortcut?.Title}";
        }
        catch (Exception ex) when (ex is IOException or Attoy.Core.Records.ConfigStoreException)
        {
            ShortcutStatusMessage = "恢复快捷键失败：" + ex.Message;
        }
    }

    public void RefreshFromSettings()
    {
        SyncAllControls();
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
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
        RefreshVaultState();
        StatusMessage = "已刷新本地设置摘要。";
    }
}
