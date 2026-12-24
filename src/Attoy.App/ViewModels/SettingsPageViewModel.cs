using Attoy.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record ThemeOption(string Value, string Label);

public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly Action<string> _applyTheme;
    private readonly Attoy.Security.VaultStore? _vault;
    private bool _loading;

    public SettingsPageViewModel(SettingsService settings, Action<string> applyTheme, Attoy.Security.VaultStore? vault = null)
    {
        _settings = settings;
        _applyTheme = applyTheme;
        _vault = vault;
        ThemeOptions =
        [
            new ThemeOption("system", "跟随系统"),
            new ThemeOption("light", "浅色"),
            new ThemeOption("dark", "深色"),
        ];
        _loading = true;
        var stored = settings.GetString("theme");
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == stored) ?? ThemeOptions[0];
        _loading = false;
    }

    public override string Title => "设置";
    public override string Subtitle => "外观与本地数据。";
    public IReadOnlyList<ThemeOption> ThemeOptions { get; }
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

    public event Action? VaultUnlockRequested;
    public event Action? VaultSetPasswordRequested;
    public event Action? VaultChangePasswordRequested;
    public event Action? VaultRemovePasswordRequested;

    [ObservableProperty] private ThemeOption _selectedTheme;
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
    private void ReloadValues()
    {
        OnPropertyChanged(nameof(LanguageValue));
        OnPropertyChanged(nameof(TerminalFontSize));
        OnPropertyChanged(nameof(Scrollback));
        RefreshVaultState();
        StatusMessage = "已刷新本地设置摘要。";
    }
}
