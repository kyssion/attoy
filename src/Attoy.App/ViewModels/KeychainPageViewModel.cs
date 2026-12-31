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
    public string CertificateSummary => HasCertificate
        ? Localization.TCurrent("i18n.page_vm.keychain.certificate_associated")
        : Localization.TCurrent("i18n.page_vm.keychain.certificate_not_associated");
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

    public override string Title => Localization.TCurrent("i18n.page_vm.keychain.title");
    public override string Subtitle => Localization.TCurrent("i18n.page_vm.keychain.subtitle");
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
    public string EmptyListText => Localization.TCurrent("i18n.page_vm.keychain.empty_list");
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

    public string RevealButtonText => IsPrivateKeyVisible
        ? Localization.TCurrent("i18n.page_vm.keychain.reveal_hide_private_key")
        : Localization.TCurrent("i18n.page_vm.keychain.reveal_show_private_key");
    partial void OnIsPrivateKeyVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(RevealButtonText));
        if (value && SelectedEntry is { } entry)
        {
            SelectedPrivateKeyText = GetPrivateKey(entry) ?? Localization.TCurrent("i18n.page_vm.keychain.private_key_vault_locked");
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
            var name = string.IsNullOrWhiteSpace(NewName) ? Localization.TCurrent("i18n.page_vm.keychain.default_name_ed25519") : NewName.Trim();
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
            var name = string.IsNullOrWhiteSpace(NewName) ? Localization.TCurrent("i18n.page_vm.keychain.default_name_imported") : NewName.Trim();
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
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.keychain.status_imported_format", name);
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_import_failed_prefix") + ex.Message;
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
        StatusMessage = Localization.FormatCurrent("i18n.page_vm.keychain.status_saved_format", entry.Name);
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
            OtpStatus = Localization.TCurrent("i18n.page_vm.keychain.otp_enter_input");
            return;
        }
        try
        {
            var secret = input.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)
                ? OtpGenerator.ParseUri(input)
                : new OtpSecret { Base32Secret = input.Replace(" ", string.Empty).ToUpperInvariant() };
            var now = DateTimeOffset.UtcNow;
            OtpCode = OtpGenerator.ComputeTotp(secret, now);
            OtpStatus = Localization.FormatCurrent("i18n.page_vm.keychain.otp_status_format", secret.Digits, OtpGenerator.RemainingSeconds(secret, now));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            OtpCode = string.Empty;
            OtpStatus = Localization.TCurrent("i18n.page_vm.keychain.otp_invalid_prefix") + ex.Message;
        }
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedEntry is null) return;
        DeleteConfirmText = Localization.FormatCurrent("i18n.page_vm.keychain.delete_confirm_format", SelectedEntry.Name);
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
            StatusMessage = Localization.TCurrent("i18n.page_vm.keychain.status_deleted");
            Reload();
        }
        catch (Exception ex)
        {
            IsDeleteConfirming = false;
            ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_delete_failed_prefix") + ex.Message;
        }
    }

    public void RenameSelected(string? newName)
    {
        if (SelectedEntry is not { } selected || string.IsNullOrWhiteSpace(newName)) return;
        try
        {
            _catalog.Update(selected.Entry with { Name = newName.Trim() });
            Reload();
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.keychain.status_renamed_format", newName.Trim());
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_rename_failed_prefix") + ex.Message;
        }
    }

    public void SetCertificateForSelected(string? certificateText)
    {
        if (SelectedEntry is not { } selected) return;
        if (string.IsNullOrWhiteSpace(certificateText))
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_certificate_empty");
            return;
        }
        try
        {
            var text = certificateText.Trim();
            _catalog.Update(selected.Entry with { Certificate = text });
            Reload();
            StatusMessage = Localization.TCurrent("i18n.page_vm.keychain.status_certificate_saved");
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_certificate_import_failed_prefix") + ex.Message;
        }
    }

    public void ClearCertificateForSelected()
    {
        if (SelectedEntry is not { } selected) return;
        try
        {
            _catalog.Update(selected.Entry with { Certificate = null });
            Reload();
            StatusMessage = Localization.TCurrent("i18n.page_vm.keychain.status_certificate_cleared");
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_certificate_clear_failed_prefix") + ex.Message;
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
        StatusMessage = Localization.TCurrent("i18n.page_vm.keychain.status_refreshed");
    }

    private bool RequireVault()
    {
        if (_vault is { IsUnlocked: true }) return true;
        ErrorMessage = Localization.TCurrent("i18n.page_vm.keychain.error_vault_locked");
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
