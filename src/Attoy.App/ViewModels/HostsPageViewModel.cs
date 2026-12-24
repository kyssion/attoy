using System.Collections.ObjectModel;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Records;
using Attoy.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record ProtocolOption(HostProtocol Value, string Label);
public sealed record AuthOption(HostAuthMethod Value, string Label);
public sealed record HostOption(string Value, string Label);

public sealed record HostListItem(Host Host)
{
    public string Id => Host.Id;
    public string Label => Host.Label;
    public string AddressLine => Host.Port > 0 ? $"{Host.Address}:{Host.Port}" : Host.Address;
    public string UserLine => string.IsNullOrEmpty(Host.User) ? Host.Protocol.ToString().ToUpperInvariant() : $"{Host.User} · {Host.Protocol.ToString().ToUpperInvariant()}";
    public string GroupLine => string.IsNullOrEmpty(Host.Group) ? "未分组" : Host.Group;
    public string TagsLine => Host.Tags.Count == 0 ? "" : "标签: " + string.Join(", ", Host.Tags);
    public bool HasTags => Host.Tags.Count > 0;
    public string Summary => $"{AddressLine}   {UserLine}";
}

/// <summary>Hosts page: list, search, create/edit/delete with persisted catalog and concurrency guard.</summary>
public sealed partial class HostsPageViewModel : PageViewModel
{
    private readonly HostCatalog _catalog;
    private readonly JumpRouteCatalog? _routes;
    private readonly ProxyProfileCatalog? _proxies;
    private readonly VaultStore? _vault;
    private byte[]? _editingRevision;
    private bool _loadingEditor;

    public HostsPageViewModel(HostCatalog catalog, JumpRouteCatalog? routes = null, ProxyProfileCatalog? proxies = null, VaultStore? vault = null)
    {
        _catalog = catalog;
        _routes = routes;
        _proxies = proxies;
        _vault = vault;
        ProtocolOptions =
        [
            new ProtocolOption(HostProtocol.Ssh, "SSH"),
            new ProtocolOption(HostProtocol.Telnet, "Telnet"),
            new ProtocolOption(HostProtocol.Serial, "串口"),
            new ProtocolOption(HostProtocol.Adb, "ADB"),
            new ProtocolOption(HostProtocol.Mosh, "Mosh"),
            new ProtocolOption(HostProtocol.Et, "ET"),
            new ProtocolOption(HostProtocol.Ftp, "FTP"),
            new ProtocolOption(HostProtocol.Rdp, "RDP"),
            new ProtocolOption(HostProtocol.Vnc, "VNC"),
            new ProtocolOption(HostProtocol.Spice, "SPICE"),
        ];
        AuthOptions =
        [
            new AuthOption(HostAuthMethod.Auto, "自动"),
            new AuthOption(HostAuthMethod.Password, "密码"),
            new AuthOption(HostAuthMethod.PrivateKey, "私钥"),
            new AuthOption(HostAuthMethod.Agent, "SSH agent"),
            new AuthOption(HostAuthMethod.KerberosGssapi, "Kerberos (GSSAPI)"),
        ];
        _selectedProtocol = ProtocolOptions[0];
        _selectedAuth = AuthOptions[0];
        Reload();
    }

    public override string Title => "主机";
    public override string Subtitle => "管理保存的连接：新建、编辑、分组与搜索。";
    public IReadOnlyList<ProtocolOption> ProtocolOptions { get; }
    public IReadOnlyList<AuthOption> AuthOptions { get; }
    public ObservableCollection<HostListItem> Hosts { get; } = [];
    public ObservableCollection<HostListItem> FilteredHosts { get; } = [];
    public ObservableCollection<HostOption> JumpOptions { get; } = [];
    public ObservableCollection<HostOption> ProxyOptions { get; } = [];
    public ObservableCollection<HostOption> CredentialOptions { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private HostListItem? _selectedHost;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewHost;
    [ObservableProperty] private string _editorTitle = "新建主机";
    [ObservableProperty] private string _label = string.Empty;
    [ObservableProperty] private ProtocolOption _selectedProtocol;
    [ObservableProperty] private string _address = string.Empty;
    [ObservableProperty] private string _portText = "22";
    [ObservableProperty] private string _user = string.Empty;
    [ObservableProperty] private string _group = string.Empty;
    [ObservableProperty] private string _tagsText = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private AuthOption _selectedAuth;
    [ObservableProperty] private string _identityFile = string.Empty;
    [ObservableProperty] private string _startFolder = string.Empty;
    [ObservableProperty] private string _loginCommand = string.Empty;
    [ObservableProperty] private bool _x11Forwarding;
    [ObservableProperty] private bool _agentForwarding;
    [ObservableProperty] private bool _allowMcpConnect;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private bool _identitiesOnly;
    [ObservableProperty] private string _encoding = string.Empty;
    [ObservableProperty] private string _keepAliveSecondsText = string.Empty;
    [ObservableProperty] private string _keepAliveCountMaxText = string.Empty;
    [ObservableProperty] private string _environmentText = string.Empty;
    [ObservableProperty] private string _jumpHostId = string.Empty;
    [ObservableProperty] private string _proxyProfileId = string.Empty;
    [ObservableProperty] private string _proxyCommand = string.Empty;
    [ObservableProperty] private string _color = string.Empty;
    [ObservableProperty] private string _icon = string.Empty;
    [ObservableProperty] private string _credentialId = string.Empty;
    [ObservableProperty] private string _loginCredentialId = string.Empty;
    [ObservableProperty] private HostOption? _selectedJump;
    [ObservableProperty] private HostOption? _selectedProxy;
    [ObservableProperty] private HostOption? _selectedCredential;
    [ObservableProperty] private HostOption? _selectedLoginCredential;
    [ObservableProperty] private bool _moshEnabled;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;
    [ObservableProperty] private string _emptyHint = "还没有保存的主机。点击「新建主机」开始。";

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasHosts => FilteredHosts.Count > 0;
    public string EmptyListText => Hosts.Count == 0 ? EmptyHint : "没有匹配的主机。";

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnSearchQueryChanged(string value)
    {
        _loadingEditor = true;
        ApplyFilter();
        _loadingEditor = false;
    }

    partial void OnSelectedHostChanged(HostListItem? value)
    {
        if (_loadingEditor || value is null) return;
        LoadEditor(value.Host);
    }

    partial void OnSelectedProtocolChanged(ProtocolOption value)
    {
        if (_loadingEditor || !IsNewHost) return;
        var defaultPort = HostDefaults.DefaultPort(value.Value);
        if (defaultPort > 0) PortText = defaultPort.ToString();
    }

    partial void OnSelectedJumpChanged(HostOption? value)
    {
        if (!_loadingEditor) JumpHostId = value?.Value ?? string.Empty;
    }

    partial void OnSelectedProxyChanged(HostOption? value)
    {
        if (!_loadingEditor) ProxyProfileId = value?.Value ?? string.Empty;
    }

    partial void OnSelectedCredentialChanged(HostOption? value)
    {
        if (!_loadingEditor) CredentialId = value?.Value ?? string.Empty;
    }

    partial void OnSelectedLoginCredentialChanged(HostOption? value)
    {
        if (!_loadingEditor) LoginCredentialId = value?.Value ?? string.Empty;
    }

    private void RefreshEditorOptions(string? currentHostId, string? jumpId, string? proxyId, string? credentialId, string? loginCredentialId)
    {
        _loadingEditor = true;
        try
        {
            JumpOptions.Clear();
            JumpOptions.Add(new HostOption(string.Empty, "无（直接连接）"));
            foreach (var host in _catalog.List().Where(host => host.Id != currentHostId).OrderBy(host => host.Label, StringComparer.OrdinalIgnoreCase))
                JumpOptions.Add(new HostOption(host.Id, $"主机 · {host.Label} ({host.Address}:{host.Port})"));
            if (_routes is not null)
            {
                try
                {
                    foreach (var route in _routes.List().OrderBy(route => route.Name, StringComparer.OrdinalIgnoreCase))
                        JumpOptions.Add(new HostOption(route.Id, $"路由 · {route.Name}（{route.HostIds.Count} 跳）"));
                }
                catch (Exception) { }
            }
            SelectedJump = EnsureOption(JumpOptions, jumpId, "自定义跳板 ID");

            ProxyOptions.Clear();
            ProxyOptions.Add(new HostOption(string.Empty, "继承全局默认代理"));
            ProxyOptions.Add(new HostOption("direct", "直连（不使用代理）"));
            if (_proxies is not null)
            {
                try
                {
                    foreach (var profile in _proxies.List().OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase))
                        ProxyOptions.Add(new HostOption(profile.Id, $"{profile.Name} · {profile.Type} {profile.Address}:{profile.Port}"));
                }
                catch (Exception) { }
            }
            SelectedProxy = EnsureOption(ProxyOptions, proxyId, "自定义代理 ID");

            CredentialOptions.Clear();
            CredentialOptions.Add(new HostOption(string.Empty, "无（使用连接对话框输入）"));
            FillVaultOptions(CredentialOptions);
            SelectedCredential = EnsureOption(CredentialOptions, credentialId, "自定义凭据 ID");

            var loginOptions = new List<HostOption> { new(string.Empty, "无（不自动应答登录后提示）") };
            FillVaultOptions(loginOptions);
            LoginCredentialOptions.Clear();
            foreach (var item in loginOptions) LoginCredentialOptions.Add(item);
            SelectedLoginCredential = EnsureOption(LoginCredentialOptions, loginCredentialId, "自定义登录凭据 ID");
        }
        finally { _loadingEditor = false; }
    }

    public ObservableCollection<HostOption> LoginCredentialOptions { get; } = [];

    private void FillVaultOptions(IList<HostOption> options)
    {
        if (_vault is not { IsUnlocked: true }) return;
        try
        {
            foreach (var name in _vault.ListNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                options.Add(new HostOption(name, "保险库 · " + name));
        }
        catch (Exception) { }
    }

    private static HostOption EnsureOption(ObservableCollection<HostOption> options, string? value, string label)
    {
        var normalized = value ?? string.Empty;
        var found = options.FirstOrDefault(option => string.Equals(option.Value, normalized, StringComparison.Ordinal));
        if (found is not null) return found;
        var custom = new HostOption(normalized, string.IsNullOrEmpty(normalized) ? label : $"{label} · {normalized}");
        options.Add(custom);
        return custom;
    }

    [RelayCommand]
    private void BeginNew()
    {
        _editingRevision = null;
        _loadingEditor = true;
        SelectedHost = null;
        IsNewHost = true;
        IsEditorOpen = true;
        EditorTitle = "新建主机";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Label = string.Empty;
        SelectedProtocol = ProtocolOptions[0];
        Address = string.Empty;
        PortText = HostDefaults.DefaultPort(HostProtocol.Ssh).ToString();
        User = string.Empty;
        Group = string.Empty;
        TagsText = string.Empty;
        Notes = string.Empty;
        SelectedAuth = AuthOptions[0];
        IdentityFile = string.Empty;
        StartFolder = string.Empty;
        LoginCommand = string.Empty;
        X11Forwarding = false;
        AgentForwarding = false;
        AllowMcpConnect = false;
        AutoReconnect = false;
        IdentitiesOnly = false;
        Encoding = string.Empty;
        KeepAliveSecondsText = string.Empty;
        KeepAliveCountMaxText = string.Empty;
        EnvironmentText = string.Empty;
        JumpHostId = string.Empty;
        ProxyProfileId = string.Empty;
        ProxyCommand = string.Empty;
        _loadingEditor = false;
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = string.Empty;
        if (!int.TryParse(PortText.Trim(), out var port) || port < 1 || port > 65535)
        {
            ErrorMessage = "端口必须是 1–65535 的整数。";
            return;
        }
        Dictionary<string, string> environment;
        try
        {
            environment = ParseEnvironment(EnvironmentText);
        }
        catch (FormatException ex)
        {
            ErrorMessage = ex.Message;
            return;
        }
        int? keepAliveSeconds = null;
        if (!string.IsNullOrWhiteSpace(KeepAliveSecondsText))
        {
            if (!int.TryParse(KeepAliveSecondsText.Trim(), out var parsed) || parsed < 0 || parsed > 86400)
            {
                ErrorMessage = "保活间隔必须为 0–86400 的整数。";
                return;
            }
            keepAliveSeconds = parsed;
        }
        int? keepAliveCountMax = null;
        if (!string.IsNullOrWhiteSpace(KeepAliveCountMaxText))
        {
            if (!int.TryParse(KeepAliveCountMaxText.Trim(), out var parsed) || parsed < 0 || parsed > 100)
            {
                ErrorMessage = "保活次数必须为 0–100 的整数。";
                return;
            }
            keepAliveCountMax = parsed;
        }
        var tags = TagsText.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var host = new Host
        {
            Id = IsNewHost ? string.Empty : SelectedHost?.Id ?? string.Empty,
            Label = Label,
            Protocol = SelectedProtocol.Value,
            Address = Address,
            Port = port,
            User = User,
            Group = Group,
            Tags = tags,
            Notes = Notes,
            AuthMethod = SelectedAuth.Value,
            IdentityFile = NullIfEmpty(IdentityFile),
            StartFolder = NullIfEmpty(StartFolder),
            LoginCommand = NullIfEmpty(LoginCommand),
            X11Forwarding = X11Forwarding,
            AgentForwarding = AgentForwarding,
            AllowMcpConnect = AllowMcpConnect,
            Environment = environment,
            CredentialId = NullIfEmpty(CredentialId),
            LoginCredentialId = NullIfEmpty(LoginCredentialId),
            JumpHostId = NullIfEmpty(JumpHostId),
            ProxyProfileId = NullIfEmpty(ProxyProfileId),
            ProxyCommand = NullIfEmpty(ProxyCommand),
            Color = NullIfEmpty(Color),
            Icon = NullIfEmpty(Icon),
            Encoding = NullIfEmpty(Encoding),
            KeepAliveSeconds = keepAliveSeconds,
            KeepAliveCountMax = keepAliveCountMax,
            IdentitiesOnly = IdentitiesOnly ? true : null,
            MoshEnabled = MoshEnabled,
            AutoReconnect = AutoReconnect,
        };
        try
        {
            Host saved;
            if (IsNewHost)
            {
                saved = _catalog.Add(host);
            }
            else
            {
                if (SelectedHost is null) { ErrorMessage = "请选择要保存的主机。"; return; }
                saved = _catalog.Update(host, _editingRevision
                    ?? throw new HostValidationException(["缺少编辑版本，请重新选择主机。"]));
            }
            Reload();
            IsEditorOpen = false;
            IsDeleteConfirming = false;
        }
        catch (HostValidationException ex)
        {
            ErrorMessage = string.Join("；", ex.Errors);
        }
        catch (HostAlreadyExistsException)
        {
            ErrorMessage = "相同连接目标的主机已经存在。";
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = "主机已被其他窗口修改，请重新选择后再编辑。";
            Reload();
        }
        catch (HostNotFoundException)
        {
            ErrorMessage = "主机已不存在，可能已被删除。";
            Reload();
        }
    }

    public event Action<Host>? ConnectRequested;

    [RelayCommand]
    private void Connect()
    {
        if (SelectedHost is null) return;
        if (SelectedHost.Host.Protocol != HostProtocol.Ssh)
        {
            ErrorMessage = $"协议 {SelectedHost.Host.Protocol} 的连接后端尚未接入，目前仅支持 SSH。";
            return;
        }
        ErrorMessage = string.Empty;
        ConnectRequested?.Invoke(SelectedHost.Host);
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
        if (SelectedHost is null) return;
        DeleteConfirmText = $"确认删除主机「{SelectedHost.Label}」？";
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedHost is null) return;
        try
        {
            _catalog.Delete(SelectedHost.Id);
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            Reload();
        }
        catch (HostNotFoundException)
        {
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            Reload();
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = "删除时发现主机已被修改，请重试。";
            IsDeleteConfirming = false;
            Reload();
        }
    }

    [RelayCommand]
    private void Refresh() => Reload();

    private void Reload()
    {
        IReadOnlyList<Host> hosts;
        try
        {
            hosts = _catalog.List();
        }
        catch (ConfigStoreException ex)
        {
            hosts = [];
            ErrorMessage = ex.Message;
        }
        Hosts.Clear();
        foreach (var host in hosts) Hosts.Add(new HostListItem(host));
        _loadingEditor = true;
        ApplyFilter();
        // Clear the list selection so clicking a row again reopens its editor.
        SelectedHost = null;
        _loadingEditor = false;
        OnPropertyChanged(nameof(HasHosts));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        FilteredHosts.Clear();
        foreach (var item in Hosts)
        {
            if (query.Length == 0 || Matches(item.Host, query))
                FilteredHosts.Add(item);
        }
        // Keep a selected host visible if it still matches; otherwise clear selection.
        if (SelectedHost is not null && !FilteredHosts.Contains(SelectedHost))
        {
            var previous = SelectedHost;
            SelectedHost = FilteredHosts.FirstOrDefault();
            if (SelectedHost is null && IsEditorOpen && !IsNewHost)
            {
                // Keep editing the same record even when the search hides it.
                SelectedHost = null;
            }
        }
        OnPropertyChanged(nameof(HasHosts));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private static bool Matches(Host host, string query) =>
        host.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        host.Address.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        host.User.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        host.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        host.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase));

    private void LoadEditor(Host host)
    {
        _loadingEditor = true;
        _editingRevision = _catalog.GetRevision(host.Id);
        IsEditorOpen = true;
        IsNewHost = false;
        EditorTitle = $"编辑主机 · {host.Label}";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Label = host.Label;
        SelectedProtocol = ProtocolOptions.FirstOrDefault(p => p.Value == host.Protocol) ?? ProtocolOptions[0];
        Address = host.Address;
        PortText = host.Port.ToString();
        User = host.User;
        Group = host.Group;
        TagsText = string.Join(", ", host.Tags);
        Notes = host.Notes;
        SelectedAuth = AuthOptions.FirstOrDefault(a => a.Value == host.AuthMethod) ?? AuthOptions[0];
        IdentityFile = host.IdentityFile ?? string.Empty;
        StartFolder = host.StartFolder ?? string.Empty;
        LoginCommand = host.LoginCommand ?? string.Empty;
        X11Forwarding = host.X11Forwarding;
        AgentForwarding = host.AgentForwarding;
        AllowMcpConnect = host.AllowMcpConnect;
        AutoReconnect = host.AutoReconnect;
        IdentitiesOnly = host.IdentitiesOnly == true;
        Encoding = host.Encoding ?? string.Empty;
        KeepAliveSecondsText = host.KeepAliveSeconds?.ToString() ?? string.Empty;
        KeepAliveCountMaxText = host.KeepAliveCountMax?.ToString() ?? string.Empty;
        EnvironmentText = string.Join(Environment.NewLine, host.Environment.Select(pair => $"{pair.Key}={pair.Value}"));
        JumpHostId = host.JumpHostId ?? string.Empty;
        ProxyProfileId = host.ProxyProfileId ?? string.Empty;
        ProxyCommand = host.ProxyCommand ?? string.Empty;
        Color = host.Color ?? string.Empty;
        Icon = host.Icon ?? string.Empty;
        CredentialId = host.CredentialId ?? string.Empty;
        LoginCredentialId = host.LoginCredentialId ?? string.Empty;
        MoshEnabled = host.MoshEnabled;
        _loadingEditor = false;
        RefreshEditorOptions(host.Id, host.JumpHostId, host.ProxyProfileId, host.CredentialId, host.LoginCredentialId);
    }

    /// <summary>Parses the "KEY=VALUE" per-line environment editor (blank lines ignored).</summary>
    public static Dictionary<string, string> ParseEnvironment(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var index = line.IndexOf('=');
            if (index <= 0)
                throw new FormatException("环境变量格式应为 KEY=VALUE（每行一个）。");
            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();
            if (key.Length == 0) throw new FormatException("环境变量名不能为空。");
            result[key] = value;
        }
        return result;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
