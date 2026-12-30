using Attoy.App.Services;
using System.Collections.ObjectModel;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Records;
using Attoy.Import;
using Attoy.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record ProtocolOption(HostProtocol Value, string Label);
public sealed record AuthOption(HostAuthMethod Value, string Label);
public sealed record HostOption(string Value, string Label);
public sealed record HostTriStateOption(string Value, string Label);
public sealed record ImporterOption(string Id, string Label);
public sealed record FileProtocolOption(HostFileProtocol Value, string Label);

public sealed record HostSortOption(string Value, string Label);

public sealed partial class HostListItem : ObservableObject
{
    public HostListItem(Host host, bool privacyMask = false)
    {
        Host = host;
        PrivacyMask = privacyMask;
    }
    public Host Host { get; }
    public bool PrivacyMask { get; }
    [ObservableProperty] private bool _isSelected;
    public string Id => Host.Id;
    public string Label => PrivacyMask ? PrivacyMasking.Mask(Host.Label) : Host.Label;
    public string AddressLine => PrivacyMask ? "••••••" : Host.Port > 0 ? $"{Host.Address}:{Host.Port}" : Host.Address;
    public string UserLine => PrivacyMask ? "•••" : string.IsNullOrEmpty(Host.User) ? Host.Protocol.ToString().ToUpperInvariant() : $"{Host.User} · {Host.Protocol.ToString().ToUpperInvariant()}";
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
    private readonly HostImportService? _imports;
    private readonly SshConfigSyncService? _sshConfigSync;
    private byte[]? _editingRevision;
    private bool _loadingEditor;
    private bool _loadingFilters;
    public bool PrivacyMaskEnabled { get; private set; }
    public void SetPrivacyMask(bool enabled)
    {
        if (PrivacyMaskEnabled == enabled) return;
        PrivacyMaskEnabled = enabled;
        Reload();
    }

    public HostsPageViewModel(HostCatalog catalog, JumpRouteCatalog? routes = null, ProxyProfileCatalog? proxies = null, VaultStore? vault = null,
        HostImportService? imports = null, SshConfigSyncService? sshConfigSync = null)
    {
        _catalog = catalog;
        _routes = routes;
        _proxies = proxies;
        _vault = vault;
        _imports = imports;
        _sshConfigSync = sshConfigSync;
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
        FileProtocolOptions =
        [
            new FileProtocolOption(HostFileProtocol.Auto, "自动（优先 SFTP，失败回退 SCP）"),
            new FileProtocolOption(HostFileProtocol.Sftp, "仅 SFTP"),
            new FileProtocolOption(HostFileProtocol.Scp, "仅 SCP"),
        ];
        AutoLinksOverrideOptions =
        [
            new HostTriStateOption(string.Empty, "跟随全局设置"),
            new HostTriStateOption("on", "始终启用"),
            new HostTriStateOption("off", "始终关闭"),
        ];
        SixelOverrideOptions =
        [
            new HostTriStateOption(string.Empty, "跟随全局设置"),
            new HostTriStateOption("on", "启用（含 DA1 广告）"),
            new HostTriStateOption("off", "关闭（不广告/不解码）"),
        ];
        _selectedAutoLinksOverride = AutoLinksOverrideOptions[0];
        _selectedSixelOverride = SixelOverrideOptions[0];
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
        _selectedFileProtocol = FileProtocolOptions[0];
        _selectedSortOption = SortOptions[0];
        _selectedImporterOption = new ImporterOption(string.Empty, "自动识别（按文件名/内容）");
        _selectedGroupFilter = new HostOption(string.Empty, "全部分组");
        _selectedTagFilter = new HostOption(string.Empty, "全部标签");
        _selectedProtocolFilter = new HostOption(string.Empty, "全部协议");
        Reload();
    }

    public override string Title => "主机";
    public override string Subtitle => "管理保存的连接：新建、编辑、分组与搜索。";
    public IReadOnlyList<ProtocolOption> ProtocolOptions { get; }
    public IReadOnlyList<AuthOption> AuthOptions { get; }
    public IReadOnlyList<FileProtocolOption> FileProtocolOptions { get; }
    public IReadOnlyList<HostTriStateOption> AutoLinksOverrideOptions { get; }
    public IReadOnlyList<HostTriStateOption> SixelOverrideOptions { get; }
    public IReadOnlyList<HostSortOption> SortOptions { get; } =
    [
        new HostSortOption("name", "按名称"),
        new HostSortOption("group", "按分组"),
        new HostSortOption("address", "按地址"),
        new HostSortOption("port", "按端口"),
        new HostSortOption("protocol", "按协议"),
    ];
    public ObservableCollection<HostOption> GroupFilterOptions { get; } = [];
    public ObservableCollection<HostOption> TagFilterOptions { get; } = [];
    public ObservableCollection<HostOption> ProtocolFilterOptions { get; } = [];
    public ObservableCollection<HostListItem> Hosts { get; } = [];
    public ObservableCollection<HostListItem> FilteredHosts { get; } = [];
    public ObservableCollection<HostOption> JumpOptions { get; } = [];
    public ObservableCollection<HostOption> ProxyOptions { get; } = [];
    public ObservableCollection<HostOption> CredentialOptions { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private HostOption? _selectedGroupFilter;
    [ObservableProperty] private HostOption? _selectedTagFilter;
    [ObservableProperty] private HostOption? _selectedProtocolFilter;
    [ObservableProperty] private HostSortOption _selectedSortOption;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private string _batchGroup = string.Empty;
    [ObservableProperty] private bool _isBatchDeleteConfirming;
    [ObservableProperty] private string _batchDeleteConfirmText = string.Empty;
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
    [ObservableProperty] private FileProtocolOption _selectedFileProtocol;
    [ObservableProperty] private string _identityFile = string.Empty;
    [ObservableProperty] private string _startFolder = string.Empty;
    [ObservableProperty] private string _loginCommand = string.Empty;
    [ObservableProperty] private string _loginStepsText = string.Empty;
    [ObservableProperty] private bool _x11Forwarding;
    [ObservableProperty] private bool _agentForwarding;
    [ObservableProperty] private bool _allowMcpConnect;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private bool _identitiesOnly;
    [ObservableProperty] private HostTriStateOption _selectedAutoLinksOverride;
    [ObservableProperty] private HostTriStateOption _selectedSixelOverride;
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
    [ObservableProperty] private string _importStatusMessage = string.Empty;
    public bool HasImportStatus => !string.IsNullOrWhiteSpace(ImportStatusMessage);
    partial void OnImportStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasImportStatus));
    public IReadOnlyList<IHostImporter> Importers => HostImportService.BuiltIn;
    public IReadOnlyList<ImporterOption> ImporterOptions =>
        [new ImporterOption(string.Empty, "自动识别（按文件名/内容）"), .. HostImportService.BuiltIn.Select(i => new ImporterOption(i.Id, i.DisplayName))];
    [ObservableProperty] private ImporterOption _selectedImporterOption;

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

    partial void OnSelectedGroupFilterChanged(HostOption? value) => FilterChanged();
    partial void OnSelectedTagFilterChanged(HostOption? value) => FilterChanged();
    partial void OnSelectedProtocolFilterChanged(HostOption? value) => FilterChanged();
    partial void OnSelectedSortOptionChanged(HostSortOption value) => FilterChanged();
    partial void OnSortDescendingChanged(bool value) => FilterChanged();

    private void FilterChanged()
    {
        if (_loadingFilters) return;
        _loadingEditor = true;
        ApplyFilter();
        _loadingEditor = false;
    }

    public bool HasBatchSelection => Hosts.Any(h => h.IsSelected);
    public int BatchSelectionCount => Hosts.Count(h => h.IsSelected);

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
        SelectedFileProtocol = FileProtocolOptions[0];
        IdentityFile = string.Empty;
        StartFolder = string.Empty;
        LoginCommand = string.Empty;
        LoginStepsText = string.Empty;
        X11Forwarding = false;
        AgentForwarding = false;
        AllowMcpConnect = false;
        AutoReconnect = false;
        IdentitiesOnly = false;
        Encoding = string.Empty;
        SelectedAutoLinksOverride = AutoLinksOverrideOptions[0];
        SelectedSixelOverride = SixelOverrideOptions[0];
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
        IReadOnlyList<HostLoginStep> loginSteps;
        try
        {
            loginSteps = ParseLoginSteps(LoginStepsText);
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
            LoginSteps = loginSteps,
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
            AutoLinksOverride = ParseTriState(SelectedAutoLinksOverride),
            SixelEnabledOverride = ParseTriState(SelectedSixelOverride),
            FileProtocol = SelectedFileProtocol.Value,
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
    private void SelectAllVisible()
    {
        var visible = FilteredHosts.ToHashSet();
        foreach (var item in Hosts) item.IsSelected = visible.Contains(item);
        OnPropertyChanged(nameof(HasBatchSelection));
        OnPropertyChanged(nameof(BatchSelectionCount));
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in Hosts) item.IsSelected = false;
        IsBatchDeleteConfirming = false;
        OnPropertyChanged(nameof(HasBatchSelection));
        OnPropertyChanged(nameof(BatchSelectionCount));
    }

    [RelayCommand]
    private void BatchMoveGroup()
    {
        ErrorMessage = string.Empty;
        var selected = Hosts.Where(h => h.IsSelected).ToList();
        if (selected.Count == 0) { ErrorMessage = "请先勾选要移动的主机。"; return; }
        var normalizedGroup = Attoy.Core.Snippets.SnippetValidator.NormalizeGroup(BatchGroup);
        var moved = 0;
        var conflicts = 0;
        foreach (var item in selected)
        {
            try
            {
                _catalog.Update(item.Host with { Group = normalizedGroup });
                moved++;
            }
            catch (Attoy.Core.Records.ConfigConflictException) { conflicts++; }
            catch (HostValidationException ex) { ErrorMessage = string.Join("；", ex.Errors); }
        }
        Reload();
        ImportStatusMessage = $"已移动 {moved} 台主机到分组「{(normalizedGroup.Length == 0 ? "未分组" : normalizedGroup)}」" +
            (conflicts > 0 ? $"，{conflicts} 台冲突已跳过" : string.Empty);
        BatchGroup = string.Empty;
    }

    [RelayCommand]
    private void RequestBatchDelete()
    {
        var selected = Hosts.Where(h => h.IsSelected).ToList();
        if (selected.Count == 0) { ErrorMessage = "请先勾选要删除的主机。"; return; }
        BatchDeleteConfirmText = $"确认删除选中的 {selected.Count} 台主机？此操作不可撤销。";
        IsBatchDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelBatchDelete() => IsBatchDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmBatchDelete()
    {
        var selected = Hosts.Where(h => h.IsSelected).ToList();
        var deleted = 0;
        var failed = 0;
        foreach (var item in selected)
        {
            try { _catalog.Delete(item.Id); deleted++; }
            catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException) { failed++; }
        }
        IsBatchDeleteConfirming = false;
        Reload();
        ImportStatusMessage = $"已删除 {deleted} 台主机" + (failed > 0 ? $"，{failed} 台失败" : string.Empty);
    }

    [RelayCommand]
    private void Refresh() => Reload();

    /// <summary>Reloads the list after an external change (backup import / sync).</summary>
    public void RefreshFromStore() => Reload();

    /// <summary>Import hosts from a file or folder, choosing a parser from the file name/extension/content.</summary>
    public void ImportFile(string path)
    {
        if (_imports is null) { ImportStatusMessage = "导入服务不可用。"; return; }
        var importerId = DetectImporter(path);
        ImportWith(importerId, path);
    }

    public void ImportWith(string importerId, string path)
    {
        if (_imports is null) { ImportStatusMessage = "导入服务不可用。"; return; }
        try
        {
            var result = _imports.Import(importerId, path);
            Reload();
            ImportStatusMessage = $"{result.Summary}" + (result.Messages.Count > 0 ? " · " + string.Join("；", result.Messages.Take(3)) : string.Empty);
            ErrorMessage = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
        {
            ImportStatusMessage = "导入失败：" + ex.Message;
        }
    }

    public void ExportExcel(string path)
    {
        try
        {
            ExcelHostDirectory.Export(_catalog.List(), path);
            ImportStatusMessage = $"已导出主机目录 Excel：{path}";
            ErrorMessage = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportStatusMessage = "导出 Excel 失败：" + ex.Message;
        }
    }

    public void SyncSshConfig(string? path = null)
    {
        if (_sshConfigSync is null) { ImportStatusMessage = "SSH Config 同步不可用。"; return; }
        var configPath = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config")
            : path;
        if (!File.Exists(configPath))
        {
            ImportStatusMessage = $"未找到 SSH config：{configPath}";
            return;
        }
        try
        {
            var result = _sshConfigSync.Sync(configPath);
            Reload();
            ImportStatusMessage = "SSH Config 同步完成：" + result.Summary +
                (result.Messages.Count > 0 ? " · " + string.Join("；", result.Messages.Take(3)) : string.Empty);
            ErrorMessage = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ImportStatusMessage = "SSH Config 同步失败：" + ex.Message;
        }
    }

    public void ImportWithOptions(string importerId, string path, string? masterPassword = null, bool confirmPlaintext = false)
    {
        if (_imports is null) { ImportStatusMessage = "导入服务不可用。"; return; }
        try
        {
            Func<Host, string, bool>? saveCredential = null;
            if (confirmPlaintext && _vault is { IsUnlocked: true })
            {
                saveCredential = (host, password) =>
                {
                    _vault.SetSecret(HostCredentialSecret.VaultName(host.Id),
                        HostCredentialSecret.Serialize(new HostCredentialSecret(Password: password)));
                    return true;
                };
            }
            var result = _imports.ImportWithPassword(importerId, path, masterPassword, confirmPlaintext, saveCredential);
            Reload();
            ImportStatusMessage = result.Summary + (result.Messages.Count > 0 ? " · " + string.Join("；", result.Messages.Take(4)) : string.Empty);
            ErrorMessage = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            ImportStatusMessage = "导入失败：" + ex.Message;
            ErrorMessage = ImportStatusMessage;
        }
    }

    public bool CanPersistImportedCredentials => _vault is { IsUnlocked: true };

    public (int Count, string? Error) PreviewPlaintextPasswords(string importerId, string path, string? masterPassword = null)
    {
        if (_imports is null) return (0, "导入服务不可用。");
        try
        {
            var importer = _imports.FindImporter(importerId);
            if (importer is null) return (0, "未知的导入器。");
            var parsed = importer is IUnlockableHostImporter unlockable && unlockable.RequiresPassword(path)
                ? unlockable.ParseWithPassword(path, masterPassword ?? string.Empty)
                : importer.Parse(path);
            return (parsed.Entries.Count(entry => !string.IsNullOrEmpty(entry.PasswordCandidate)), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            return (0, ex.Message);
        }
    }

    public void ReportImportFailure(string message)
    {
        ImportStatusMessage = "导入失败：" + message;
        ErrorMessage = ImportStatusMessage;
    }

    public bool ImporterRequiresPassword(string importerId, string path) =>
        _imports?.FindImporter(importerId) is IUnlockableHostImporter unlockable && unlockable.RequiresPassword(path);

    public int CountPlaintextPasswords(string importerId, string path, string? masterPassword = null) =>
        PreviewPlaintextPasswords(importerId, path, masterPassword).Count;

    public static string DetectImporter(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".xlsx" or ".xlsm") return "excel";
        if (name.Equals("user.sessions", StringComparison.OrdinalIgnoreCase)) return "windterm";
        if (Directory.Exists(path))
        {
            if (File.Exists(Path.Combine(path, "user.sessions"))) return "windterm";
            return "xshell";
        }
        if (ext is ".xsh" or ".xts") return "xshell";
        if (ext == ".utm") return "uniterm";
        if (ext == ".rdm") return "rdm";
        if (ext == ".csv") return "netcatty";
        if (name.Equals("WinSCP.ini", StringComparison.OrdinalIgnoreCase)) return "winscp";
        if (name.Equals("confCons.xml", StringComparison.OrdinalIgnoreCase)) return "mremoteng";
        if (ext == ".reg" || name.StartsWith("putty", StringComparison.OrdinalIgnoreCase)) return "putty";
        if (ext == ".mxtsessions" || name.Contains("moba", StringComparison.OrdinalIgnoreCase)) return "mobaxterm";
        if (name.Equals("config", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".ssh", StringComparison.OrdinalIgnoreCase)) return "openssh";
        if (ext is ".ini" or ".session") return "securecrt";
        try
        {
            if (File.Exists(path))
            {
                var head = ImportUtil.ReadAllText(path);
                if (head.Contains("\"format\"", StringComparison.Ordinal) && head.Contains("\"uniterm\"", StringComparison.OrdinalIgnoreCase)) return "uniterm";
                if (head.Contains("Hostname/IP", StringComparison.OrdinalIgnoreCase)) return "netcatty";
                if (ext is ".yaml" or ".yml")
                {
                    if (head.Contains("profiles:", StringComparison.OrdinalIgnoreCase)) return "tabby";
                    if (head.Contains("connections:", StringComparison.OrdinalIgnoreCase) || head.Contains("host:", StringComparison.OrdinalIgnoreCase)) return "xpipe";
                    return "tabby";
                }
                if (ext == ".xml")
                {
                    if (head.Contains("confCons", StringComparison.OrdinalIgnoreCase) || head.Contains("<Node", StringComparison.OrdinalIgnoreCase)) return "mremoteng";
                    if (head.Contains("<Connections", StringComparison.OrdinalIgnoreCase) || head.Contains("ConnectionType", StringComparison.OrdinalIgnoreCase)) return "rdm";
                }
                if (ext == ".json")
                {
                    if (head.Contains("SimonTatham", StringComparison.OrdinalIgnoreCase)) return "putty";
                    if (head.Contains("\"securecrt\"", StringComparison.OrdinalIgnoreCase)) return "securecrt";
                    if (head.Contains("\"bookmarkGroups\"", StringComparison.OrdinalIgnoreCase) && head.Contains("\"bookmarks\"", StringComparison.OrdinalIgnoreCase)) return "electerm";
                    if (head.Contains("\"finalshell\"", StringComparison.OrdinalIgnoreCase)) return "finalshell";
                    if (head.Contains("\"xterminal\"", StringComparison.OrdinalIgnoreCase)) return "xterminal";
                    if (head.Contains("\"hosts\"", StringComparison.OrdinalIgnoreCase) && head.Contains("\"encrypted\"", StringComparison.OrdinalIgnoreCase) && head.Contains("\"groups\"", StringComparison.OrdinalIgnoreCase)) return "xterminal";
                    if (head.Contains("\"ssh\"", StringComparison.OrdinalIgnoreCase) && head.Contains("\"host\"", StringComparison.OrdinalIgnoreCase)) return "finalshell";
                    if (head.Contains("\"connections\"", StringComparison.OrdinalIgnoreCase) && head.Contains("\"rdpDomain\"", StringComparison.OrdinalIgnoreCase)) return "rdm";
                    return "electerm";
                }
                if (head.Contains("[Bookmarks", StringComparison.OrdinalIgnoreCase)) return "mobaxterm";
                if (head.Contains("SimonTatham", StringComparison.OrdinalIgnoreCase) || head.StartsWith("Windows Registry Editor", StringComparison.OrdinalIgnoreCase)) return "putty";
                if (head.Contains("[Sessions\\", StringComparison.OrdinalIgnoreCase)) return "winscp";
                if (head.Contains("[CONNECTION]", StringComparison.OrdinalIgnoreCase)) return "xshell";
                if (head.TrimStart().StartsWith("profiles:", StringComparison.Ordinal)) return "tabby";
                if (head.Contains("Hostname=", StringComparison.OrdinalIgnoreCase) || head.Contains("Protocol Name=", StringComparison.OrdinalIgnoreCase)) return "securecrt";
            }
        }
        catch (Exception) { }
        return "openssh";
    }

    private static string TriStateValue(bool? value) => value is true ? "on" : value is false ? "off" : string.Empty;
    private static bool? ParseTriState(HostTriStateOption? option) => option?.Value switch { "on" => true, "off" => false, _ => null };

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
        foreach (var host in hosts) Hosts.Add(new HostListItem(host, PrivacyMaskEnabled));
        RefreshFilterOptions();
        _loadingEditor = true;
        ApplyFilter();
        // Clear the list selection so clicking a row again reopens its editor.
        SelectedHost = null;
        _loadingEditor = false;
        OnPropertyChanged(nameof(HasHosts));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void RefreshFilterOptions()
    {
        _loadingFilters = true;
        var previousGroup = SelectedGroupFilter?.Value ?? string.Empty;
        var previousTag = SelectedTagFilter?.Value ?? string.Empty;
        var previousProtocol = SelectedProtocolFilter?.Value ?? string.Empty;

        var groups = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Hosts)
        {
            if (string.IsNullOrEmpty(item.Host.Group)) continue;
            var parts = item.Host.Group.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 1; i <= parts.Length; i++) groups.Add(string.Join('/', parts.Take(i)));
        }
        GroupFilterOptions.Clear();
        GroupFilterOptions.Add(new HostOption(string.Empty, "全部分组"));
        foreach (var group in groups) GroupFilterOptions.Add(new HostOption(group, group));
        SelectedGroupFilter = GroupFilterOptions.FirstOrDefault(o => o.Value.Equals(previousGroup, StringComparison.OrdinalIgnoreCase)) ?? GroupFilterOptions[0];

        var tags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Hosts)
            foreach (var tag in item.Host.Tags) tags.Add(tag);
        TagFilterOptions.Clear();
        TagFilterOptions.Add(new HostOption(string.Empty, "全部标签"));
        foreach (var tag in tags) TagFilterOptions.Add(new HostOption(tag, tag));
        SelectedTagFilter = TagFilterOptions.FirstOrDefault(o => o.Value.Equals(previousTag, StringComparison.OrdinalIgnoreCase)) ?? TagFilterOptions[0];

        ProtocolFilterOptions.Clear();
        ProtocolFilterOptions.Add(new HostOption(string.Empty, "全部协议"));
        foreach (var protocol in Hosts.Select(h => h.Host.Protocol).Distinct().OrderBy(p => p.ToString(), StringComparer.OrdinalIgnoreCase))
            ProtocolFilterOptions.Add(new HostOption(protocol.ToString(), protocol.ToString().ToUpperInvariant()));
        SelectedProtocolFilter = ProtocolFilterOptions.FirstOrDefault(o => o.Value.Equals(previousProtocol, StringComparison.OrdinalIgnoreCase)) ?? ProtocolFilterOptions[0];
        _loadingFilters = false;
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        var group = SelectedGroupFilter?.Value ?? string.Empty;
        var tag = SelectedTagFilter?.Value ?? string.Empty;
        var protocol = SelectedProtocolFilter?.Value ?? string.Empty;
        var filtered = Hosts.Where(item =>
        {
            var host = item.Host;
            if (query.Length > 0 && !Matches(host, query)) return false;
            if (group.Length > 0 && !(host.Group.Equals(group, StringComparison.OrdinalIgnoreCase) ||
                                      host.Group.StartsWith(group + "/", StringComparison.OrdinalIgnoreCase))) return false;
            if (tag.Length > 0 && !host.Tags.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase))) return false;
            if (protocol.Length > 0 && !host.Protocol.ToString().Equals(protocol, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        });
        var sort = SelectedSortOption?.Value ?? "name";
        filtered = sort switch
        {
            "group" => Order(filtered, h => h.Group + "\u0000" + h.Label),
            "address" => Order(filtered, h => h.Address),
            "port" => Order(filtered, h => h.Port.ToString("D5")),
            "protocol" => Order(filtered, h => h.Protocol + "\u0000" + h.Label),
            _ => Order(filtered, h => h.Label),
        };
        if (SortDescending) filtered = filtered.Reverse();
        FilteredHosts.Clear();
        foreach (var item in filtered) FilteredHosts.Add(item);
        // Keep a selected host visible if it still matches; otherwise clear selection.
        if (SelectedHost is not null && !FilteredHosts.Contains(SelectedHost))
            SelectedHost = FilteredHosts.FirstOrDefault();
        OnPropertyChanged(nameof(HasHosts));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private static IEnumerable<HostListItem> Order(IEnumerable<HostListItem> items, Func<Host, string> key) =>
        items.OrderBy(item => key(item.Host), StringComparer.OrdinalIgnoreCase);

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
        SelectedFileProtocol = FileProtocolOptions.FirstOrDefault(p => p.Value == host.FileProtocol) ?? FileProtocolOptions[0];
        IdentityFile = host.IdentityFile ?? string.Empty;
        StartFolder = host.StartFolder ?? string.Empty;
        LoginCommand = host.LoginCommand ?? string.Empty;
        LoginStepsText = FormatLoginSteps(host.LoginSteps);
        X11Forwarding = host.X11Forwarding;
        AgentForwarding = host.AgentForwarding;
        AllowMcpConnect = host.AllowMcpConnect;
        AutoReconnect = host.AutoReconnect;
        IdentitiesOnly = host.IdentitiesOnly == true;
        Encoding = host.Encoding ?? string.Empty;
        SelectedAutoLinksOverride = AutoLinksOverrideOptions.FirstOrDefault(o => o.Value == TriStateValue(host.AutoLinksOverride)) ?? AutoLinksOverrideOptions[0];
        SelectedSixelOverride = SixelOverrideOptions.FirstOrDefault(o => o.Value == TriStateValue(host.SixelEnabledOverride)) ?? SixelOverrideOptions[0];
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

    /// <summary>Parses one "expect => send" login step per line; blank and # comment lines are ignored.</summary>
    public static IReadOnlyList<HostLoginStep> ParseLoginSteps(string? text)
    {
        var result = new List<HostLoginStep>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var lineNumber = 0;
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var separator = line.IndexOf("=>", StringComparison.Ordinal);
            if (separator < 0)
                throw new FormatException($"登录步骤第 {lineNumber} 行格式应为 expect => send。");
            var expect = line[..separator].Trim();
            var send = line[(separator + 2)..].Trim();
            if (expect.Length == 0)
                throw new FormatException($"登录步骤第 {lineNumber} 行缺少期望文本。");
            if (send.Length == 0)
                throw new FormatException($"登录步骤第 {lineNumber} 行缺少发送内容。");
            result.Add(new HostLoginStep(expect, send));
        }
        return result;
    }

    public static string FormatLoginSteps(IReadOnlyList<HostLoginStep>? steps) =>
        string.Join(Environment.NewLine, (steps ?? []).Select(step => $"{step.Expect} => {step.Send}"));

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
