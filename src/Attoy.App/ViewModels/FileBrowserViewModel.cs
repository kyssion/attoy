using System.Collections.ObjectModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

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
    private readonly FileBrowserOperationCoordinator _operations;

    public FileBrowserViewModel(IFileBackend backend, string? initialPath = null, FileBookmarkStore? bookmarkStore = null, string? hostId = null)
    {
        Backend = backend;
        _operations = new FileBrowserOperationCoordinator(this);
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

    internal IReadOnlyList<FileEntryItem> EffectiveSelectionInternal() => GetSelectedEntries();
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
        foreach (var place in FileBrowserCatalogService.BuiltInPlaces(Backend)) Places.Add(place);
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
        foreach (var breadcrumb in FileBrowserCatalogService.BuildBreadcrumbs(CurrentPath, IsRemote))
            Breadcrumbs.Add(breadcrumb);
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

    internal async Task RefreshCoreAsyncInternal() => await RefreshCoreAsync();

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
        foreach (var entry in FileBrowserCatalogService.Organize(entries, SortMode, SortDescending))
            _all.Add(new FileEntryItem(entry));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        FilteredEntries.Clear();
        var source = _showingRecursive ? _recursiveResults : _all;
        foreach (var item in source)
        {
            if (!FileBrowserCatalogService.IsVisible(item, query, ShowHidden)) continue;
            FilteredEntries.Add(item);
        }
        if (_selected.Any(item => !FilteredEntries.Contains(item)))
            SetSelectedEntries(_selected.Where(FilteredEntries.Contains));
        if (SelectedEntry is not null && !FilteredEntries.Contains(SelectedEntry))
            SelectedEntry = null;
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EmptyText));
    }

    public Task CreateDirectoryAsync(string name) => _operations.CreateDirectoryAsync(name);

    public Task CreateFileAsync(string name) => _operations.CreateFileAsync(name);

    public Task CreateArchiveAsync(string archiveName) => _operations.CreateArchiveAsync(archiveName);

    public Task ExtractSelectedArchiveAsync(string? folderName = null) => _operations.ExtractSelectedArchiveAsync(folderName);

    [ObservableProperty] private bool _hasRenameConflict;

    public Task<bool> RenameSelectedAsync(string newName, bool overwrite = false) => _operations.RenameSelectedAsync(newName, overwrite);

    public void CancelRenameConflict() => _operations.CancelRenameConflict();

    public bool CanRevealInFileManager => !Backend.IsRemote;

    public Task<bool> RevealInFileManagerAsync(string? path = null) => _operations.RevealInFileManagerAsync(path);

    [RelayCommand]
    private Task RevealInFileManager() => RevealInFileManagerAsync();

    public Task ChangePermissionsAsync(string mode) => _operations.ChangePermissionsAsync(mode);

    public Task ChangeOwnerAsync(string owner) => _operations.ChangeOwnerAsync(owner);

    public Task DeleteSelectedAsync(bool force = false) => _operations.DeleteSelectedAsync(force);

    [RelayCommand]
    private void CopySelection() => CopySelected(cut: false);

    [RelayCommand]
    private void CutSelection() => CopySelected(cut: true);

    public void CopySelected(bool cut) => _operations.CopySelected(cut);

    [RelayCommand]
    private Task PasteAsync() => PasteIntoDirectoryAsync(CurrentPath);

    public Task PasteIntoDirectoryAsync(string targetDirectory) => _operations.PasteIntoDirectoryAsync(targetDirectory);

    internal void ClearErrorInternal() => ClearError();

    private void ClearError()
    {
        ErrorMessage = string.Empty;
        ErrorDetail = string.Empty;
    }

    internal void SetErrorInternal(string message, Exception? ex = null, string? path = null) => SetError(message, ex, path);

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

}
