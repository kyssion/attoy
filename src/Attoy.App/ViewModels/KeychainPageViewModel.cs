using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Security;
using Attoy.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record KeychainEntryItem(KeychainEntry Entry)
{
    public string Id => Entry.Id;
    public string Name => Entry.Name;
    public string KeyType => Entry.KeyType;
    public string PublicKey => Entry.PublicKey;
    public string Comment => Entry.Comment ?? string.Empty;
    public bool HasComment => !string.IsNullOrEmpty(Entry.Comment);
    public string Summary => string.IsNullOrEmpty(Entry.Comment) ? Entry.KeyType : $"{Entry.KeyType} · {Entry.Comment}";
    public bool HasCertificate => !string.IsNullOrEmpty(Entry.Certificate);
    public string CertificateSummary => HasCertificate ? "已关联 OpenSSH 用户证书" : "未关联证书";
}

public sealed partial class KeychainPageViewModel : PageViewModel
{
    private readonly KeychainCatalog _catalog;
    private readonly VaultStore? _vault;

    public KeychainPageViewModel(KeychainCatalog catalog, VaultStore? vault = null)
    {
        _catalog = catalog;
        _vault = vault;
        Reload();
    }

    public override string Title => "密钥链";
    public override string Subtitle => "管理 SSH 密钥：私钥保存在加密保险库，公钥可复制/导出；支持生成 Ed25519、粘贴或从文件导入。";
    public ObservableCollection<KeychainEntryItem> Entries { get; } = [];

    [ObservableProperty] private KeychainEntryItem? _selectedEntry;
    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private string _privateKeyInput = string.Empty;
    [ObservableProperty] private string _privateKeyPassphrase = string.Empty;
    [ObservableProperty] private string _otpInput = string.Empty;
    [ObservableProperty] private string _otpCode = string.Empty;
    [ObservableProperty] private string _otpStatus = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isPrivateKeyVisible;
    [ObservableProperty] private string _selectedPrivateKeyText = string.Empty;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);
    public bool HasEntries => Entries.Count > 0;
    public string EmptyListText => "还没有保存的密钥。";
    public bool HasSelection => SelectedEntry is not null;
    public bool HasVault => _vault is { IsUnlocked: true };
    public event Action<KeychainEntryItem>? DeployRequested;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnSelectedEntryChanged(KeychainEntryItem? value)
    {
        IsPrivateKeyVisible = false;
        SelectedPrivateKeyText = string.Empty;
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(RevealButtonText));
    }

    public string RevealButtonText => IsPrivateKeyVisible ? "隐藏私钥" : "显示私钥";
    partial void OnIsPrivateKeyVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(RevealButtonText));
        if (value && SelectedEntry is { } entry)
        {
            SelectedPrivateKeyText = GetPrivateKey(entry) ?? "（保险库已锁定，无法读取私钥）";
        }
        else
        {
            SelectedPrivateKeyText = string.Empty;
        }
    }

    [RelayCommand]
    private async Task GenerateAsync()
    {
        ErrorMessage = string.Empty;
        if (!RequireVault()) return;
        try
        {
            var (privateKey, publicKey) = await SshKeyTools.GenerateEd25519Async("attoy");
            var name = string.IsNullOrWhiteSpace(NewName) ? "Ed25519 密钥" : NewName.Trim();
            AddEntry(name, privateKey, publicKey);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task AddPastedAsync()
    {
        ErrorMessage = string.Empty;
        if (!RequireVault()) return;
        try
        {
            var publicKey = await SshKeyTools.DerivePublicKeyAsync(PrivateKeyInput, PrivateKeyPassphrase);
            var name = string.IsNullOrWhiteSpace(NewName) ? "导入的密钥" : NewName.Trim();
            AddEntry(name, PrivateKeyInput, publicKey);
            PrivateKeyInput = string.Empty;
            PrivateKeyPassphrase = string.Empty;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public async Task ImportFileAsync(string path)
    {
        ErrorMessage = string.Empty;
        if (!RequireVault()) return;
        try
        {
            var text = await File.ReadAllTextAsync(path);
            var publicKey = await SshKeyTools.DerivePublicKeyAsync(text, PrivateKeyPassphrase);
            var name = string.IsNullOrWhiteSpace(NewName) ? Path.GetFileName(path) : NewName.Trim();
            AddEntry(name, text, publicKey.Trim());
            StatusMessage = $"已导入密钥：{name}";
        }
        catch (Exception ex)
        {
            ErrorMessage = "导入密钥失败：" + ex.Message;
        }
    }

    private void AddEntry(string name, string privateKey, string publicKey)
    {
        var entry = _catalog.Add(new KeychainEntry
        {
            Name = name,
            KeyType = SshKeyTools.KeyTypeOf(publicKey),
            PublicKey = publicKey,
            Comment = string.IsNullOrEmpty(SshKeyTools.CommentOf(publicKey)) ? null : SshKeyTools.CommentOf(publicKey),
        });
        _vault!.SetSecret(KeychainValidator.VaultName(entry.Id), KeychainValidator.SerializeSecret(privateKey, PrivateKeyPassphrase));
        NewName = string.Empty;
        StatusMessage = $"已保存密钥：{entry.Name}";
        Reload();
    }

    public string? GetPrivateKey(KeychainEntryItem item)
    {
        if (_vault is not { IsUnlocked: true }) return null;
        try { return KeychainValidator.TryParseSecret(_vault.GetSecret(KeychainValidator.VaultName(item.Id))); }
        catch (VaultException) { return null; }
    }

    public KeychainSecret? GetSecret(KeychainEntryItem item)
    {
        if (_vault is not { IsUnlocked: true }) return null;
        try { return KeychainValidator.ParseSecret(_vault.GetSecret(KeychainValidator.VaultName(item.Id))); }
        catch (VaultException) { return null; }
    }

    [RelayCommand]
    private void GenerateOtp()
    {
        ErrorMessage = string.Empty;
        var input = OtpInput.Trim();
        if (input.Length == 0)
        {
            OtpCode = string.Empty;
            OtpStatus = "请输入 Base32 密钥或 otpauth:// URI";
            return;
        }
        try
        {
            var secret = input.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)
                ? OtpGenerator.ParseUri(input)
                : new OtpSecret { Base32Secret = input.Replace(" ", string.Empty).ToUpperInvariant() };
            var now = DateTimeOffset.UtcNow;
            OtpCode = OtpGenerator.ComputeTotp(secret, now);
            OtpStatus = $"{secret.Digits} 位 · 剩余 {OtpGenerator.RemainingSeconds(secret, now)} 秒";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            OtpCode = string.Empty;
            OtpStatus = "OTP 密钥无效：" + ex.Message;
        }
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedEntry is null) return;
        DeleteConfirmText = $"确认删除密钥「{SelectedEntry.Name}」？私钥与公钥记录将被移除，且不可恢复。";
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedEntry is null) return;
        try
        {
            var id = SelectedEntry.Id;
            _catalog.Delete(id);
            if (_vault is { IsUnlocked: true }) _vault.DeleteSecret(KeychainValidator.VaultName(id));
            IsDeleteConfirming = false;
            StatusMessage = "已删除密钥。";
            Reload();
        }
        catch (Exception ex)
        {
            IsDeleteConfirming = false;
            ErrorMessage = "删除密钥失败：" + ex.Message;
        }
    }

    public void RenameSelected(string? newName)
    {
        if (SelectedEntry is not { } selected || string.IsNullOrWhiteSpace(newName)) return;
        try
        {
            _catalog.Update(selected.Entry with { Name = newName.Trim() });
            Reload();
            StatusMessage = $"已重命名密钥：{newName.Trim()}";
        }
        catch (Exception ex)
        {
            ErrorMessage = "重命名密钥失败：" + ex.Message;
        }
    }

    public void SetCertificateForSelected(string? certificateText)
    {
        if (SelectedEntry is not { } selected) return;
        if (string.IsNullOrWhiteSpace(certificateText))
        {
            ErrorMessage = "证书内容不能为空。";
            return;
        }
        try
        {
            var text = certificateText.Trim();
            _catalog.Update(selected.Entry with { Certificate = text });
            Reload();
            StatusMessage = "已保存 OpenSSH 用户证书。";
        }
        catch (Exception ex)
        {
            ErrorMessage = "导入证书失败：" + ex.Message;
        }
    }

    public void ClearCertificateForSelected()
    {
        if (SelectedEntry is not { } selected) return;
        try
        {
            _catalog.Update(selected.Entry with { Certificate = null });
            Reload();
            StatusMessage = "已清除关联证书。";
        }
        catch (Exception ex)
        {
            ErrorMessage = "清除证书失败：" + ex.Message;
        }
    }

    public void RequestDeploySelected()
    {
        if (SelectedEntry is { } selected) DeployRequested?.Invoke(selected);
    }

    [RelayCommand]
    private void Refresh()
    {
        Reload();
        StatusMessage = "已刷新密钥链。";
    }

    private bool RequireVault()
    {
        if (_vault is { IsUnlocked: true }) return true;
        ErrorMessage = "保险库已锁定或不可用，请先在设置页解锁保险库后再保存密钥。";
        return false;
    }

    /// <summary>Reloads keychain entries after an external change (backup import / sync).</summary>
    public void RefreshFromStore() => Reload();

    private void Reload()
    {
        SelectedEntry = null;
        Entries.Clear();
        foreach (var entry in _catalog.List()) Entries.Add(new KeychainEntryItem(entry));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EmptyListText));
        OnPropertyChanged(nameof(HasVault));
    }
}
