using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record ForwardTypeOption(ForwardType Value, string Label);
public sealed record ForwardHostOption(string Id, string Label);

public sealed partial class ForwardRuleItem : ObservableObject
{
    public ForwardRuleItem(ForwardRule rule, string hostLabel)
    {
        Rule = rule;
        HostLabel = hostLabel;
    }

    public ForwardRule Rule { get; }
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string HostLabel { get; }
    public string TypeLabel => ForwardsPageViewModel.TypeLabel(Rule.Type);
    public string BindSummary => $"{Rule.BindAddress}:{Rule.BindPort}";
    public string TargetSummary => Rule.Type is ForwardType.Local or ForwardType.Remote
        ? $"{Rule.TargetHost}:{Rule.TargetPort}"
        : (Rule.Type == ForwardType.Socks5 ? "SOCKS5 动态代理" : "HTTP CONNECT 代理");
    public string Summary => $"{HostLabel} · {BindSummary} → {TargetSummary}";
    [ObservableProperty] private ForwardState _state = ForwardState.Stopped;
    [ObservableProperty] private string _error = string.Empty;
    [ObservableProperty] private string _statusText = "已停止";
    [ObservableProperty] private string _statsText = string.Empty;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool IsRunning => State == ForwardState.Running;

    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStateChanged(ForwardState value) => OnPropertyChanged(nameof(IsRunning));

    public void UpdateRuntime(ForwardRuntimeInfo? info)
    {
        State = info?.State ?? ForwardState.Stopped;
        Error = info?.Error ?? string.Empty;
        StatusText = State switch
        {
            ForwardState.Waiting => "等待 SSH 连接",
            ForwardState.Starting => "启动中",
            ForwardState.Running => info is { BoundPort: > 0 } ? $"运行中 · 端口 {info.BoundPort}" : "运行中",
            ForwardState.Failed => "启动失败",
            _ => "已停止",
        };
        if (State == ForwardState.Running && info?.Stats is { } stats)
        {
            StatsText = $"连接 {stats.Active}/{stats.Accepted} · ↑{FormatBytes(stats.BytesUp)} ↓{FormatBytes(stats.BytesDown)}";
        }
        else
        {
            StatsText = string.Empty;
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}

/// <summary>Port-forward rules page: persisted CRUD, explicit start/stop and live status/stats.</summary>
public sealed partial class ForwardsPageViewModel : PageViewModel
{
    private readonly ForwardCatalog _catalog;
    private readonly HostCatalog _hosts;
    private readonly ForwardManager? _manager;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private byte[]? _editingRevision;
    private bool _loadingEditor;

    public ForwardsPageViewModel(ForwardCatalog catalog, HostCatalog hosts, ForwardManager? manager = null)
    {
        _catalog = catalog;
        _hosts = hosts;
        _manager = manager;
        TypeOptions =
        [
            new ForwardTypeOption(ForwardType.Local, "本地转发（-L）"),
            new ForwardTypeOption(ForwardType.Remote, "远程转发（-R）"),
            new ForwardTypeOption(ForwardType.Socks5, "SOCKS5 动态代理"),
            new ForwardTypeOption(ForwardType.HttpConnect, "HTTP CONNECT 代理"),
        ];
        _selectedType = TypeOptions[0];
        if (_manager is not null) _manager.StateChanged += OnStateChanged;
        Reload();
    }

    public override string Title => "端口转发";
    public override string Subtitle => "保存的转发规则：显式启停、状态与流量统计（默认仅监听回环地址）。";
    public IReadOnlyList<ForwardTypeOption> TypeOptions { get; }
    public ObservableCollection<ForwardHostOption> HostOptions { get; } = [];
    public ObservableCollection<ForwardRuleItem> Rules { get; } = [];
    public ObservableCollection<ForwardRuleItem> FilteredRules { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private ForwardRuleItem? _selectedRule;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewRule;
    [ObservableProperty] private string _editorTitle = "新建转发规则";
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private ForwardHostOption? _selectedHost;
    [ObservableProperty] private ForwardTypeOption _selectedType;
    [ObservableProperty] private string _bindAddress = "127.0.0.1";
    [ObservableProperty] private string _bindPortText = "8080";
    [ObservableProperty] private string _targetHost = string.Empty;
    [ObservableProperty] private string _targetPortText = "80";
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasRules => FilteredRules.Count > 0;
    public bool HasSelection => SelectedRule is not null;
    public string EmptyListText => Rules.Count == 0 ? "还没有保存的端口转发规则。点击「新建规则」创建，规则不会自动启动。" : "没有匹配的转发规则。";
    public bool ShowTargetFields => SelectedType.Value is ForwardType.Local or ForwardType.Remote;
    public string BindWarning => BindAddress.Trim() is "0.0.0.0" or "::"
        ? "监听 0.0.0.0 会暴露给其他机器，请确认防火墙与访问控制。"
        : string.Empty;
    public bool HasBindWarning => !string.IsNullOrEmpty(BindWarning);

    public event Action<ForwardRule>? StartRequested;
    public event Action<ForwardRule>? StopRequested;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnBindAddressChanged(string value)
    {
        OnPropertyChanged(nameof(BindWarning));
        OnPropertyChanged(nameof(HasBindWarning));
    }
    partial void OnSelectedTypeChanged(ForwardTypeOption value) => OnPropertyChanged(nameof(ShowTargetFields));
    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnSelectedRuleChanged(ForwardRuleItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        if (_loadingEditor || value is null) return;
        LoadEditor(value.Rule);
    }

    private void OnStateChanged(ForwardRuntimeInfo info)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) UpdateRuntime(info);
        else _ui.Post(_ => UpdateRuntime(info), null);
    }

    public void UpdateRuntime(ForwardRuntimeInfo info)
    {
        var item = Rules.FirstOrDefault(rule => rule.Id == info.RuleId);
        item?.UpdateRuntime(info);
    }

    public static string TypeLabel(ForwardType type) => type switch
    {
        ForwardType.Local => "本地转发",
        ForwardType.Remote => "远程转发",
        ForwardType.Socks5 => "SOCKS5",
        ForwardType.HttpConnect => "HTTP CONNECT",
        _ => type.ToString(),
    };

    [RelayCommand]
    private void BeginNew()
    {
        _editingRevision = null;
        _loadingEditor = true;
        SelectedRule = null;
        IsNewRule = true;
        IsEditorOpen = true;
        EditorTitle = "新建转发规则";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = string.Empty;
        SelectedHost = HostOptions.FirstOrDefault();
        SelectedType = TypeOptions[0];
        BindAddress = "127.0.0.1";
        BindPortText = "8080";
        TargetHost = string.Empty;
        TargetPortText = "80";
        _loadingEditor = false;
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = string.Empty;
        if (!int.TryParse(BindPortText.Trim(), out var bindPort) || bindPort is < 1 or > 65535)
        {
            ErrorMessage = "监听端口必须在 1–65535 之间。";
            return;
        }
        var needsTarget = SelectedType.Value is ForwardType.Local or ForwardType.Remote;
        var targetPort = 0;
        if (needsTarget && (!int.TryParse(TargetPortText.Trim(), out targetPort) || targetPort is < 1 or > 65535))
        {
            ErrorMessage = "目标端口必须在 1–65535 之间。";
            return;
        }
        if (SelectedHost is null)
        {
            ErrorMessage = "请先创建并选择所属主机。";
            return;
        }
        var rule = new ForwardRule
        {
            Id = IsNewRule ? string.Empty : SelectedRule?.Id ?? string.Empty,
            Name = Name,
            HostId = SelectedHost.Id,
            Type = SelectedType.Value,
            BindAddress = BindAddress,
            BindPort = bindPort,
            TargetHost = needsTarget ? TargetHost : string.Empty,
            TargetPort = needsTarget ? targetPort : 0,
            AutoStart = SelectedRule?.Rule.AutoStart ?? false,
        };
        try
        {
            if (IsNewRule) _catalog.Add(rule);
            else _catalog.Update(rule, _editingRevision ?? throw new ForwardValidationException(["缺少编辑版本，请重新选择规则。"]));
            Reload();
            IsEditorOpen = false;
            IsDeleteConfirming = false;
        }
        catch (ForwardValidationException ex)
        {
            ErrorMessage = string.Join("；", ex.Errors);
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = "转发规则已被其他窗口修改，请重新选择后再编辑。";
            Reload();
        }
        catch (ForwardNotFoundException)
        {
            ErrorMessage = "转发规则已不存在，可能已被删除。";
            Reload();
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
        if (SelectedRule is null) return;
        DeleteConfirmText = $"确认删除转发规则「{SelectedRule.Name}」？运行中的隧道也会停止。";
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedRule is null) return;
        var id = SelectedRule.Id;
        try
        {
            _manager?.Stop(id);
            _catalog.Delete(id);
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            Reload();
        }
        catch (ForwardNotFoundException)
        {
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            Reload();
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = "删除时发现规则已被修改，请重试。";
            IsDeleteConfirming = false;
            Reload();
        }
    }

    [RelayCommand]
    private void StartSelected()
    {
        if (SelectedRule is not { } item) return;
        item.UpdateRuntime(new ForwardRuntimeInfo(item.Id, ForwardState.Starting));
        StartRequested?.Invoke(item.Rule);
    }

    [RelayCommand]
    private void StopSelected()
    {
        if (SelectedRule is not { } item) return;
        StopRequested?.Invoke(item.Rule);
    }

    [RelayCommand]
    private void Refresh()
    {
        Reload();
        if (_manager is not null)
            foreach (var rule in Rules) rule.UpdateRuntime(_manager.GetInfo(rule.Id));
    }

    private void Reload()
    {
        HostOptions.Clear();
        foreach (var host in _hosts.List())
            HostOptions.Add(new ForwardHostOption(host.Id, $"{host.Label}（{host.User}@{host.Address}:{host.Port}）"));
        IReadOnlyList<ForwardRule> rules;
        try { rules = _catalog.List(); }
        catch (ConfigStoreException ex)
        {
            rules = [];
            ErrorMessage = ex.Message;
        }
        var hostLabels = HostOptions.ToDictionary(option => option.Id, option => option.Label, StringComparer.Ordinal);
        _loadingEditor = true;
        SelectedRule = null;
        Rules.Clear();
        foreach (var rule in rules)
        {
            var label = hostLabels.TryGetValue(rule.HostId, out var hostLabel) ? hostLabel : "（主机已删除）";
            var item = new ForwardRuleItem(rule, label);
            if (_manager is not null) item.UpdateRuntime(_manager.GetInfo(rule.Id));
            Rules.Add(item);
        }
        _loadingEditor = false;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        var selectedId = SelectedRule?.Id;
        _loadingEditor = true;
        FilteredRules.Clear();
        foreach (var item in Rules)
        {
            if (query.Length == 0 ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.HostLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.TypeLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.BindSummary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.TargetSummary.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredRules.Add(item);
            }
        }
        _loadingEditor = false;
        if (selectedId is not null && !FilteredRules.Any(item => item.Id == selectedId))
            SelectedRule = null;
        OnPropertyChanged(nameof(HasRules));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void LoadEditor(ForwardRule rule)
    {
        _loadingEditor = true;
        _editingRevision = _catalog.GetRevision(rule.Id);
        IsEditorOpen = true;
        IsNewRule = false;
        EditorTitle = $"编辑转发规则 · {rule.Name}";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = rule.Name;
        SelectedHost = HostOptions.FirstOrDefault(option => option.Id == rule.HostId);
        SelectedType = TypeOptions.FirstOrDefault(option => option.Value == rule.Type) ?? TypeOptions[0];
        BindAddress = rule.BindAddress;
        BindPortText = rule.BindPort.ToString();
        TargetHost = rule.TargetHost;
        TargetPortText = rule.TargetPort > 0 ? rule.TargetPort.ToString() : "80";
        _loadingEditor = false;
    }
}
