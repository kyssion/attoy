using System.Collections.ObjectModel;
using System.Net.Sockets;
using Attoy.App.Services;
using Attoy.Core.Proxies;
using Attoy.Core.Settings;
using Attoy.Core.Records;
using Attoy.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record ProxyTypeOption(ProxyType Value, string Label);
public sealed record ProxyGlobalOption(string Value, string Label);
public sealed record ProxyProfileItem(ProxyProfile Profile)
{
    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string TypeLabel => Profile.Type == ProxyType.Socks5 ? "SOCKS5" : "HTTP CONNECT";
    public string Summary => $"{TypeLabel} · {Profile.Address}:{Profile.Port}";
}

public sealed partial class ProxyProfilesPageViewModel : PageViewModel
{
    private readonly ProxyProfileCatalog _catalog;
    private readonly VaultStore? _vault;
    private readonly SettingsService? _settings;
    private byte[]? _editingRevision;
    private bool _loading;
    private readonly Func<string, int, CancellationToken, Task> _probe;

    public ProxyProfilesPageViewModel(ProxyProfileCatalog catalog, VaultStore? vault = null, SettingsService? settings = null,
        Func<string, int, CancellationToken, Task>? probe = null)
    {
        _catalog = catalog;
        _vault = vault;
        _settings = settings;
        _probe = probe ?? DefaultProbeAsync;
        GlobalProxyOptions.Add(new ProxyGlobalOption(string.Empty, Localization.TCurrent("i18n.page_vm.proxies.global_proxy_direct")));
        _selectedGlobalProxy = GlobalProxyOptions[0];
        TypeOptions =
        [
            new ProxyTypeOption(ProxyType.Socks5, "SOCKS5"),
            new ProxyTypeOption(ProxyType.HttpConnect, "HTTP CONNECT"),
        ];
        _selectedType = TypeOptions[0];
        Reload();
    }

    public override string Title => Localization.TCurrent("i18n.page_vm.proxies.title");
    public override string Subtitle => Localization.TCurrent("i18n.page_vm.proxies.subtitle");
    public IReadOnlyList<ProxyTypeOption> TypeOptions { get; }
    public ObservableCollection<ProxyProfileItem> Profiles { get; } = [];
    public ObservableCollection<ProxyGlobalOption> GlobalProxyOptions { get; } = [];

    [ObservableProperty] private ProxyProfileItem? _selectedProfile;
    [ObservableProperty] private ProxyGlobalOption _selectedGlobalProxy;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewProfile;
    [ObservableProperty] private string _editorTitle = Localization.TCurrent("i18n.page_vm.proxies.editor_title_new");
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private ProxyTypeOption _selectedType;
    [ObservableProperty] private string _address = string.Empty;
    [ObservableProperty] private string _portText = "1080";
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasProfiles => Profiles.Count > 0;
    public bool HasVault => _vault is { IsUnlocked: true };
    public string EmptyListText => Localization.TCurrent("i18n.page_vm.proxies.empty_list");

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnSelectedProfileChanged(ProxyProfileItem? value)
    {
        if (_loading || value is null) return;
        LoadEditor(value.Profile);
    }

    partial void OnSelectedGlobalProxyChanged(ProxyGlobalOption value)
    {
        if (_loading || value is null || _settings is null) return;
        try
        {
            _settings.Set("outbound_proxy_profile", value.Value);
            StatusMessage = value.Value.Length == 0
                ? Localization.TCurrent("i18n.page_vm.proxies.status_global_proxy_cleared")
                : Localization.FormatCurrent("i18n.page_vm.proxies.status_global_proxy_set_format", value.Label);
            OnPropertyChanged(nameof(HasStatus));
        }
        catch (Exception ex) when (ex is SettingException or ConfigConflictException)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.proxies.error_save_global_proxy_failed_prefix") + ex.Message;
        }
    }

    public string StatusMessage { get; private set; } = string.Empty;
    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    private static async Task DefaultProbeAsync(string address, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(address, port, timeout.Token);
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        var address = Address.Trim();
        var port = 0;
        if (!IsEditorOpen && SelectedProfile is { } selected)
        {
            address = selected.Profile.Address;
            port = selected.Profile.Port;
        }
        else if (!int.TryParse(PortText.Trim(), out port) || port is < 1 or > 65535)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.proxies.error_test_port_range");
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(HasStatus));
            return;
        }
        if (string.IsNullOrWhiteSpace(address))
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.proxies.error_test_address_required");
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(HasStatus));
            return;
        }
        try
        {
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.proxies.status_testing_format", address, port);
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(HasStatus));
            await _probe(address, port, CancellationToken.None);
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.proxies.status_test_success_format", address, port);
        }
        catch (Exception ex)
        {
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.proxies.status_test_failed_format", address, port, ex.Message);
        }
        OnPropertyChanged(nameof(StatusMessage));
        OnPropertyChanged(nameof(HasStatus));
    }

    [RelayCommand]
    private void BeginNew()
    {
        _editingRevision = null;
        _loading = true;
        SelectedProfile = null;
        IsNewProfile = true;
        IsEditorOpen = true;
        EditorTitle = Localization.TCurrent("i18n.page_vm.proxies.editor_title_new");
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = string.Empty;
        SelectedType = TypeOptions[0];
        Address = string.Empty;
        PortText = "1080";
        Username = string.Empty;
        Password = string.Empty;
        _loading = false;
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = string.Empty;
        if (!int.TryParse(PortText.Trim(), out var port) || port is < 1 or > 65535)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.proxies.error_port_range");
            return;
        }
        var profile = new ProxyProfile
        {
            Id = IsNewProfile ? string.Empty : SelectedProfile?.Id ?? string.Empty,
            Name = Name,
            Type = SelectedType.Value,
            Address = Address,
            Port = port,
            Username = string.IsNullOrWhiteSpace(Username) ? null : Username,
        };
        try
        {
            ProxyProfile saved;
            if (IsNewProfile) saved = _catalog.Add(profile);
            else saved = _catalog.Update(profile, _editingRevision ?? throw new ProxyValidationException([Localization.TCurrent("i18n.page_vm.proxies.error_missing_edit_revision")]));
            if (_vault is { IsUnlocked: true })
            {
                if (!string.IsNullOrEmpty(Password))
                    _vault.SetSecret(ProxyCredentialSecret.VaultName(saved.Id),
                        ProxyCredentialSecret.Serialize(new ProxyCredentialSecret(Password)));
                else
                    _vault.DeleteSecret(ProxyCredentialSecret.VaultName(saved.Id));
            }
            Reload();
            IsEditorOpen = false;
            IsDeleteConfirming = false;
        }
        catch (ProxyValidationException ex)
        {
            ErrorMessage = string.Join(Localization.TCurrent("i18n.page_vm.common.list_separator"), ex.Errors);
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.proxies.error_conflict");
            Reload();
        }
        catch (ProxyNotFoundException)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.proxies.error_not_found");
            Reload();
        }
        catch (VaultException ex)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.proxies.error_save_password_failed_prefix") + ex.Message;
        }
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditorOpen = false;
        IsDeleteConfirming = false;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedProfile is null) return;
        DeleteConfirmText = Localization.FormatCurrent("i18n.page_vm.proxies.delete_confirm_format", SelectedProfile.Name);
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedProfile is null) return;
        var id = SelectedProfile.Id;
        try
        {
            _catalog.Delete(id);
            if (_vault is { IsUnlocked: true }) _vault.DeleteSecret(ProxyCredentialSecret.VaultName(id));
            if (_settings is not null)
            {
                try
                {
                    if (_settings.GetString("outbound_proxy_profile") == id) _settings.Set("outbound_proxy_profile", string.Empty);
                }
                catch (Exception) { }
            }
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            Reload();
        }
        catch (ProxyNotFoundException)
        {
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            Reload();
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.proxies.error_delete_conflict");
            IsDeleteConfirming = false;
            Reload();
        }
        catch (VaultException ex)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.proxies.error_delete_password_failed_prefix") + ex.Message;
        }
    }

    [RelayCommand]
    private void Refresh() => Reload();

    private void Reload()
    {
        _loading = true;
        SelectedProfile = null;
        Profiles.Clear();
        foreach (var profile in _catalog.List()) Profiles.Add(new ProxyProfileItem(profile));
        GlobalProxyOptions.Clear();
        GlobalProxyOptions.Add(new ProxyGlobalOption(string.Empty, Localization.TCurrent("i18n.page_vm.proxies.global_proxy_direct")));
        foreach (var item in Profiles)
            GlobalProxyOptions.Add(new ProxyGlobalOption(item.Id,
                Localization.FormatCurrent("i18n.page_vm.proxies.global_proxy_option_format", item.Name, item.Summary)));
        var globalId = string.Empty;
        if (_settings is not null)
        {
            try { globalId = _settings.GetString("outbound_proxy_profile"); }
            catch (SettingException) { globalId = string.Empty; }
        }
        SelectedGlobalProxy = GlobalProxyOptions.FirstOrDefault(option => option.Value == globalId) ?? GlobalProxyOptions[0];
        _loading = false;
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(EmptyListText));
        OnPropertyChanged(nameof(HasVault));
    }

    private void LoadEditor(ProxyProfile profile)
    {
        _loading = true;
        _editingRevision = _catalog.GetRevision(profile.Id);
        IsEditorOpen = true;
        IsNewProfile = false;
        EditorTitle = Localization.FormatCurrent("i18n.page_vm.proxies.editor_title_edit_format", profile.Name);
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = profile.Name;
        SelectedType = TypeOptions.FirstOrDefault(option => option.Value == profile.Type) ?? TypeOptions[0];
        Address = profile.Address;
        PortText = profile.Port.ToString();
        Username = profile.Username ?? string.Empty;
        Password = string.Empty;
        if (_vault is { IsUnlocked: true })
        {
            try
            {
                Password = ProxyCredentialSecret.TryParse(_vault.GetSecret(ProxyCredentialSecret.VaultName(profile.Id)))?.Password ?? string.Empty;
            }
            catch (VaultException) { Password = string.Empty; }
        }
        _loading = false;
    }
}
