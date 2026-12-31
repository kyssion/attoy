using System.Collections.ObjectModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

public enum FileSortMode
{
    Name,
    Size,
    Modified,
}

public sealed record FileEntryItem(FileEntry Entry, string? ParentFolder = null)
{
    public string Name => Entry.Name;
    public string LocationText => ParentFolder ?? string.Empty;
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
        FileEntryKind.Directory => Localization.TCurrent("i18n.file_ui.type_directory"),
        FileEntryKind.Link => Localization.TCurrent("i18n.file_ui.type_link"),
        FileEntryKind.File => Localization.TCurrent("i18n.file_ui.type_file"),
        _ => Localization.TCurrent("i18n.file_ui.type_other"),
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

/// <summary>Process-wide file clipboard shared between local/remote browsers and dual panes.</summary>
public sealed class FileClipboard
{
    private readonly object _gate = new();
    private List<FileEntry> _entries = [];
    private IFileBackend? _backend;
    private bool _cut;

    public static FileClipboard Current { get; } = new();

    public bool HasItems { get { lock (_gate) return _entries.Count > 0; } }
    public int Count { get { lock (_gate) return _entries.Count; } }
    public bool IsCut { get { lock (_gate) return _cut; } }

    public void Set(IFileBackend backend, IEnumerable<FileEntry> entries, bool cut)
    {
        lock (_gate)
        {
            _backend = backend;
            _entries = entries.ToList();
            _cut = cut;
        }
    }

    public (IFileBackend? Backend, IReadOnlyList<FileEntry> Entries, bool Cut) Snapshot()
    {
        lock (_gate) return (_backend, _entries.ToList(), _cut);
    }

    public void Clear()
    {
        lock (_gate) { _entries = []; _backend = null; _cut = false; }
    }
}

public sealed record FileBreadcrumb(string Name, string Path);

public sealed record FilePlaceItem(string Name, string Path, bool IsBookmark, string? BookmarkId = null, FileBookmark? Bookmark = null)
{
    public string Label => IsBookmark ? "★ " + Name : Name;
}

/// <summary>Lazy folder tree node; children are listed only when the node is expanded.</summary>
public sealed partial class FileTreeNodeViewModel : ObservableObject
{
    private readonly FileBrowserViewModel? _owner;
    private bool _loaded;

    internal FileTreeNodeViewModel(FileBrowserViewModel owner, string name, string fullPath)
    {
        _owner = owner;
        Name = name;
        FullPath = fullPath;
        Children.Add(new FileTreeNodeViewModel());
    }

    private FileTreeNodeViewModel()
    {
        Name = "…";
        FullPath = string.Empty;
        IsPlaceholder = true;
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsPlaceholder { get; }
    public ObservableCollection<FileTreeNodeViewModel> Children { get; } = [];

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnIsExpandedChanged(bool value)
    {
        if (value) _ = LoadChildrenAsync();
    }

    public async Task LoadChildrenAsync()
    {
        if (_owner is null || IsPlaceholder || _loaded || IsLoading) return;
        IsLoading = true;
        ErrorMessage = string.Empty;
        try
        {
            var entries = await _owner.Backend.ListAsync(FullPath);
            var directories = entries
                .Where(entry => entry.Kind == FileEntryKind.Directory && entry.Name is not ("." or ".."))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            Children.Clear();
            foreach (var directory in directories)
                Children.Add(new FileTreeNodeViewModel(_owner, directory.Name, directory.FullPath));
            _loaded = true;
        }
        catch (Exception ex)
        {
            Children.Clear();
            Children.Add(new FileTreeNodeViewModel());
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }
}

