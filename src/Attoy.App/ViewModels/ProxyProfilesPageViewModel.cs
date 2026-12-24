using System.Collections.ObjectModel;
using System.Net.Sockets;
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
        GlobalProxyOptions.Add(new ProxyGlobalOption(string.Empty, "直连（未设置全局代理）"));
        _selectedGlobalProxy = GlobalProxyOptions[0];
        TypeOptions =
        [
            new ProxyTypeOption(ProxyType.Socks5, "SOCKS5"),
            new ProxyTypeOption(ProxyType.HttpConnect, "HTTP CONNECT"),
        ];
        _selectedType = TypeOptions[0];
        Reload();
    }

    public override string Title => "代理配置";
    public override string Subtitle => "命名出站代理（SOCKS5 / HTTP CONNECT）；在主机编辑中填写代理配置 ID 或在共享设置 outbound_proxy_profile 中指定默认代理，密码保存在保险库。";
    public IReadOnlyList<ProxyTypeOption> TypeOptions { get; }
    public ObservableCollection<ProxyProfileItem> Profiles { get; } = [];
    public ObservableCollection<ProxyGlobalOption> GlobalProxyOptions { get; } = [];

    [ObservableProperty] private ProxyProfileItem? _selectedProfile;
    [ObservableProperty] private ProxyGlobalOption _selectedGlobalProxy;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewProfile;
    [ObservableProperty] private string _editorTitle = "新建代理配置";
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
    public string EmptyListText => "还没有代理配置。点击「新建代理配置」添加。";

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
            StatusMessage = value.Value.Length == 0 ? "已清除全局默认代理（主机未指定时直连）。" : $"已设置全局默认代理：{value.Label}";
            OnPropertyChanged(nameof(HasStatus));
        }
        catch (Exception ex) when (ex is SettingException or ConfigConflictException)
        {
            StatusMessage = "保存全局代理失败：" + ex.Message;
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
            StatusMessage = "测试连接失败：代理端口必须在 1–65535 之间。";
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(HasStatus));
            return;
        }
        if (string.IsNullOrWhiteSpace(address))
        {
            StatusMessage = "测试连接失败：请填写代理地址。";
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(HasStatus));
            return;
        }
        try
        {
            StatusMessage = $"正在测试 {address}:{port}…";
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(HasStatus));
            await _probe(address, port, CancellationToken.None);
            StatusMessage = $"代理端点可连接：{address}:{port}（TCP 可达；完整 SOCKS5/HTTP 握手在连接主机时验证）";
        }
        catch (Exception ex)
        {
            StatusMessage = $"测试连接失败：{address}:{port} 不可达（{ex.Message}）";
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
        EditorTitle = "新建代理配置";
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
            ErrorMessage = "代理端口必须在 1–65535 之间。";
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
            else saved = _catalog.Update(profile, _editingRevision ?? throw new ProxyValidationException(["缺少编辑版本，请重新选择配置。"]));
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
            ErrorMessage = string.Join("；", ex.Errors);
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = "代理配置已被其他窗口修改，请重新选择后再编辑。";
            Reload();
        }
        catch (ProxyNotFoundException)
        {
            ErrorMessage = "代理配置已不存在。";
            Reload();
        }
        catch (VaultException ex)
        {
            ErrorMessage = "保存代理密码失败：" + ex.Message;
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
        DeleteConfirmText = $"确认删除代理配置「{SelectedProfile.Name}」及其保险库密码？";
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
            ErrorMessage = "删除时代理配置已被修改，请重试。";
            IsDeleteConfirming = false;
            Reload();
        }
        catch (VaultException ex)
        {
            ErrorMessage = "删除代理密码失败：" + ex.Message;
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
        GlobalProxyOptions.Add(new ProxyGlobalOption(string.Empty, "直连（未设置全局代理）"));
        foreach (var item in Profiles)
            GlobalProxyOptions.Add(new ProxyGlobalOption(item.Id, $"{item.Name}（{item.Summary}）"));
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
        EditorTitle = $"编辑代理配置 · {profile.Name}";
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
