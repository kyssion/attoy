using System.Collections.ObjectModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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

/// <summary>Local or remote directory browser with sorting, hidden/search filters and basic file operations.</summary>
public sealed partial class FileBrowserViewModel : ObservableObject
{
    private readonly List<FileEntryItem> _all = [];
    private readonly List<FileEntryItem> _selected = [];
    private readonly List<string> _backStack = [];
    private readonly List<string> _forwardStack = [];
    private readonly List<FileEntryItem> _recursiveResults = [];
    private readonly FileBookmarkStore _bookmarks;
    private readonly string? _hostId;
    private CancellationTokenSource? _searchCts;
    private bool _showingRecursive;
    private bool _syncingSelection;

    public FileBrowserViewModel(IFileBackend backend, string? initialPath = null, FileBookmarkStore? bookmarkStore = null, string? hostId = null)
    {
        Backend = backend;
        _bookmarks = bookmarkStore ?? new FileBookmarkStore();
        _hostId = hostId;
        CurrentPath = backend.Normalize(initialPath ?? (backend.IsRemote ? "." : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        PathInput = CurrentPath;
        RebuildBreadcrumbs();
        RefreshPlaces();
        RebuildTreeRoots();
    }

    public IFileBackend Backend { get; }
    public bool IsRemote => Backend.IsRemote;
    public string Title => Backend.IsRemote ? "远程" : "本地";
    /// <summary>Text editor load limit in bytes applied to files opened from this browser (0 = unlimited).</summary>
    public long EditorMaxFileBytes { get; set; } = FileEditorViewModel.DefaultMaxBytes;
    public ObservableCollection<FileEntryItem> FilteredEntries { get; } = [];
    public ObservableCollection<FilePlaceItem> Places { get; } = [];
    public ObservableCollection<FileBreadcrumb> Breadcrumbs { get; } = [];
    public ObservableCollection<FileTreeNodeViewModel> TreeRoots { get; } = [];
    /// <summary>Optional hook used by the file panel to move the paired pane after a bookmark opens.</summary>
    public Func<FileBookmark, Task>? CounterpartNavigation { get; set; }

    [ObservableProperty] private string _currentPath;
    [ObservableProperty] private string _pathInput;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _showHidden;
    [ObservableProperty] private FileSortMode _sortMode = FileSortMode.Name;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private TransferConflictPolicy _pasteConflictPolicy = TransferConflictPolicy.KeepBoth;
    [ObservableProperty] private FileEntryItem? _selectedEntry;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _searchStatus = string.Empty;
    [ObservableProperty] private FilePlaceItem? _selectedPlace;
    [ObservableProperty] private bool _showBreadcrumb;
    [ObservableProperty] private bool _isTreeVisible;
    [ObservableProperty] private string _errorDetail = string.Empty;

    public string BreadcrumbToggleLabel => ShowBreadcrumb ? "路径" : "面包屑";
    public string TreeToggleLabel => IsTreeVisible ? "隐藏树" : "目录树";
    public bool HasErrorDetail => !string.IsNullOrWhiteSpace(ErrorDetail);
    partial void OnShowBreadcrumbChanged(bool value) => OnPropertyChanged(nameof(BreadcrumbToggleLabel));
    partial void OnIsTreeVisibleChanged(bool value) => OnPropertyChanged(nameof(TreeToggleLabel));
    partial void OnErrorDetailChanged(string value) => OnPropertyChanged(nameof(HasErrorDetail));

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;
    public bool IsShowingSearchResults => _showingRecursive;
    public bool HasSearchStatus => !string.IsNullOrEmpty(SearchStatus);
    partial void OnSearchStatusChanged(string value) => OnPropertyChanged(nameof(HasSearchStatus));
    public bool HasEntries => FilteredEntries.Count > 0;
    public IReadOnlyList<FileEntryItem> SelectedItems => _selected;
    public int SelectedCount => _selected.Count;
    public bool HasSelection => _selected.Count > 0;
    public string SelectionText => SelectedCount > 1 ? $"已选 {SelectedCount} 项" : string.Empty;
    public string EmptyText => _all.Count == 0 ? "目录为空" : "没有匹配的条目";
    public string SortLabel => SortMode switch
    {
        FileSortMode.Size => "排序：大小",
        FileSortMode.Modified => "排序：时间",
        _ => "排序：名称",
    };
    public string SortDirectionLabel => SortDescending ? "↓" : "↑";

    partial void OnSortModeChanged(FileSortMode value)
    {
        OnPropertyChanged(nameof(SortLabel));
        ApplyEntries(_all.Select(item => item.Entry).ToList());
    }

    partial void OnSortDescendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SortDirectionLabel));
        ApplyEntries(_all.Select(item => item.Entry).ToList());
    }

    [RelayCommand]
    private void CycleSort()
    {
        SortMode = SortMode switch
        {
            FileSortMode.Name => FileSortMode.Size,
            FileSortMode.Size => FileSortMode.Modified,
            _ => FileSortMode.Name,
        };
    }

    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;
    public event Action? SelectionChanged;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnSelectedEntryChanged(FileEntryItem? value)
    {
        if (_syncingSelection) return;
        if (value is null)
        {
            if (_selected.Count > 0) SetSelectedEntries([]);
            return;
        }
        if (_selected.Count == 1 && ReferenceEquals(_selected[0], value)) return;
        SetSelectedEntries([value]);
    }

    public void SetSelectedEntries(IEnumerable<FileEntryItem> items)
    {
        _selected.Clear();
        foreach (var item in items.Distinct())
        {
            if (FilteredEntries.Contains(item)) _selected.Add(item);
        }
        _syncingSelection = true;
        try
        {
            SelectedEntry = _selected.LastOrDefault();
        }
        finally { _syncingSelection = false; }
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        SelectionChanged?.Invoke();
    }

    [RelayCommand]
    private void SelectAll() => SetSelectedEntries(FilteredEntries);

    public IReadOnlyList<FileEntryItem> GetSelectedEntries()
    {
        if (_selected.Count > 0) return _selected.ToList();
        return SelectedEntry is { } single ? [single] : [];
    }

    private IReadOnlyList<FileEntryItem> EffectiveSelection() => GetSelectedEntries();
    partial void OnSearchQueryChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) && _showingRecursive)
        {
            _showingRecursive = false;
            _recursiveResults.Clear();
            SearchStatus = string.Empty;
            _ = RefreshCoreAsync();
            return;
        }
        ApplyFilter();
    }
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

    public async Task NavigateAsync(string path) => await NavigateCoreAsync(path, recordHistory: true);

    private async Task NavigateCoreAsync(string path, bool recordHistory)
    {
        var normalized = Backend.Normalize(path);
        var entries = await ListSafeAsync(normalized);
        if (entries is null) return;
        CancelSearch();
        if (recordHistory && !string.Equals(normalized, CurrentPath, StringComparison.Ordinal))
        {
            _backStack.Add(CurrentPath);
            if (_backStack.Count > 100) _backStack.RemoveAt(0);
            _forwardStack.Clear();
        }
        CurrentPath = normalized;
        PathInput = normalized;
        StatusMessage = string.Empty;
        ApplyEntries(entries);
        RebuildBreadcrumbs();
        RefreshPlaces();
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    [RelayCommand]
    private void ToggleBreadcrumb() => ShowBreadcrumb = !ShowBreadcrumb;

    [RelayCommand]
    private void ToggleTree() => IsTreeVisible = !IsTreeVisible;

    [RelayCommand]
    private void RefreshTree() => RebuildTreeRoots();

    public async Task NavigateBreadcrumbAsync(FileBreadcrumb segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        await NavigateAsync(segment.Path);
    }

    public async Task NavigateToTreeNodeAsync(FileTreeNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.IsPlaceholder) return;
        await NavigateAsync(node.FullPath);
    }

    private void RebuildTreeRoots()
    {
        TreeRoots.Clear();
        if (IsRemote)
        {
            TreeRoots.Add(new FileTreeNodeViewModel(this, "~ (家目录)", "."));
            TreeRoots.Add(new FileTreeNodeViewModel(this, "/ (根目录)", "/"));
            return;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = string.IsNullOrWhiteSpace(CurrentPath) ? null : Path.GetPathRoot(CurrentPath);
        if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
            TreeRoots.Add(new FileTreeNodeViewModel(this, "主目录 (~)", Backend.Normalize(home)));
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root) &&
            (string.IsNullOrWhiteSpace(home) || !string.Equals(Backend.Normalize(root), Backend.Normalize(home), StringComparison.Ordinal)))
            TreeRoots.Add(new FileTreeNodeViewModel(this, "根目录 (" + root + ")", Backend.Normalize(root)));
    }

    public void RefreshPlaces()
    {
        var previousBookmarkId = SelectedPlace?.BookmarkId;
        Places.Clear();
        foreach (var place in BuiltInPlaces()) Places.Add(place);
        foreach (var bookmark in _bookmarks.List())
        {
            var path = IsRemote ? bookmark.RemotePath : bookmark.LocalPath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (IsRemote && !string.IsNullOrWhiteSpace(bookmark.HostId) &&
                !string.IsNullOrWhiteSpace(_hostId) &&
                !string.Equals(bookmark.HostId, _hostId, StringComparison.Ordinal)) continue;
            Places.Add(new FilePlaceItem(bookmark.Name, path, true, bookmark.Id, bookmark));
        }
        SelectedPlace =
            (previousBookmarkId is null ? null : Places.FirstOrDefault(place => place.BookmarkId == previousBookmarkId))
            ?? Places.FirstOrDefault(place => string.Equals(place.Path, CurrentPath, StringComparison.Ordinal));
    }

    private IEnumerable<FilePlaceItem> BuiltInPlaces()
    {
        if (IsRemote)
        {
            yield return new FilePlaceItem("家目录 (~)", ".", false);
            yield return new FilePlaceItem("根目录 (/)", "/", false);
            yield break;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var places = new List<FilePlaceItem>();
        void AddLocal(string label, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                places.Add(new FilePlaceItem(label, Backend.Normalize(path), false));
        }
        AddLocal("主目录", home);
        AddLocal("桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddLocal("下载", string.IsNullOrWhiteSpace(home) ? string.Empty : Path.Combine(home, "Downloads"));
        AddLocal("文档", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddLocal("图片", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddLocal("音乐", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        AddLocal("视频", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        var root = string.IsNullOrWhiteSpace(home) ? string.Empty : Path.GetPathRoot(home) ?? string.Empty;
        AddLocal(string.IsNullOrEmpty(root) ? "根目录" : "根目录 (" + root + ")", root);
        foreach (var place in places) yield return place;
    }

    [RelayCommand]
    private async Task GoToSelectedPlaceAsync()
    {
        if (SelectedPlace is not { } place)
        {
            SetError("请选择一个位置或书签。");
            return;
        }
        var target = Backend.Normalize(place.Path);
        await NavigateAsync(target);
        if (HasError) return;
        if (!string.Equals(CurrentPath, target, StringComparison.Ordinal))
        {
            SetError("无法前往位置：" + place.Name);
            return;
        }
        if (place.Bookmark is not null && CounterpartNavigation is not null)
        {
            try
            {
                await CounterpartNavigation(place.Bookmark);
            }
            catch (Exception ex)
            {
                SetError("切换配对位置失败：" + ex.Message, ex);
                return;
            }
        }
        ClearError();
        StatusMessage = "已前往位置：" + place.Name;
    }

    public void AddCurrentBookmark(string name)
    {
        try
        {
            var bookmark = _bookmarks.Add(new FileBookmark
            {
                Name = name,
                LocalPath = IsRemote ? null : CurrentPath,
                RemotePath = IsRemote ? CurrentPath : null,
                HostId = IsRemote ? _hostId : null,
            });
            ClearError();
            RefreshPlaces();
            SelectedPlace = Places.FirstOrDefault(place => place.BookmarkId == bookmark.Id) ?? SelectedPlace;
            StatusMessage = "已收藏位置：" + bookmark.Name;
        }
        catch (Exception ex)
        {
            SetError("收藏位置失败：" + ex.Message, ex, CurrentPath);
        }
    }

    [RelayCommand]
    private void RemoveSelectedBookmark()
    {
        if (SelectedPlace is not { IsBookmark: true, BookmarkId: { } id })
        {
            SetError("请选择一个已收藏的位置。");
            return;
        }
        if (_bookmarks.Remove(id))
        {
            ClearError();
            StatusMessage = "已移除收藏位置。";
            RefreshPlaces();
        }
    }

    private void RebuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        var path = CurrentPath;
        if (string.IsNullOrEmpty(path)) return;
        if (IsRemote)
        {
            if (path == ".")
            {
                Breadcrumbs.Add(new FileBreadcrumb("~", "."));
                return;
            }
            if (path == "/")
            {
                Breadcrumbs.Add(new FileBreadcrumb("/", "/"));
                return;
            }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (!path.StartsWith('/'))
            {
                Breadcrumbs.Add(new FileBreadcrumb("~", "."));
                var relative = string.Empty;
                foreach (var part in parts)
                {
                    relative = relative.Length == 0 ? part : relative + "/" + part;
                    Breadcrumbs.Add(new FileBreadcrumb(part, relative));
                }
                return;
            }
            Breadcrumbs.Add(new FileBreadcrumb("/", "/"));
            var absolute = string.Empty;
            foreach (var part in parts)
            {
                absolute += "/" + part;
                Breadcrumbs.Add(new FileBreadcrumb(part, absolute));
            }
            return;
        }
        var root = Path.GetPathRoot(path) ?? string.Empty;
        if (root.Length == 0)
        {
            Breadcrumbs.Add(new FileBreadcrumb(path, path));
            return;
        }
        Breadcrumbs.Add(new FileBreadcrumb(root, root));
        var rest = path[root.Length..];
        var local = root;
        foreach (var part in rest.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            local = Path.Combine(local, part);
            Breadcrumbs.Add(new FileBreadcrumb(part, local));
        }
    }

    [RelayCommand]
    private async Task GoBackAsync()
    {
        if (_backStack.Count == 0) return;
        var target = _backStack[^1];
        var before = CurrentPath;
        await NavigateCoreAsync(target, recordHistory: false);
        if (!string.Equals(CurrentPath, target, StringComparison.Ordinal)) return;
        _backStack.RemoveAt(_backStack.Count - 1);
        _forwardStack.Add(before);
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    [RelayCommand]
    private async Task GoForwardAsync()
    {
        if (_forwardStack.Count == 0) return;
        var target = _forwardStack[^1];
        var before = CurrentPath;
        await NavigateCoreAsync(target, recordHistory: false);
        if (!string.Equals(CurrentPath, target, StringComparison.Ordinal)) return;
        _forwardStack.RemoveAt(_forwardStack.Count - 1);
        _backStack.Add(before);
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    private void CancelSearch()
    {
        try { _searchCts?.Cancel(); } catch (Exception) { }
        _searchCts?.Dispose();
        _searchCts = null;
        _showingRecursive = false;
        _recursiveResults.Clear();
        IsSearching = false;
        SearchStatus = string.Empty;
    }

    [RelayCommand]
    private async Task SearchSubfoldersAsync()
    {
        var query = SearchQuery.Trim();
        if (query.Length == 0)
        {
            SearchStatus = "请输入要搜索的文件名关键词，再搜索子文件夹。";
            return;
        }
        CancelSearch();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        IsSearching = true;
        SearchStatus = $"正在搜索子文件夹：{query}…";
        try
        {
            var result = await FileSearchService.SearchAsync(Backend, CurrentPath, query, ShowHidden, cts.Token);
            if (!ReferenceEquals(_searchCts, cts)) return;
            _recursiveResults.Clear();
            foreach (var entry in result.Matches)
            {
                var parent = Backend.Parent(entry.FullPath);
                _recursiveResults.Add(new FileEntryItem(entry, parent));
            }
            _showingRecursive = true;
            SearchStatus = $"子文件夹搜索：找到 {result.Matches.Count} 项，扫描 {result.Scanned} 项 / {result.Directories} 个目录" +
                (result.Truncated ? "（已达上限，结果可能不完整）" : string.Empty) +
                (result.Errors.Count > 0 ? $" · {result.Errors.Count} 个目录无法读取" : string.Empty);
            ApplyFilter();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SearchStatus = "搜索失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) { IsSearching = false; _searchCts = null; }
            cts.Dispose();
        }
    }

    public async Task OpenSelectedResultAsync()
    {
        if (SelectedEntry is not { } item) return;
        if (item.IsDirectory)
        {
            await NavigateAsync(item.Entry.FullPath);
            return;
        }
        var parent = Backend.Parent(item.Entry.FullPath);
        var name = item.Name;
        await NavigateAsync(parent);
        var match = FilteredEntries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.Ordinal));
        if (match is not null)
        {
            SetSelectedEntries([match]);
            StatusMessage = "已定位搜索结果：" + item.Entry.FullPath;
        }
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
            ClearError();
            return await Backend.ListAsync(path);
        }
        catch (Exception ex)
        {
            SetError("读取目录失败：" + ex.Message, ex, path);
            return null;
        }
    }

    private void ApplyEntries(IReadOnlyList<FileEntry> entries)
    {
        _all.Clear();
        var candidates = entries
            .Where(entry => entry.Kind != FileEntryKind.Directory || entry.Name is not ("." or ".."))
            .ToList();
        IOrderedEnumerable<FileEntry> Order(IEnumerable<FileEntry> source, bool descending)
        {
            return SortMode switch
            {
                FileSortMode.Size => descending
                    ? source.OrderByDescending(entry => entry.Size).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    : source.OrderBy(entry => entry.Size).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
                FileSortMode.Modified => descending
                    ? source.OrderByDescending(entry => entry.Modified ?? DateTimeOffset.MinValue).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    : source.OrderBy(entry => entry.Modified ?? DateTimeOffset.MinValue).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
                _ => descending
                    ? source.OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    : source.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            };
        }
        var ordered = Order(candidates.Where(e => e.Kind == FileEntryKind.Directory), SortDescending)
            .Concat(Order(candidates.Where(e => e.Kind != FileEntryKind.Directory), SortDescending))
            .Select(entry => new FileEntryItem(entry));
        _all.AddRange(ordered);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        FilteredEntries.Clear();
        var source = _showingRecursive ? _recursiveResults : _all;
        foreach (var item in source)
        {
            if (!ShowHidden && item.Name.StartsWith('.')) continue;
            if (query.Length > 0 &&
                !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Permissions.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            FilteredEntries.Add(item);
        }
        if (_selected.Any(item => !FilteredEntries.Contains(item)))
            SetSelectedEntries(_selected.Where(FilteredEntries.Contains));
        if (SelectedEntry is not null && !FilteredEntries.Contains(SelectedEntry))
            SelectedEntry = null;
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EmptyText));
    }

    public async Task CreateDirectoryAsync(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        string? target = null;
        try
        {
            FileNameValidator.Validate(trimmed, "目录名");
            ClearError();
            target = Backend.Combine(CurrentPath, trimmed);
            await Backend.CreateDirectoryAsync(target);
            StatusMessage = $"已新建目录：{trimmed}";
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            SetError("新建目录失败：" + ex.Message, ex, target ?? CurrentPath);
        }
    }

    public async Task CreateFileAsync(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        string? target = null;
        try
        {
            FileNameValidator.Validate(trimmed, "文件名");
            ClearError();
            target = Backend.Combine(CurrentPath, trimmed);
            if (await Backend.ExistsAsync(target))
            {
                SetError("目标已存在：" + trimmed);
                return;
            }
            await Backend.CreateFileAsync(target);
            StatusMessage = $"已新建文件：{trimmed}";
            await RefreshCoreAsync();
            var created = FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, trimmed, StringComparison.Ordinal));
            if (created is not null) SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            SetError("新建文件失败：" + ex.Message, ex, target ?? CurrentPath);
        }
    }

    public async Task CreateArchiveAsync(string archiveName)
    {
        var items = EffectiveSelection();
        if (items.Count == 0)
        {
            SetError("请先选择要压缩的文件或目录。");
            return;
        }
        var name = (archiveName ?? string.Empty).Trim();
        if (!FileArchiveSupport.TryDetectFormat(name, out var format))
        {
            SetError("压缩包名称需以 .tar.gz/.tgz 或 .zip 结尾。");
            return;
        }
        try
        {
            FileArchiveSupport.ValidateEntryName(name, "压缩包名称");
            ClearError();
            var target = Backend.Combine(CurrentPath, name);
            if (await Backend.ExistsAsync(target))
            {
                SetError("目标已存在：" + name);
                return;
            }
            StatusMessage = "正在压缩…";
            await Backend.CreateArchiveAsync(target, items.Select(item => item.Entry).ToList(), format);
            StatusMessage = $"已创建压缩包：{name}";
            await RefreshCoreAsync();
            var created = FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
            if (created is not null) SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            StatusMessage = string.Empty;
            SetError(ex.Message.StartsWith("压缩失败", StringComparison.Ordinal) ? ex.Message : "压缩失败：" + ex.Message, ex);
        }
    }

    public async Task ExtractSelectedArchiveAsync(string? folderName = null)
    {
        var items = EffectiveSelection();
        if (items.Count != 1 || items[0].IsDirectory)
        {
            SetError("请选择一个压缩包文件再解压。");
            return;
        }
        var archive = items[0];
        if (!FileArchiveSupport.TryDetectFormat(archive.Name, out var format))
        {
            SetError("仅支持解压 .tar.gz/.tgz/.zip 压缩包。");
            return;
        }
        var destinationName = string.IsNullOrWhiteSpace(folderName)
            ? FileArchiveSupport.SuggestFolderName(archive.Name)
            : folderName.Trim();
        try
        {
            FileArchiveSupport.ValidateEntryName(destinationName, "解压目标目录名称");
            ClearError();
            var destination = Backend.Combine(CurrentPath, destinationName);
            if (await Backend.ExistsAsync(destination))
            {
                SetError("目标目录已存在：" + destinationName);
                return;
            }
            StatusMessage = "正在解压…";
            await Backend.ExtractArchiveAsync(archive.Entry.FullPath, destination, format);
            StatusMessage = $"已解压到：{destinationName}";
            await RefreshCoreAsync();
            var created = FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, destinationName, StringComparison.Ordinal));
            if (created is not null) SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            StatusMessage = string.Empty;
            SetError(ex.Message.StartsWith("解压失败", StringComparison.Ordinal) ? ex.Message : "解压失败：" + ex.Message, ex);
        }
    }

    [ObservableProperty] private bool _hasRenameConflict;

    public async Task<bool> RenameSelectedAsync(string newName, bool overwrite = false)
    {
        if (SelectedEntry is not { } item || string.IsNullOrWhiteSpace(newName)) return false;
        var trimmed = newName.Trim();
        HasRenameConflict = false;
        if (string.Equals(trimmed, item.Name, StringComparison.Ordinal))
        {
            ClearError();
            StatusMessage = "名称未变，未执行重命名。";
            return false;
        }
        try
        {
            FileNameValidator.Validate(trimmed, "名称");
            ClearError();
            var target = Backend.Combine(Backend.Parent(item.Entry.FullPath), trimmed);
            if (!overwrite && await Backend.ExistsAsync(target))
            {
                HasRenameConflict = true;
                ErrorMessage = $"重命名冲突：目标「{trimmed}」已存在。";
                StatusMessage = string.Empty;
                return false;
            }
            await Backend.RenameAsync(item.Entry.FullPath, trimmed, overwrite);
            HasRenameConflict = false;
            StatusMessage = $"已重命名：{item.Name} → {trimmed}";
            await RefreshCoreAsync();
            return true;
        }
        catch (Exception ex)
        {
            HasRenameConflict = false;
            SetError("重命名失败：" + ex.Message, ex, item.Entry.FullPath);
            return false;
        }
    }

    public void CancelRenameConflict()
    {
        HasRenameConflict = false;
        ClearError();
        StatusMessage = "已取消重命名。";
    }

    public bool CanRevealInFileManager => !Backend.IsRemote;

    public async Task<bool> RevealInFileManagerAsync(string? path = null)
    {
        if (Backend.IsRemote)
        {
            ClearError();
            ErrorMessage = "仅本地文件支持在系统文件管理器中显示。";
            StatusMessage = string.Empty;
            return false;
        }
        var target = path ?? SelectedEntry?.Entry.FullPath ?? CurrentPath;
        try
        {
            ClearError();
            await FileManagerService.LaunchRevealAsync(target);
            StatusMessage = path is null && SelectedEntry is not null
                ? $"已在系统文件管理器中显示：{SelectedEntry.Name}"
                : $"已打开系统文件管理器：{target}";
            return true;
        }
        catch (Exception ex)
        {
            SetError("打开系统文件管理器失败：" + ex.Message, ex, target);
            return false;
        }
    }

    [RelayCommand]
    private async Task RevealInFileManager() => await RevealInFileManagerAsync();

    public async Task ChangePermissionsAsync(string mode)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        try
        {
            UnixPermissionParser.ParseMode(mode);
            ClearError();
            foreach (var item in items)
                await Backend.SetPermissionsAsync(item.Entry.FullPath, mode);
            StatusMessage = $"已修改 {items.Count} 项权限为 {mode}";
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            SetError("修改权限失败：" + ex.Message, ex, items.Count == 1 ? items[0].Entry.FullPath : null);
        }
    }

    public async Task ChangeOwnerAsync(string owner)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        try
        {
            UnixPermissionParser.ParseOwner(owner);
            ClearError();
            foreach (var item in items)
                await Backend.SetOwnerAsync(item.Entry.FullPath, owner);
            StatusMessage = $"已修改 {items.Count} 项属主为 {owner}";
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            SetError("修改属主失败：" + ex.Message, ex, items.Count == 1 ? items[0].Entry.FullPath : null);
        }
    }

    public async Task DeleteSelectedAsync(bool force = false)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        if (force)
        {
            await DeleteSelectedForceAsync(items);
            return;
        }
        FileEntryItem? current = null;
        try
        {
            ClearError();
            foreach (var item in items)
            {
                current = item;
                await Backend.DeleteAsync(item.Entry);
            }
            StatusMessage = items.Count == 1 ? $"已删除：{items[0].Name}" : $"已删除 {items.Count} 项";
            SetSelectedEntries([]);
            await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            SetError("删除失败：" + ex.Message, ex, current?.Entry.FullPath);
        }
    }

    private async Task DeleteSelectedForceAsync(IReadOnlyList<FileEntryItem> items)
    {
        ClearError();
        var deleted = 0;
        var alreadyGone = 0;
        var failures = new List<(FileEntryItem Item, string Reason)>();
        foreach (var item in items)
        {
            try
            {
                await Backend.DeleteAsync(item.Entry);
                deleted++;
            }
            catch (Exception ex)
            {
                if (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    alreadyGone++;
                    continue;
                }
                bool exists;
                try { exists = await Backend.ExistsAsync(item.Entry.FullPath); }
                catch (Exception) { exists = true; }
                if (!exists)
                {
                    alreadyGone++;
                    continue;
                }
                failures.Add((item, ex.Message));
            }
        }
        var parts = new List<string> { $"已删除 {deleted} 项" };
        if (alreadyGone > 0) parts.Add($"忽略 {alreadyGone} 项已不存在");
        if (failures.Count > 0) parts.Add($"{failures.Count} 项失败");
        StatusMessage = "强制删除完成：" + string.Join("，", parts) + "。";
        SetSelectedEntries([]);
        await RefreshCoreAsync();
        if (failures.Count > 0)
        {
            var failedPaths = failures.Select(failure => failure.Item.Entry.FullPath).ToHashSet(StringComparer.Ordinal);
            var remaining = FilteredEntries.Where(entry => failedPaths.Contains(entry.Entry.FullPath)).ToList();
            if (remaining.Count > 0) SetSelectedEntries(remaining);
            ErrorMessage = $"强制删除：{failures.Count} 项未能删除（其余已继续处理）。";
            ErrorDetail = string.Join(Environment.NewLine, failures.Select(failure =>
                $"目标：{failure.Item.Entry.FullPath}{Environment.NewLine}原因：{failure.Reason}"));
        }
    }

    [RelayCommand]
    private void CopySelection() => CopySelected(cut: false);

    [RelayCommand]
    private void CutSelection() => CopySelected(cut: true);

    public void CopySelected(bool cut)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        FileClipboard.Current.Set(Backend, items.Select(item => item.Entry), cut);
        StatusMessage = cut ? $"已剪切 {items.Count} 项" : $"已复制 {items.Count} 项";
    }

    [RelayCommand]
    private async Task PasteAsync() => await PasteIntoDirectoryAsync(CurrentPath);

    public async Task PasteIntoDirectoryAsync(string targetDirectory)
    {
        var (sourceBackend, sourceEntries, cut) = FileClipboard.Current.Snapshot();
        if (sourceBackend is null || sourceEntries.Count == 0)
        {
            StatusMessage = "剪贴板没有可粘贴的文件。";
            return;
        }
        var targetDir = Backend.Normalize(targetDirectory);
        var copied = 0;
        var skipped = 0;
        var moved = new List<FileEntry>();
        try
        {
            ClearError();
            foreach (var entry in sourceEntries)
            {
                if (entry.Kind == FileEntryKind.Link)
                    throw new NotSupportedException($"出于安全考虑不支持复制或移动符号链接：{entry.Name}");
                var directTarget = Backend.Combine(targetDir, entry.Name);
                var exists = await Backend.ExistsAsync(directTarget);
                if (string.Equals(Backend.Normalize(entry.FullPath), directTarget, StringComparison.Ordinal))
                    continue;
                string destination;
                if (exists && PasteConflictPolicy == TransferConflictPolicy.Skip)
                {
                    skipped++;
                    continue;
                }
                if (exists && PasteConflictPolicy == TransferConflictPolicy.KeepBoth)
                    destination = await UniqueTargetPathAsync(targetDir, entry.Name, entry.Kind == FileEntryKind.Directory);
                else
                    destination = directTarget;
                await CopyEntryAsync(sourceBackend, entry, destination);
                copied++;
                if (cut) moved.Add(entry);
            }
            if (cut && moved.Count == sourceEntries.Count)
            {
                foreach (var entry in moved)
                {
                    if (ReferenceEquals(sourceBackend, Backend) &&
                        string.Equals(Backend.Normalize(Backend.Parent(entry.FullPath)), targetDir, StringComparison.Ordinal))
                        continue;
                    await sourceBackend.DeleteAsync(entry);
                }
                FileClipboard.Current.Clear();
            }
            var skipText = skipped > 0 ? $"，跳过 {skipped} 项" : string.Empty;
            StatusMessage = cut ? $"已移动 {copied} 项到 {targetDir}{skipText}" : $"已粘贴 {copied} 项到 {targetDir}{skipText}";
            if (string.Equals(CurrentPath, targetDir, StringComparison.Ordinal)) await RefreshCoreAsync();
        }
        catch (Exception ex)
        {
            SetError("粘贴失败：" + ex.Message, ex, targetDir);
            if (string.Equals(CurrentPath, targetDir, StringComparison.Ordinal)) await RefreshCoreAsync();
        }
    }

    private void ClearError()
    {
        ErrorMessage = string.Empty;
        ErrorDetail = string.Empty;
    }

    private void SetError(string message, Exception? ex = null, string? path = null)
    {
        ErrorMessage = message;
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) lines.Add("目标：" + path);
        if (ex is not null)
        {
            lines.Add(ex.GetType().Name + ": " + ex.Message);
            if (ex.InnerException is { } inner && !string.Equals(inner.Message, ex.Message, StringComparison.Ordinal))
                lines.Add("原因：" + inner.GetType().Name + ": " + inner.Message);
        }
        ErrorDetail = string.Join(Environment.NewLine, lines);
    }

    private async Task<string> UniqueTargetPathAsync(string directory, string name, bool directoryEntry)
    {
        var candidate = Backend.Combine(directory, name);
        if (!await Backend.ExistsAsync(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = directoryEntry ? string.Empty : Path.GetExtension(name);
        if (string.IsNullOrEmpty(stem)) stem = name;
        for (var i = 1; i < 1000; i++)
        {
            var next = Backend.Combine(directory, $"{stem} ({i}){extension}");
            if (!await Backend.ExistsAsync(next)) return next;
        }
        return Backend.Combine(directory, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    private async Task CopyEntryAsync(IFileBackend source, FileEntry entry, string destination)
    {
        if (entry.Kind == FileEntryKind.Link)
            throw new NotSupportedException($"出于安全考虑不支持复制或移动符号链接：{entry.Name}");
        if (entry.Kind == FileEntryKind.Directory)
        {
            await Backend.CreateDirectoryAsync(destination);
            await CopyDirectoryContentsAsync(source, entry.FullPath, destination);
        }
        else
        {
            await CopyFileToSelfAsync(source, entry.FullPath, destination);
        }
    }

    private async Task CopyDirectoryContentsAsync(IFileBackend source, string sourceDir, string targetDir)
    {
        IReadOnlyList<FileEntry> children;
        try { children = await source.ListAsync(sourceDir); }
        catch (Exception) { return; }
        foreach (var child in children)
        {
            var destination = await UniqueTargetPathAsync(targetDir, child.Name, child.Kind == FileEntryKind.Directory);
            if (child.Kind == FileEntryKind.Directory)
            {
                await Backend.CreateDirectoryAsync(destination);
                await CopyDirectoryContentsAsync(source, child.FullPath, destination);
            }
            else
            {
                await CopyFileToSelfAsync(source, child.FullPath, destination);
            }
        }
    }

    private async Task CopyFileToSelfAsync(IFileBackend source, string sourcePath, string destination)
    {
        if (source.IsRemote && Backend.IsRemote)
        {
            var temp = Path.Combine(Path.GetTempPath(), "attoy-copy-" + Guid.NewGuid().ToString("N"));
            try
            {
                await source.DownloadAsync(sourcePath, temp, null);
                await Backend.UploadAsync(temp, destination, null);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        }
        else if (source.IsRemote)
        {
            await source.DownloadAsync(sourcePath, destination, null);
        }
        else
        {
            await Backend.UploadAsync(sourcePath, destination, null);
        }
    }
}
