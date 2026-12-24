using System.Collections.ObjectModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record FileEntryItem(FileEntry Entry)
{
    public string Name => Entry.Name;
    public string Icon => Entry.Kind switch
    {
        FileEntryKind.Directory => "📁",
        FileEntryKind.Link => "🔗",
        _ => "📄",
    };
    public bool IsDirectory => Entry.Kind == FileEntryKind.Directory;
    public string SizeText => IsDirectory ? "<DIR>" : FormatSize(Entry.Size);
    public string TypeText => Entry.Kind switch
    {
        FileEntryKind.Directory => "目录",
        FileEntryKind.Link => "链接",
        FileEntryKind.File => "文件",
        _ => "其他",
    };
    public string Permissions => Entry.Permissions;
    public string ModifiedText => Entry.Modified?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";

    private static string FormatSize(long size)
    {
        if (size < 1024) return $"{size} B";
        double value = size;
        string[] units = ["KB", "MB", "GB", "TB"];
        var unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        return $"{value:0.#} {units[unit]}";
    }
}

/// <summary>Local or remote directory browser with sorting, hidden/search filters and basic file operations.</summary>
public sealed partial class FileBrowserViewModel : ObservableObject
{
    private readonly List<FileEntryItem> _all = [];

    public FileBrowserViewModel(IFileBackend backend, string? initialPath = null)
    {
        Backend = backend;
        CurrentPath = backend.Normalize(initialPath ?? (backend.IsRemote ? "." : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        PathInput = CurrentPath;
    }

    public IFileBackend Backend { get; }
    public bool IsRemote => Backend.IsRemote;
    public string Title => Backend.IsRemote ? "远程" : "本地";
    public ObservableCollection<FileEntryItem> FilteredEntries { get; } = [];

    [ObservableProperty] private string _currentPath;
    [ObservableProperty] private string _pathInput;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _showHidden;
    [ObservableProperty] private FileEntryItem? _selectedEntry;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasEntries => FilteredEntries.Count > 0;
    public string EmptyText => _all.Count == 0 ? "目录为空" : "没有匹配的条目";

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnShowHiddenChanged(bool value) => ApplyFilter();

    public async Task InitializeAsync()
    {
        await NavigateAsync(CurrentPath);
    }

    [RelayCommand]
    private async Task RefreshAsync() => await RefreshCoreAsync();

    [RelayCommand]
    private async Task UpAsync() => await NavigateAsync(Backend.Parent(CurrentPath));

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedEntry is { IsDirectory: true } directory)
            await NavigateAsync(directory.Entry.FullPath);
    }

    public async Task NavigateAsync(string path)
    {
        var normalized = Backend.Normalize(path);
        var entries = await ListSafeAsync(normalized);
        if (entries is null) return;
        CurrentPath = normalized;
        PathInput = normalized;
        StatusMessage = string.Empty;
        ApplyEntries(entries);
    }

    private async Task RefreshCoreAsync()
    {
        var entries = await ListSafeAsync(CurrentPath);
        if (entries is null) return;
        ApplyEntries(entries);
    }

    private async Task<IReadOnlyList<FileEntry>?> ListSafeAsync(string path)
    {
        try
        {
            ErrorMessage = string.Empty;
            return await Backend.ListAsync(path);
        }
        catch (Exception ex)
        {
            ErrorMessage = "读取目录失败：" + ex.Message;
            return null;
        }
    }

    private void ApplyEntries(IReadOnlyList<FileEntry> entries)
    {
        _all.Clear();
        var items = entries
            .Where(entry => entry.Kind != FileEntryKind.Directory || entry.Name is not ("." or ".."))
            .OrderBy(entry => entry.Kind == FileEntryKind.Directory ? 0 : 1)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new FileEntryItem(entry));
        _all.AddRange(items);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        FilteredEntries.Clear();
        foreach (var item in _all)
        {
            if (!ShowHidden && item.Name.StartsWith('.')) continue;
            if (query.Length > 0 &&
                !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Permissions.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            FilteredEntries.Add(item);
        }
        if (SelectedEntry is not null && !FilteredEntries.Contains(SelectedEntry))
            SelectedEntry = null;
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EmptyText));
    }

    public async Task CreateDirectoryAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            ErrorMessage = string.Empty;
            await Backend.CreateDirectoryAsync(Backend.Combine(CurrentPath, name.Trim()));
            StatusMessage = $"已新建目录：{name.Trim()}";
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = "新建目录失败：" + ex.Message;
        }
    }

    public async Task RenameSelectedAsync(string newName)
    {
        if (SelectedEntry is not { } item || string.IsNullOrWhiteSpace(newName)) return;
        try
        {
            ErrorMessage = string.Empty;
            await Backend.RenameAsync(item.Entry.FullPath, newName.Trim());
            StatusMessage = $"已重命名：{item.Name} → {newName.Trim()}";
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = "重命名失败：" + ex.Message;
        }
    }

    public async Task DeleteSelectedAsync()
    {
        if (SelectedEntry is not { } item) return;
        try
        {
            ErrorMessage = string.Empty;
            await Backend.DeleteAsync(item.Entry);
            StatusMessage = $"已删除：{item.Name}";
            SelectedEntry = null;
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = "删除失败：" + ex.Message;
        }
    }
}
