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
        : (Rule.Type == ForwardType.Socks5
            ? Localization.TCurrent("i18n.page_vm.forwards.target_socks5_proxy")
            : Localization.TCurrent("i18n.page_vm.forwards.target_http_connect_proxy"));
    public string Summary => $"{HostLabel} · {BindSummary} → {TargetSummary}";
    [ObservableProperty] private ForwardState _state = ForwardState.Stopped;
    [ObservableProperty] private string _error = string.Empty;
    [ObservableProperty] private string _statusText = Localization.TCurrent("i18n.page_vm.forwards.status_stopped");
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
            ForwardState.Waiting => Localization.TCurrent("i18n.page_vm.forwards.status_waiting_ssh"),
            ForwardState.Starting => Localization.TCurrent("i18n.page_vm.forwards.status_starting"),
            ForwardState.Running => info is { BoundPort: > 0 }
                ? Localization.FormatCurrent("i18n.page_vm.forwards.status_running_port_format", info.BoundPort)
                : Localization.TCurrent("i18n.page_vm.forwards.status_running"),
            ForwardState.Failed => Localization.TCurrent("i18n.page_vm.forwards.status_failed"),
            _ => Localization.TCurrent("i18n.page_vm.forwards.status_stopped"),
        };
        if (State == ForwardState.Running && info?.Stats is { } stats)
        {
            StatsText = Localization.FormatCurrent("i18n.page_vm.forwards.stats_format", stats.Active, stats.Accepted, FormatBytes(stats.BytesUp), FormatBytes(stats.BytesDown));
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
            new ForwardTypeOption(ForwardType.Local, Localization.TCurrent("i18n.page_vm.forwards.type_option_local")),
            new ForwardTypeOption(ForwardType.Remote, Localization.TCurrent("i18n.page_vm.forwards.type_option_remote")),
            new ForwardTypeOption(ForwardType.Socks5, Localization.TCurrent("i18n.page_vm.forwards.target_socks5_proxy")),
            new ForwardTypeOption(ForwardType.HttpConnect, Localization.TCurrent("i18n.page_vm.forwards.target_http_connect_proxy")),
        ];
        _selectedType = TypeOptions[0];
        if (_manager is not null) _manager.StateChanged += OnStateChanged;
        Reload();
    }

    public override string Title => Localization.TCurrent("i18n.page_vm.forwards.title");
    public override string Subtitle => Localization.TCurrent("i18n.page_vm.forwards.subtitle");
    public IReadOnlyList<ForwardTypeOption> TypeOptions { get; }
    public ObservableCollection<ForwardHostOption> HostOptions { get; } = [];
    public ObservableCollection<ForwardRuleItem> Rules { get; } = [];
    public ObservableCollection<ForwardRuleItem> FilteredRules { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private ForwardRuleItem? _selectedRule;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewRule;
    [ObservableProperty] private string _editorTitle = Localization.TCurrent("i18n.page_vm.forwards.editor_title_new");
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
    public string EmptyListText => Rules.Count == 0
        ? Localization.TCurrent("i18n.page_vm.forwards.empty_list")
        : Localization.TCurrent("i18n.page_vm.forwards.empty_list_no_match");
    public bool ShowTargetFields => SelectedType.Value is ForwardType.Local or ForwardType.Remote;
    public string BindWarning => BindAddress.Trim() is "0.0.0.0" or "::"
        ? Localization.TCurrent("i18n.page_vm.forwards.bind_warning")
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
        ForwardType.Local => Localization.TCurrent("i18n.page_vm.forwards.type_local"),
        ForwardType.Remote => Localization.TCurrent("i18n.page_vm.forwards.type_remote"),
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
        EditorTitle = Localization.TCurrent("i18n.page_vm.forwards.editor_title_new");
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
            ErrorMessage = Localization.TCurrent("i18n.page_vm.forwards.error_bind_port_range");
            return;
        }
        var needsTarget = SelectedType.Value is ForwardType.Local or ForwardType.Remote;
        var targetPort = 0;
        if (needsTarget && (!int.TryParse(TargetPortText.Trim(), out targetPort) || targetPort is < 1 or > 65535))
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.forwards.error_target_port_range");
            return;
        }
        if (SelectedHost is null)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.forwards.error_select_host");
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
            else _catalog.Update(rule, _editingRevision ?? throw new ForwardValidationException([Localization.TCurrent("i18n.page_vm.forwards.error_missing_edit_revision")]));
            Reload();
            IsEditorOpen = false;
            IsDeleteConfirming = false;
        }
        catch (ForwardValidationException ex)
        {
            ErrorMessage = string.Join(Localization.TCurrent("i18n.page_vm.common.list_separator"), ex.Errors);
        }
        catch (ConfigConflictException)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.forwards.error_rule_conflict");
            Reload();
        }
        catch (ForwardNotFoundException)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.forwards.error_rule_not_found");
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
        DeleteConfirmText = Localization.FormatCurrent("i18n.page_vm.forwards.delete_confirm_format", SelectedRule.Name);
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
            ErrorMessage = Localization.TCurrent("i18n.page_vm.forwards.error_delete_conflict");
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
            HostOptions.Add(new ForwardHostOption(host.Id,
                Localization.FormatCurrent("i18n.page_vm.forwards.host_option_format", host.Label, host.User, host.Address, host.Port)));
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
            var label = hostLabels.TryGetValue(rule.HostId, out var hostLabel) ? hostLabel : Localization.TCurrent("i18n.page_vm.forwards.host_deleted_label");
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
        EditorTitle = Localization.FormatCurrent("i18n.page_vm.forwards.editor_title_edit_format", rule.Name);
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
