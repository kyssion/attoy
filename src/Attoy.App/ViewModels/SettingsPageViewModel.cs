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
        _loading = true;
        var stored = settings.GetString("theme");
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == stored) ?? ThemeOptions[0];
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
        _localShellPath = settings.GetString("local_shell_path");
        _localShellArgs = settings.GetString("local_shell_args");
        _loading = false;
    }

    public override string Title => "设置";
    public override string Subtitle => "外观与本地数据。";
    public IReadOnlyList<ThemeOption> ThemeOptions { get; }
    public IReadOnlyList<TerminalSchemeOption> TerminalSchemeOptions { get; }
    public IReadOnlyList<FontSizeOption> FontSizeOptions { get; }
    public IReadOnlyList<ScrollbackOption> ScrollbackOptions { get; }
    public IReadOnlyList<ThemeOption> ClipboardPolicyOptions { get; }
    public IReadOnlyList<CursorShapeOption> CursorShapeOptions { get; }
    public string DataDirectory { get; init; } = string.Empty;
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

    public event Action? VaultUnlockRequested;
    public event Action? VaultSetPasswordRequested;
    public event Action? VaultChangePasswordRequested;
    public event Action? VaultRemovePasswordRequested;
    public event Action? AppLockSetRequested;
    public event Action? AppLockClearRequested;
    public event Action? LockAppRequested;
    public event Action? TerminalSchemeChanged;
    public event Action? TerminalPreferencesChanged;

    [ObservableProperty] private ThemeOption _selectedTheme;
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
    [ObservableProperty] private string _localShellPath;
    [ObservableProperty] private string _localShellArgs;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isRemovePasswordConfirming;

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
        TerminalLineHeightText = lineHeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var cursorShape = _settings.GetString("terminal_cursor_shape");
        SelectedCursorShape = CursorShapeOptions.FirstOrDefault(option => option.Value == cursorShape) ?? CursorShapeOptions[0];
        CursorBlink = _settings.GetBool("terminal_cursor_blink");
        IntenseBold = _settings.GetBool("terminal_intense_bold");
        LocalShellPath = _settings.GetString("local_shell_path");
        LocalShellArgs = _settings.GetString("local_shell_args");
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

    /// <summary>Refreshes the selected theme after another surface changed it.</summary>
    public void SyncTheme()
    {
        _loading = true;
        var stored = _settings.GetString("theme");
        SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == stored) ?? ThemeOptions[0];
        _loading = false;
    }

    /// <summary>Refreshes all vault-dependent bindings after unlock/lock/password changes.</summary>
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

    [RelayCommand]
    private void SetAppLock()
    {
        if (_appLock is not null) AppLockSetRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearAppLock()
    {
        if (_appLock is { HasPassword: true }) AppLockClearRequested?.Invoke();
    }

    [RelayCommand]
    private void LockApp()
    {
        if (_appLock is { HasPassword: true }) LockAppRequested?.Invoke();
    }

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

    [RelayCommand]
    private void UnlockVault()
    {
        if (CanUnlockVault) VaultUnlockRequested?.Invoke();
    }

    [RelayCommand]
    private void SetMasterPassword()
    {
        if (CanSetMasterPassword) VaultSetPasswordRequested?.Invoke();
    }

    [RelayCommand]
    private void ChangeMasterPassword()
    {
        if (CanChangeMasterPassword) VaultChangePasswordRequested?.Invoke();
    }

    [RelayCommand]
    private void RequestRemoveMasterPassword()
    {
        if (CanRemoveMasterPassword) IsRemovePasswordConfirming = true;
    }

    [RelayCommand]
    private void CancelRemoveMasterPassword() => IsRemovePasswordConfirming = false;

    [RelayCommand]
    private void ConfirmRemoveMasterPassword()
    {
        if (!CanRemoveMasterPassword) return;
        IsRemovePasswordConfirming = false;
        VaultRemovePasswordRequested?.Invoke();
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
                         "terminal_intense_bold", "local_shell_path", "local_shell_args",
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

    [RelayCommand]
    private void ReloadValues()
    {
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
        SyncTerminalSchemes();
        SyncTerminalPreferenceControls();
        RefreshVaultState();
        StatusMessage = "已刷新本地设置摘要。";
    }
}
