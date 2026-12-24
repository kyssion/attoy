using System.Collections.ObjectModel;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Records;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record JumpRouteItem(JumpRoute Route, string HostsText)
{
    public string Id => Route.Id;
    public string Name => Route.Name;
    public string Summary => $"{Route.HostIds.Count} 跳：{HostsText}";
}

public sealed partial class JumpHostChoice : ObservableObject
{
    public JumpHostChoice(Host host)
    {
        Host = host;
        Label = $"{host.Label}（{host.User}@{host.Address}:{host.Port}）";
    }
    public Host Host { get; }
    public string Id => Host.Id;
    public string Label { get; }
    [ObservableProperty] private bool _isSelected;
}

public sealed partial class JumpRoutesPageViewModel : PageViewModel
{
    private readonly JumpRouteCatalog _routes;
    private readonly HostCatalog _hosts;
    private byte[]? _editingRevision;
    private bool _loading;

    public JumpRoutesPageViewModel(JumpRouteCatalog routes, HostCatalog hosts)
    {
        _routes = routes;
        _hosts = hosts;
        Reload();
    }

    public override string Title => "跳板路由";
    public override string Subtitle => "命名跳板链：按顺序连接各跳板主机，每跳独立认证与主机密钥校验（主机编辑中填写跳板路由 ID 使用）。";
    public ObservableCollection<JumpHostChoice> HostChoices { get; } = [];
    public ObservableCollection<JumpHostChoice> ApplyHostChoices { get; } = [];
    public ObservableCollection<JumpRouteItem> Routes { get; } = [];

    [ObservableProperty] private JumpRouteItem? _selectedRoute;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewRoute;
    [ObservableProperty] private string _editorTitle = "新建跳板路由";
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasRoutes => Routes.Count > 0;
    public string EmptyListText => "还没有跳板路由。点击「新建路由」创建多跳链路。";

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnSelectedRouteChanged(JumpRouteItem? value)
    {
        if (_loading || value is null) return;
        LoadEditor(value.Route);
    }

    [RelayCommand]
    private void BeginNew()
    {
        _editingRevision = null;
        _loading = true;
        SelectedRoute = null;
        IsNewRoute = true;
        IsEditorOpen = true;
        EditorTitle = "新建跳板路由";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = string.Empty;
        foreach (var choice in HostChoices) choice.IsSelected = false;
        foreach (var choice in ApplyHostChoices) choice.IsSelected = false;
        _loading = false;
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = string.Empty;
        var endpoint = _hosts.List().ToDictionary(host => host.Id, host => host.Label, StringComparer.Ordinal);
        var route = new JumpRoute
        {
            Id = IsNewRoute ? string.Empty : SelectedRoute?.Id ?? string.Empty,
            Name = Name,
            HostIds = HostChoices.Where(choice => choice.IsSelected).Select(choice => choice.Id).ToList(),
        };
        var errors = JumpRouteValidator.Validate(route, endpoint);
        if (errors.Count > 0)
        {
            ErrorMessage = string.Join("；", errors);
            return;
        }
        try
        {
            JumpRoute saved;
            if (IsNewRoute) saved = _routes.Add(route);
            else saved = _routes.Update(route, _editingRevision ?? throw new ProxyValidationException(["缺少编辑版本，请重新选择路由。"]));
            foreach (var choice in ApplyHostChoices)
            {
                var host = _hosts.Get(choice.Id);
                if (host is null) continue;
                if (choice.IsSelected && host.JumpHostId != saved.Id)
                    _hosts.Update(host with { JumpHostId = saved.Id }, _hosts.GetRevision(host.Id)!);
                else if (!choice.IsSelected && host.JumpHostId == saved.Id)
                    _hosts.Update(host with { JumpHostId = null }, _hosts.GetRevision(host.Id)!);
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
            ErrorMessage = "跳板路由已被其他窗口修改，请重新选择后再编辑。";
            Reload();
        }
        catch (ProxyNotFoundException)
        {
            ErrorMessage = "跳板路由已不存在。";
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
        if (SelectedRoute is null) return;
        DeleteConfirmText = $"确认删除跳板路由「{SelectedRoute.Name}」？引用它的主机将失去跳板链。";
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedRoute is null) return;
        try
        {
            _routes.Delete(SelectedRoute.Id);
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
            ErrorMessage = "删除时发现路由已被修改，请重试。";
            IsDeleteConfirming = false;
            Reload();
        }
    }

    [RelayCommand]
    private void Refresh() => Reload();

    private void Reload()
    {
        var hosts = _hosts.List();
        _loading = true;
        HostChoices.Clear();
        ApplyHostChoices.Clear();
        foreach (var host in hosts)
        {
            HostChoices.Add(new JumpHostChoice(host));
            ApplyHostChoices.Add(new JumpHostChoice(host));
        }
        var hostLabels = hosts.ToDictionary(host => host.Id, host => host.Label, StringComparer.Ordinal);
        Routes.Clear();
        foreach (var route in _routes.List())
        {
            var text = string.Join(" → ", route.HostIds.Select(id => hostLabels.TryGetValue(id, out var label) ? label : $"（缺失 {id}）"));
            Routes.Add(new JumpRouteItem(route, text));
        }
        SelectedRoute = null;
        _loading = false;
        OnPropertyChanged(nameof(HasRoutes));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void LoadEditor(JumpRoute route)
    {
        _loading = true;
        _editingRevision = _routes.GetRevision(route.Id);
        IsEditorOpen = true;
        IsNewRoute = false;
        EditorTitle = $"编辑跳板路由 · {route.Name}";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = route.Name;
        foreach (var choice in HostChoices) choice.IsSelected = route.HostIds.Contains(choice.Id);
        foreach (var choice in ApplyHostChoices)
            choice.IsSelected = string.Equals(choice.Host.JumpHostId, route.Id, StringComparison.Ordinal);
        _loading = false;
    }
}
