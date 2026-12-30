using System.Collections.ObjectModel;
using Attoy.Core.Snippets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record SnippetListItem(Snippet Snippet)
{
    public string Id => Snippet.Id;
    public string Name => Snippet.Name;
    public string GroupLine => string.IsNullOrEmpty(Snippet.Group) ? "未分组" : Snippet.Group;
    public string CommandPreview => Snippet.Command.Replace("\r", "").Replace("\n", " ↵ ");
    public string MetaLine => $"{(Snippet.SendEnter ? "发送后回车 ↵" : "不自动回车")}" +
        (string.IsNullOrWhiteSpace(Snippet.Shortcut) ? string.Empty : $" · {Snippet.Shortcut}");
}

public sealed partial class SnippetsPageViewModel : PageViewModel
{
    private readonly SnippetCatalog _catalog;
    private byte[]? _editingRevision;
    private bool _loading;

    public SnippetsPageViewModel(SnippetCatalog catalog)
    {
        _catalog = catalog;
        Reload();
    }

    public override string Title => "快捷命令";
    public override string Subtitle => "保存并发送常用命令，支持变量模板与导入导出。";
    public ObservableCollection<SnippetListItem> Snippets { get; } = [];
    public ObservableCollection<SnippetListItem> FilteredSnippets { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private SnippetListItem? _selectedSnippet;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewSnippet;
    [ObservableProperty] private string _editorTitle = "新建快捷命令";
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _group = string.Empty;
    [ObservableProperty] private string _command = string.Empty;
    [ObservableProperty] private string _icon = string.Empty;
    [ObservableProperty] private string _color = string.Empty;
    [ObservableProperty] private string _shortcut = string.Empty;
    [ObservableProperty] private bool _sendEnter = true;
    [ObservableProperty] private bool _background;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasSnippets => FilteredSnippets.Count > 0;
    public string EmptyText => string.IsNullOrWhiteSpace(SearchQuery) ? "还没有快捷命令。点击「新建」或「导入…」开始。" : "没有匹配的快捷命令。";
    public event Action<Snippet>? SendRequested;
    public event Action? SnippetsChanged;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedSnippetChanged(SnippetListItem? value)
    {
        if (_loading || value is null) return;
        LoadEditor(value.Snippet);
    }

    private void Reload()
    {
        _loading = true;
        Snippets.Clear();
        foreach (var snippet in _catalog.List()) Snippets.Add(new SnippetListItem(snippet));
        _loading = false;
        ApplyFilter();
        OnPropertyChanged(nameof(EmptyText));
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        FilteredSnippets.Clear();
        foreach (var item in Snippets)
        {
            if (query.Length == 0 ||
                item.Snippet.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Snippet.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Snippet.Command.Contains(query, StringComparison.OrdinalIgnoreCase))
                FilteredSnippets.Add(item);
        }
        OnPropertyChanged(nameof(HasSnippets));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void LoadEditor(Snippet snippet)
    {
        _loading = true;
        _editingRevision = _catalog.GetRevision(snippet.Id);
        IsEditorOpen = true;
        IsNewSnippet = false;
        EditorTitle = $"编辑快捷命令 · {snippet.Name}";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = snippet.Name;
        Group = snippet.Group;
        Command = snippet.Command;
        Icon = snippet.Icon ?? string.Empty;
        Color = snippet.Color ?? string.Empty;
        Shortcut = snippet.Shortcut ?? string.Empty;
        SendEnter = snippet.SendEnter;
        Background = snippet.Background;
        _loading = false;
    }

    [RelayCommand]
    private void BeginNew()
    {
        _editingRevision = null;
        _loading = true;
        SelectedSnippet = null;
        IsEditorOpen = true;
        IsNewSnippet = true;
        EditorTitle = "新建快捷命令";
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = string.Empty;
        Group = string.Empty;
        Command = string.Empty;
        Icon = string.Empty;
        Color = string.Empty;
        Shortcut = string.Empty;
        SendEnter = true;
        Background = false;
        _loading = false;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditorOpen = false;
        IsDeleteConfirming = false;
        ErrorMessage = string.Empty;
        SelectedSnippet = null;
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = string.Empty;
        var snippet = new Snippet
        {
            Id = IsNewSnippet ? string.Empty : SelectedSnippet?.Snippet.Id ?? string.Empty,
            Name = Name,
            Group = Group,
            Command = Command,
            Icon = Icon,
            Color = Color,
            Shortcut = Shortcut,
            SendEnter = SendEnter,
            Background = Background,
            SortOrder = IsNewSnippet ? 0 : SelectedSnippet?.Snippet.SortOrder ?? 0,
        };
        try
        {
            if (IsNewSnippet) _catalog.Add(snippet);
            else
            {
                if (SelectedSnippet is null) { ErrorMessage = "请选择要保存的快捷命令。"; return; }
                _catalog.Update(snippet, _editingRevision ?? throw new SnippetValidationException(["缺少编辑版本"]));
            }
            Reload();
            IsEditorOpen = false;
            IsDeleteConfirming = false;
            StatusMessage = IsNewSnippet ? "快捷命令已创建。" : "快捷命令已保存。";
            SelectedSnippet = null;
            SnippetsChanged?.Invoke();
        }
        catch (SnippetValidationException ex)
        {
            ErrorMessage = string.Join("；", ex.Errors);
        }
        catch (Attoy.Core.Records.ConfigConflictException)
        {
            ErrorMessage = "快捷命令已被其他窗口修改，请重新选择后再编辑。";
            Reload();
        }
        catch (Attoy.Core.Records.ConfigStoreException ex)
        {
            ErrorMessage = ex.Message;
            Reload();
        }
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedSnippet is null) return;
        DeleteConfirmText = $"确认删除快捷命令「{SelectedSnippet.Name}」？";
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedSnippet is null) return;
        try
        {
            _catalog.Delete(SelectedSnippet.Id);
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            SelectedSnippet = null;
            Reload();
            StatusMessage = "快捷命令已删除。";
            SnippetsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            ErrorMessage = ex.Message;
            IsDeleteConfirming = false;
            Reload();
        }
    }

    [RelayCommand]
    private void SendSelected()
    {
        Snippet? snippet = SelectedSnippet?.Snippet ?? (IsEditorOpen
            ? new Snippet { Name = Name, Group = Group, Command = Command, SendEnter = SendEnter }
            : null);
        if (snippet is null || string.IsNullOrWhiteSpace(snippet.Command))
        {
            ErrorMessage = "请选择一条快捷命令。";
            return;
        }
        ErrorMessage = string.Empty;
        SendRequested?.Invoke(snippet);
    }

    [RelayCommand]
    private void MoveSelectedUp() => MoveSelected(-1);

    [RelayCommand]
    private void MoveSelectedDown() => MoveSelected(1);

    private void MoveSelected(int delta)
    {
        if (SelectedSnippet is not { } selected) return;
        var items = Snippets.ToList();
        var index = items.IndexOf(selected);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= items.Count) return;
        items.RemoveAt(index);
        items.Insert(target, selected);
        _catalog.Reorder(items.Select(item => item.Id).ToList());
        Reload();
        SelectedSnippet = Snippets.FirstOrDefault(item => item.Id == selected.Id);
        SnippetsChanged?.Invoke();
    }

    [RelayCommand]
    private void Refresh() => Reload();

    /// <summary>Reloads the list after an external change (backup import / sync).</summary>
    public void RefreshFromStore() => Reload();

    public void ImportFile(string path)
    {
        try
        {
            var parsed = SnippetImportExport.Parse(File.ReadAllText(path), Path.GetFileName(path));
            var existing = _catalog.List();
            var added = 0;
            foreach (var snippet in parsed.Snippets)
            {
                if (existing.Any(e => e.Name.Equals(snippet.Name, StringComparison.OrdinalIgnoreCase) && e.Command == snippet.Command)) continue;
                _catalog.Add(snippet);
                added++;
            }
            Reload();
            SnippetsChanged?.Invoke();
            StatusMessage = $"已导入 {added} 条快捷命令" + (parsed.Skipped > 0 ? $"，跳过 {parsed.Skipped} 条" : string.Empty) +
                (parsed.Messages.Count > 0 ? " · " + string.Join("；", parsed.Messages.Take(3)) : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SnippetValidationException or System.Text.Json.JsonException)
        {
            ErrorMessage = "导入失败：" + ex.Message;
        }
    }

    public void ExportJson(string path)
    {
        try
        {
            File.WriteAllText(path, SnippetImportExport.ExportMottyJson(_catalog.List()));
            StatusMessage = "已导出快捷命令 JSON：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = "导出失败：" + ex.Message;
        }
    }

    public void ExportPlainText(string path)
    {
        try
        {
            File.WriteAllText(path, SnippetImportExport.ExportPlainText(_catalog.List()));
            StatusMessage = "已导出纯文本快捷命令：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = "导出失败：" + ex.Message;
        }
    }
}
