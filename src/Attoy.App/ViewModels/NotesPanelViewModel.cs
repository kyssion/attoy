using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Notes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record NoteSortOption(string Value, string Label);

public sealed record NoteTagFilter(string Tag, int Count)
{
    public string Label => $"#{Tag} ({Count})";
}

public sealed partial class NoteListItem : ObservableObject
{
    public NoteListItem(Note note) => Note = note;

    public Note Note { get; }
    [ObservableProperty] private bool _isSelected;
    public string Id => Note.Id;
    public string Title => string.IsNullOrWhiteSpace(Note.Title) ? Localization.TCurrent("notes.untitled") : Note.Title;
    public string Summary
    {
        get
        {
            var single = (Note.Content ?? string.Empty).Replace("\r", string.Empty).Replace('\n', ' ');
            if (string.IsNullOrWhiteSpace(single)) return Localization.TCurrent("notes.empty_content");
            return single.Length > 80 ? single[..80] + "…" : single;
        }
    }
    public string Meta => (Note.IsPinned ? "📌 " : string.Empty) +
        (string.IsNullOrWhiteSpace(Note.UpdatedAt) ? Localization.TCurrent("notes.unsaved") : DateTimeOffset.TryParse(Note.UpdatedAt, out var time) ? time.ToLocalTime().ToString("MM-dd HH:mm") : Note.UpdatedAt) +
        (Note.Tags.Count == 0 ? string.Empty : " · " + string.Join(" ", Note.Tags.Select(tag => "#" + tag)));
}

public sealed partial class NoteFolderNode : ObservableObject
{
    public NoteFolderNode(NoteFolder folder, int depth, int noteCount)
    {
        Folder = folder;
        Depth = depth;
        NoteCount = noteCount;
    }
    public NoteFolder Folder { get; }
    public int Depth { get; }
    public int NoteCount { get; }
    public string Id => Folder.Id;
    public string Name => Folder.Name;
    public string ParentId => Folder.ParentId;
    public double Indent => Depth * 14;
    public string IndentLabel => new(' ', Math.Min(Depth, 8) * 2);
    public string CountLabel => NoteCount.ToString();
}

public sealed record NoteRevisionItem(NoteRevision Revision)
{
    public string Id => Revision.Id;
    public string Label => Localization.FormatCurrent("notes.revision_item_format", Revision.Revision, FormatTime(Revision.CreatedAt));
    public string Preview => string.IsNullOrWhiteSpace(Revision.Content) ? Localization.TCurrent("notes.empty_content")
        : Revision.Content.Replace("\r", string.Empty).Replace('\n', ' ').Length is var length && length > 60
            ? Revision.Content.Replace("\r", string.Empty).Replace('\n', ' ')[..60] + "…"
            : Revision.Content.Replace("\r", string.Empty).Replace('\n', ' ');
    private static string FormatTime(string value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed.ToLocalTime().ToString("MM-dd HH:mm:ss") : value;
}

public sealed partial class NoteHostOption : ObservableObject
{
    public NoteHostOption(Host host) => Host = host;
    public Host Host { get; }
    public string Id => Host.Id;
    public string Label => string.IsNullOrWhiteSpace(Host.Label) ? Host.Address : Host.Label;
    public string Detail => $"{Host.User}@{Host.Address}:{Host.Port}";
    [ObservableProperty] private bool _isLinked;
}

public sealed partial class NoteHostGroupOption : ObservableObject
{
    public NoteHostGroupOption(string group) => Group = group;
    public string Group { get; }
    [ObservableProperty] private bool _isLinked;
}

public sealed record InlineHostReferenceItem(NoteInlineHostReference Reference)
{
    public string Raw => Reference.Marker.Raw;
    public string Label => Reference.Resolved && Reference.Host is not null
        ? $"{Reference.Host.Label} ({Reference.Host.Address})"
        : Localization.FormatCurrent("notes.host.inline_unresolved_format", Reference.Marker.Host, Reference.Marker.Address);
    public bool IsResolved => Reference.Resolved;
}

public sealed partial class NotesPanelViewModel : PageViewModel
{
    private readonly NoteRepository _repository;
    private readonly NoteLocalStateStore _localState;
    private readonly NoteFileLinkService _fileLinks;
    private readonly NoteImageService _images;
    private readonly HostCatalog? _hosts;
    private bool _loading;
    private bool _suppressDraftRestore;
    private string? _editingId;
    private string? _loadedRevisionId;
    private string? _pendingFolderId;
    private string _savedTagsRaw = string.Empty;
    private int _findCursor;

    public NotesPanelViewModel(NoteRepository repository, HostCatalog? hosts = null, NoteFileLinkService? fileLinks = null,
        NoteImageService? images = null, string? dataDirectory = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _localState = new NoteLocalStateStore(repository.Store);
        _fileLinks = fileLinks ?? new NoteFileLinkService(repository, _localState);
        _images = images ?? new NoteImageService(dataDirectory);
        _hosts = hosts;
        Preview = new MarkdownPreviewViewModel("note.md", string.Empty, LoadPreviewImageAsync);
        SortOptions =
        [
            new NoteSortOption("updated", Localization.TCurrent("notes.sort.updated")),
            new NoteSortOption("created", Localization.TCurrent("notes.sort.created")),
            new NoteSortOption("title", Localization.TCurrent("notes.sort.title")),
            new NoteSortOption("custom", Localization.TCurrent("notes.sort.custom")),
        ];
        _selectedSort = SortOptions[0];
        BuildHostOptions();
        _loading = true;
        LoadLists();
        ApplyFilter();
        _loading = false;
        _suppressDraftRestore = true;
        TryRestoreNewDraft(showStatus: false);
        _suppressDraftRestore = false;
    }

    public override string Title => Localization.TCurrent("notes.title");
    public override string Subtitle => Localization.TCurrent("notes.subtitle");
    public ObservableCollection<NoteListItem> Notes { get; } = [];
    public ObservableCollection<NoteListItem> FilteredNotes { get; } = [];
    public ObservableCollection<NoteFolderNode> FolderNodes { get; } = [];
    public ObservableCollection<NoteTagFilter> TagFilters { get; } = [];
    public ObservableCollection<NoteRevisionItem> Revisions { get; } = [];
    public ObservableCollection<NoteHostOption> HostOptions { get; } = [];
    public ObservableCollection<NoteHostOption> FilteredHostOptions { get; } = [];
    public ObservableCollection<NoteHostGroupOption> HostGroupOptions { get; } = [];
    public ObservableCollection<InlineHostReferenceItem> InlineHostReferences { get; } = [];
    public IReadOnlyList<NoteSortOption> SortOptions { get; }
    public MarkdownPreviewViewModel Preview { get; }
    public NoteFileLinkService FileLinkService => _fileLinks;

    [ObservableProperty] private NoteListItem? _selectedNote;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _noteTitle = string.Empty;
    [ObservableProperty] private string _content = string.Empty;
    [ObservableProperty] private string _tagsText = string.Empty;
    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private NoteFolderNode? _selectedFolder;
    [ObservableProperty] private NoteSortOption _selectedSort = null!;
    [ObservableProperty] private string _tagFilter = string.Empty;
    [ObservableProperty] private string _newFolderName = string.Empty;
    [ObservableProperty] private string _renameFolderName = string.Empty;
    [ObservableProperty] private string _selectedTagLabel = string.Empty;
    [ObservableProperty] private NoteRevisionItem? _selectedRevision;
    [ObservableProperty] private bool _isPreviewVisible;
    [ObservableProperty] private bool _syntaxHighlightEnabled = true;
    [ObservableProperty] private string _findText = string.Empty;
    [ObservableProperty] private string _replaceText = string.Empty;
    [ObservableProperty] private bool _findCaseSensitive;
    [ObservableProperty] private int _selectionStart;
    [ObservableProperty] private int _selectionLength;
    [ObservableProperty] private string _localLinkPath = string.Empty;
    [ObservableProperty] private string _localLinkStatus = string.Empty;
    [ObservableProperty] private string _draftLabel = string.Empty;
    [ObservableProperty] private string _linkedHostsSummary = string.Empty;
    [ObservableProperty] private string _hostPickerQuery = string.Empty;

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasNotes => FilteredNotes.Count > 0;
    public string CountLabel => Localization.FormatCurrent("notes.count_format", FilteredNotes.Count, Notes.Count);
    public string DirtyLabel => IsDirty ? Localization.TCurrent("notes.dirty") : string.Empty;
    public string UntitledLabel => Localization.TCurrent("notes.untitled");
    public bool HasSelectedNotes => Notes.Any(note => note.IsSelected);
    public int SelectedCount => Notes.Count(note => note.IsSelected);
    public string SelectedCountLabel => Localization.FormatCurrent("notes.selected_count_format", SelectedCount);
    public bool HasFolderNodes => FolderNodes.Count > 0;
    public bool HasTagFilters => TagFilters.Count > 0;
    public bool HasRevisions => Revisions.Count > 0;
    public bool HasHostOptions => HostOptions.Count > 0;
    public bool HasFilteredHostOptions => FilteredHostOptions.Count > 0;
    public bool HasInlineHostReferences => InlineHostReferences.Count > 0;
    public bool HasLocalLink => !string.IsNullOrWhiteSpace(LocalLinkPath);
    public bool HasLocalLinkStatus => !string.IsNullOrWhiteSpace(LocalLinkStatus);
    public bool HasDraftLabel => !string.IsNullOrWhiteSpace(DraftLabel);
    public bool HasLinkedHostsSummary => !string.IsNullOrWhiteSpace(LinkedHostsSummary);
    public bool IsSyntaxHighlightActive => SyntaxHighlightEnabled;
    public bool HasFindQuery => !string.IsNullOrWhiteSpace(FindText);
    public string PreviewTitle => Preview.Title;

    public event Action? OpenIndependentWindowRequested;

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(DirtyLabel));
    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedSortChanged(NoteSortOption value)
    {
        if (value is not null) ApplyFilter();
    }
    partial void OnTagFilterChanged(string value) => ApplyFilter();
    partial void OnSelectedFolderChanged(NoteFolderNode? value)
    {
        if (_loading) return;
        ApplyFilter();
        OnPropertyChanged(nameof(SelectedFolderId));
    }
    partial void OnSyntaxHighlightEnabledChanged(bool value) => OnPropertyChanged(nameof(IsSyntaxHighlightActive));
    partial void OnLocalLinkPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasLocalLink));
        Preview.UpdateMarkdown(Content);
    }
    partial void OnLocalLinkStatusChanged(string value) => OnPropertyChanged(nameof(HasLocalLinkStatus));
    partial void OnDraftLabelChanged(string value) => OnPropertyChanged(nameof(HasDraftLabel));
    partial void OnLinkedHostsSummaryChanged(string value) => OnPropertyChanged(nameof(HasLinkedHostsSummary));
    partial void OnHostPickerQueryChanged(string value) => ApplyHostFilter();
    partial void OnFindTextChanged(string value)
    {
        _findCursor = 0;
        OnPropertyChanged(nameof(HasFindQuery));
    }
    partial void OnSelectionStartChanged(int value) { }
    partial void OnSelectionLengthChanged(int value) { }

    public string? SelectedFolderId => SelectedFolder?.Id;

    partial void OnNoteTitleChanged(string value) => MarkDirty();
    partial void OnContentChanged(string value)
    {
        Preview.UpdateMarkdown(value ?? string.Empty);
        UpdateInlineHostReferences();
        MarkDirty();
    }
    partial void OnTagsTextChanged(string value) => MarkDirty();
    partial void OnIsPinnedChanged(bool value) => MarkDirty();

    partial void OnSelectedNoteChanged(NoteListItem? value)
    {
        if (_loading || value is null) return;
        LoadNote(value.Note, restoreDraft: !_suppressDraftRestore);
    }

    private void BuildHostOptions()
    {
        HostOptions.Clear();
        HostGroupOptions.Clear();
        if (_hosts is not null)
        {
            foreach (var host in _hosts.List().OrderBy(host => host.Label, StringComparer.OrdinalIgnoreCase))
            {
                var option = new NoteHostOption(host);
                option.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(NoteHostOption.IsLinked)) { MarkDirty(); UpdateInlineHostReferences(); }
                };
                HostOptions.Add(option);
            }
            var groups = _hosts.List().Select(host => host.Group)
                .Where(group => !string.IsNullOrWhiteSpace(group))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(group => group, StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var option = new NoteHostGroupOption(group);
                option.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(NoteHostGroupOption.IsLinked)) { MarkDirty(); UpdateInlineHostReferences(); }
                };
                HostGroupOptions.Add(option);
            }
        }
        ApplyHostFilter();
        OnPropertyChanged(nameof(HasHostOptions));
    }

    private void ApplyHostFilter()
    {
        var query = (HostPickerQuery ?? string.Empty).Trim();
        FilteredHostOptions.Clear();
        foreach (var option in HostOptions)
        {
            if (query.Length == 0 ||
                option.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                option.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                option.Detail.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                option.Host.Address.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                option.Host.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                option.Host.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase)))
                FilteredHostOptions.Add(option);
        }
        OnPropertyChanged(nameof(HasFilteredHostOptions));
    }

    private void LoadLists()
    {
        Notes.Clear();
        foreach (var note in _repository.ListNotes())
        {
            var item = new NoteListItem(note);
            item.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(NoteListItem.IsSelected)) NotifySelectionChanged();
            };
            Notes.Add(item);
        }
        LoadFolders();
        LoadTagFilters();
        RebuildFolderLinksSummary();
    }

    private void LoadFolders()
    {
        var previousId = SelectedFolder?.Id;
        var folders = _repository.ListFolders();
        var notes = _repository.ListNotes();
        FolderNodes.Clear();
        var children = folders.GroupBy(folder => folder.ParentId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.Ordinal);
        void AddChildren(string parentId, int depth)
        {
            if (!children.TryGetValue(parentId, out var list)) return;
            foreach (var folder in list)
            {
                var subtree = CollectFolderIds(folder.Id, folders);
                var count = notes.Count(note => subtree.Contains(note.FolderId));
                FolderNodes.Add(new NoteFolderNode(folder, depth, count));
                if (depth < 16) AddChildren(folder.Id, depth + 1);
            }
        }
        AddChildren(string.Empty, 0);
        var current = previousId is null ? null : FolderNodes.FirstOrDefault(node => node.Id == previousId);
        _loading = true;
        SelectedFolder = current;
        _loading = false;
        OnPropertyChanged(nameof(HasFolderNodes));
        OnPropertyChanged(nameof(SelectedFolderId));
        if (current is not null) RenameFolderName = current.Name;
    }

    private static HashSet<string> CollectFolderIds(string rootId, IReadOnlyList<NoteFolder>? folders = null)
    {
        folders ??= [];
        var result = new HashSet<string>(StringComparer.Ordinal) { rootId };
        var queue = new Queue<string>();
        queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in folders.Where(folder => string.Equals(folder.ParentId, current, StringComparison.Ordinal)))
                if (result.Add(child.Id)) queue.Enqueue(child.Id);
        }
        return result;
    }

    private void LoadTagFilters()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var note in Notes)
            foreach (var tag in note.Note.Tags)
                counts[tag] = counts.TryGetValue(tag, out var count) ? count + 1 : 1;
        TagFilters.Clear();
        foreach (var pair in counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            TagFilters.Add(new NoteTagFilter(pair.Key, pair.Value));
        OnPropertyChanged(nameof(HasTagFilters));
    }

    private void MarkDirty()
    {
        if (_loading) return;
        if (!IsDirty) IsDirty = true;
        SaveDraftCore();
    }

    private void SaveDraftCore()
    {
        if (_loading) return;
        if (string.IsNullOrWhiteSpace(NoteTitle) && string.IsNullOrWhiteSpace(Content) && string.IsNullOrWhiteSpace(TagsText) && !IsPinned)
        {
            _localState.DeleteDraft(_editingId ?? NoteLocalStateStore.NewDraftId);
            DraftLabel = string.Empty;
            return;
        }
        var draft = new NoteDraft
        {
            NoteId = _editingId ?? NoteLocalStateStore.NewDraftId,
            Title = NoteTitle,
            Content = Content,
            FolderId = CurrentNoteFolderId(),
            Tags = ParseTags(TagsText),
            HostIds = GatherHostIds(null),
            HostGroups = GatherHostGroups(null),
            IsPinned = IsPinned,
        };
        _localState.SaveDraft(draft);
        DraftLabel = Localization.TCurrent("notes.draft_autosaved");
    }

    private static IReadOnlyList<string> ParseTags(string? text) =>
        (text ?? string.Empty)
            .Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private string CurrentNoteFolderId()
    {
        if (_pendingFolderId is not null) return _pendingFolderId;
        if (!string.IsNullOrEmpty(_editingId))
        {
            var existing = Notes.FirstOrDefault(item => item.Id == _editingId)?.Note;
            if (existing is not null) return existing.FolderId;
        }
        return SelectedFolder?.Id ?? string.Empty;
    }

    private IReadOnlyList<string> GatherHostIds(Note? existing)
    {
        var linked = HostOptions.Where(option => option.IsLinked).Select(option => option.Id).ToList();
        if (existing is not null)
        {
            foreach (var id in existing.HostIds)
                if (!HostOptions.Any(option => string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(option.Host.Label, id, StringComparison.OrdinalIgnoreCase)))
                    linked.Add(id);
        }
        return linked.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IReadOnlyList<string> GatherHostGroups(Note? existing)
    {
        var linked = HostGroupOptions.Where(option => option.IsLinked).Select(option => option.Group).ToList();
        if (existing is not null)
            foreach (var group in existing.HostGroups)
                if (!HostGroupOptions.Any(option => string.Equals(option.Group, group, StringComparison.OrdinalIgnoreCase)))
                    linked.Add(group);
        return linked.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void Reload()
    {
        _loading = true;
        LoadLists();
        ApplyFilter();
        _loading = false;
        RestoreSelectionAfterReload();
    }

    private void RestoreSelectionAfterReload()
    {
        var selectedId = _editingId;
        if (string.IsNullOrEmpty(selectedId)) return;
        var previous = Notes.FirstOrDefault(item => item.Id == selectedId);
        if (previous is null) return;
        _loading = true;
        SelectedNote = previous;
        _loading = false;
    }

    public void RefreshFromStore()
    {
        _loading = true;
        LoadLists();
        ApplyFilter();
        if (!string.IsNullOrEmpty(_editingId))
        {
            var previous = Notes.FirstOrDefault(item => item.Id == _editingId);
            if (previous is not null) SelectedNote = previous;
            else { SelectedNote = null; ClearEditor(); }
        }
        _loading = false;
    }

    private void ApplyFilter()
    {
        if (FilteredNotes is null) return;
        var query = (SearchQuery ?? string.Empty).Trim();
        var tag = (TagFilter ?? string.Empty).Trim().TrimStart('#');
        HashSet<string>? folderSet = null;
        if (SelectedFolder is not null)
            folderSet = CollectFolderIds(SelectedFolder.Id, _repository.ListFolders());
        IEnumerable<NoteListItem> items = Notes;
        if (folderSet is not null)
            items = items.Where(item => folderSet.Contains(item.Note.FolderId));
        if (tag.Length > 0)
            items = items.Where(item => item.Note.Tags.Any(value => string.Equals(value, tag, StringComparison.OrdinalIgnoreCase)));
        if (query.Length > 0)
            items = items.Where(item =>
                item.Note.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Note.Content.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Note.Tags.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                item.Note.HostIds.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                item.Note.HostGroups.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase)));
        items = SortItems(items);
        FilteredNotes.Clear();
        foreach (var item in items) FilteredNotes.Add(item);
        SelectedTagLabel = tag.Length == 0 ? string.Empty : "#" + tag;
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelectedNotes));
        OnPropertyChanged(nameof(SelectedCountLabel));
    }

    private IEnumerable<NoteListItem> SortItems(IEnumerable<NoteListItem> items)
    {
        var mode = SelectedSort?.Value ?? "updated";
        var ordered = mode switch
        {
            "title" => items.OrderByDescending(item => item.Note.IsPinned).ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase),
            "created" => items.OrderByDescending(item => item.Note.IsPinned).ThenByDescending(item => ParseTime(item.Note.CreatedAt)),
            "custom" => items.OrderBy(item => item.Note.IsPinned ? 0 : 1).ThenBy(item => item.Note.SortOrder <= 0 ? int.MaxValue : item.Note.SortOrder).ThenByDescending(item => ParseTime(item.Note.UpdatedAt)),
            _ => items.OrderByDescending(item => item.Note.IsPinned).ThenByDescending(item => ParseTime(item.Note.UpdatedAt)).ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase),
        };
        return ordered.ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static DateTimeOffset ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : DateTimeOffset.MinValue;

    private void LoadNote(Note note, bool restoreDraft)
    {
        _loading = true;
        _editingId = note.Id;
        _loadedRevisionId = note.RevisionId ?? string.Empty;
        _pendingFolderId = null;
        var draft = restoreDraft ? _localState.GetDraft(note.Id) : null;
        var draftDiffers = draft is not null && DraftDiffers(draft, note);
        _pendingFolderId = draftDiffers && !string.IsNullOrWhiteSpace(draft!.FolderId) ? draft.FolderId : null;
        NoteTitle = draftDiffers ? draft!.Title : note.Title;
        Content = draftDiffers ? draft!.Content : note.Content;
        TagsText = string.Join(", ", draftDiffers ? draft!.Tags : note.Tags);
        IsPinned = draftDiffers ? draft!.IsPinned : note.IsPinned;
        _loading = true;
        ApplyHostSelection(draftDiffers ? draft!.HostIds : note.HostIds, draftDiffers ? draft!.HostGroups : note.HostGroups);
        LoadRevisions();
        LoadLocalLinkState();
        UpdateInlineHostReferences();
        _loading = false;
        IsDirty = draftDiffers;
        DraftLabel = draftDiffers ? Localization.TCurrent("notes.draft_restored") : string.Empty;
        Preview.UpdateMarkdown(Content);
        StatusMessage = draftDiffers
            ? Localization.TCurrent("notes.draft_restored")
            : Localization.FormatCurrent("notes.opened_format", string.IsNullOrWhiteSpace(note.Title) ? Localization.TCurrent("notes.untitled") : note.Title);
        OnPropertyChanged(nameof(SelectedFolderId));
    }

    private static bool DraftDiffers(NoteDraft draft, Note note) =>
        !string.Equals(draft.Title, note.Title, StringComparison.Ordinal) ||
        !string.Equals(draft.Content, note.Content, StringComparison.Ordinal) ||
        !draft.Tags.SequenceEqual(note.Tags, StringComparer.Ordinal) ||
        !draft.HostIds.SequenceEqual(note.HostIds, StringComparer.Ordinal) ||
        !draft.HostGroups.SequenceEqual(note.HostGroups, StringComparer.Ordinal) ||
        draft.IsPinned != note.IsPinned ||
        (!string.IsNullOrEmpty(draft.FolderId) && !string.Equals(draft.FolderId, note.FolderId, StringComparison.Ordinal));

    private void ApplyHostSelection(IReadOnlyList<string> hostIds, IReadOnlyList<string> hostGroups)
    {
        foreach (var option in HostOptions)
            option.IsLinked = hostIds.Any(id => string.Equals(id, option.Id, StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(id, option.Host.Label, StringComparison.OrdinalIgnoreCase));
        foreach (var option in HostGroupOptions)
            option.IsLinked = hostGroups.Any(group => string.Equals(group, option.Group, StringComparison.OrdinalIgnoreCase));
    }

    private void LoadRevisions()
    {
        Revisions.Clear();
        if (!string.IsNullOrEmpty(_editingId))
            foreach (var revision in _repository.ListRevisions(_editingId))
                Revisions.Add(new NoteRevisionItem(revision));
        SelectedRevision = Revisions.FirstOrDefault();
        OnPropertyChanged(nameof(HasRevisions));
    }

    private void LoadLocalLinkState()
    {
        var link = _editingId is null ? null : _localState.GetLink(_editingId);
        LocalLinkPath = link?.Path ?? string.Empty;
        LocalLinkStatus = link is null ? string.Empty : Localization.FormatCurrent("notes.link.status_linked_format", link.Path);
    }

    private void UpdateInlineHostReferences()
    {
        InlineHostReferences.Clear();
        var hosts = _hosts?.List() ?? [];
        var refs = NoteHostLinkParser.Resolve(Content, hosts);
        foreach (var reference in refs) InlineHostReferences.Add(new InlineHostReferenceItem(reference));
        OnPropertyChanged(nameof(HasInlineHostReferences));
        var explicitHosts = HostOptions.Where(option => option.IsLinked).Select(option => option.Host).ToList();
        var groupHosts = _hosts?.List().Where(host => HostGroupOptions.Any(option => option.IsLinked && string.Equals(option.Group, host.Group, StringComparison.OrdinalIgnoreCase))) ?? [];
        var inlineHosts = refs.Where(refItem => refItem.Resolved && refItem.Host is not null).Select(refItem => refItem.Host!);
        var combined = explicitHosts.Concat(groupHosts).Concat(inlineHosts).GroupBy(host => host.Id, StringComparer.Ordinal)
            .Select(group => group.First()).OrderBy(host => host.Label, StringComparer.OrdinalIgnoreCase).ToList();
        LinkedHostsSummary = combined.Count == 0 ? string.Empty
            : Localization.FormatCurrent("notes.host.linked_summary_format", string.Join(", ", combined.Select(host => host.Label)));
    }

    private void RebuildFolderLinksSummary()
    {
        if (SelectedFolder is null) OnPropertyChanged(nameof(SelectedFolderId));
    }

    private void ClearEditor()
    {
        _loading = true;
        _editingId = null;
        _loadedRevisionId = null;
        _pendingFolderId = null;
        NoteTitle = string.Empty;
        Content = string.Empty;
        TagsText = string.Empty;
        IsPinned = false;
        SelectionStart = 0;
        SelectionLength = 0;
        Revisions.Clear();
        SelectedRevision = null;
        LocalLinkPath = string.Empty;
        LocalLinkStatus = string.Empty;
        DraftLabel = string.Empty;
        IsDirty = false;
        ApplyHostSelection([], []);
        UpdateInlineHostReferences();
        Preview.UpdateMarkdown(string.Empty);
        _loading = false;
        OnPropertyChanged(nameof(HasRevisions));
    }

    public void DiscardChanges()
    {
        var selected = SelectedNote?.Note;
        if (_editingId is not null)
        {
            _localState.DeleteDraft(_editingId);
            if (selected is null && !string.IsNullOrEmpty(_editingId)) selected = _repository.GetNote(_editingId);
        }
        if (selected is not null)
        {
            var previousSuppress = _suppressDraftRestore;
            _suppressDraftRestore = true;
            try { LoadNote(selected, restoreDraft: false); }
            finally { _suppressDraftRestore = previousSuppress; }
        }
        else
        {
            _localState.DeleteDraft(NoteLocalStateStore.NewDraftId);
            ClearEditor();
        }
        IsDirty = false;
        DraftLabel = string.Empty;
        StatusMessage = Localization.TCurrent("notes.discarded");
    }

    private void TryRestoreNewDraft(bool showStatus)
    {
        var draft = _localState.GetDraft(NoteLocalStateStore.NewDraftId);
        if (draft is null) return;
        _loading = true;
        _editingId = null;
        _loadedRevisionId = null;
        _pendingFolderId = string.IsNullOrWhiteSpace(draft.FolderId) ? null : draft.FolderId;
        SelectedNote = null;
        NoteTitle = draft.Title;
        Content = draft.Content;
        TagsText = string.Join(", ", draft.Tags);
        IsPinned = draft.IsPinned;
        ApplyHostSelection(draft.HostIds, draft.HostGroups);
        UpdateInlineHostReferences();
        _loading = false;
        IsDirty = true;
        DraftLabel = Localization.TCurrent("notes.draft_restored");
        if (showStatus) StatusMessage = Localization.TCurrent("notes.draft_restored");
    }

    [RelayCommand]
    private void NewNote()
    {
        _loading = true;
        SelectedNote = null;
        ClearEditor();
        _loading = false;
        if (_localState.GetDraft(NoteLocalStateStore.NewDraftId) is not null)
            TryRestoreNewDraft(showStatus: true);
        else
            StatusMessage = Localization.TCurrent("notes.draft_status");
    }

    [RelayCommand]
    private void Save() => SaveCore();

    public Note? SaveCore()
    {
        StatusMessage = string.Empty;
        var tags = ParseTags(TagsText);
        var existing = _editingId is null ? null : Notes.FirstOrDefault(item => item.Id == _editingId)?.Note ?? _repository.GetNote(_editingId);
        var note = new Note
        {
            Id = _editingId ?? string.Empty,
            Title = NoteTitle,
            Content = Content,
            FolderId = _pendingFolderId ?? (existing?.FolderId is { Length: > 0 } existingFolder ? existingFolder : CurrentNoteFolderId()),
            Tags = tags,
            HostIds = GatherHostIds(existing),
            HostGroups = GatherHostGroups(existing),
            IsPinned = IsPinned,
            SortOrder = existing?.SortOrder ?? 0,
            CreatedAt = existing?.CreatedAt ?? string.Empty,
            UpdatedAt = string.Empty,
        };
        var draftKey = _editingId ?? NoteLocalStateStore.NewDraftId;
        Note saved;
        try
        {
            saved = _editingId is null
                ? _repository.Save(note)
                : _repository.SaveChecked(note, _loadedRevisionId ?? existing?.RevisionId ?? string.Empty);
        }
        catch (NoteRevisionConflictException ex)
        {
            return ResolveSaveConflict(ex, existing, draftKey);
        }
        catch (NoteValidationException ex)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", string.Join("；", ex.Errors));
            return null;
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException or System.Text.Json.JsonException)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", ex.Message);
            return null;
        }
        try
        {
            _localState.DeleteDraft(draftKey);
            _localState.DeleteDraft(saved.Id);
            _editingId = saved.Id;
            _loadedRevisionId = saved.RevisionId;
            _pendingFolderId = null;
            _suppressDraftRestore = true;
            _loading = true;
            LoadLists();
            ApplyFilter();
            var savedItem = Notes.FirstOrDefault(item => item.Id == saved.Id);
            SelectedNote = savedItem;
            _loading = false;
            LoadNote(saved, restoreDraft: false);
            _suppressDraftRestore = false;
            IsDirty = false;
            DraftLabel = string.Empty;
            StatusMessage = Localization.FormatCurrent("notes.saved_format", string.IsNullOrWhiteSpace(saved.Title) ? Localization.TCurrent("notes.untitled") : saved.Title);
            if (_localState.GetLink(saved.Id) is not null) SyncLocalFile(silent: true);
            return saved;
        }
        catch (NoteValidationException ex)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", string.Join("；", ex.Errors));
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException or System.Text.Json.JsonException)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", ex.Message);
        }
        return null;
    }

    /// <summary>Keeps the remotely updated note intact, persists the local draft as a conflict copy and reloads the editor.</summary>
    private Note? ResolveSaveConflict(NoteRevisionConflictException conflict, Note? loadedExisting, string draftKey)
    {
        try
        {
            SaveDraftCore();
            var remote = conflict.Current;
            var titleBase = string.IsNullOrWhiteSpace(NoteTitle) ? Localization.TCurrent("notes.untitled") : NoteTitle.Trim();
            var copyTitle = titleBase + " " + Localization.TCurrent("i18n.notes.conflict_copy_suffix");
            if (copyTitle.Length > Note.MaxTitleLength) copyTitle = copyTitle[..Note.MaxTitleLength];
            var copy = _repository.Save(new Note
            {
                Title = copyTitle,
                Content = Content,
                FolderId = _pendingFolderId ?? (remote?.FolderId is { Length: > 0 } remoteFolder ? remoteFolder : CurrentNoteFolderId()),
                Tags = ParseTags(TagsText),
                HostIds = GatherHostIds(loadedExisting),
                HostGroups = GatherHostGroups(loadedExisting),
                IsPinned = IsPinned,
            });
            _localState.DeleteDraft(draftKey);
            _localState.DeleteDraft(_editingId ?? string.Empty);
            _suppressDraftRestore = true;
            _loading = true;
            LoadLists();
            ApplyFilter();
            var original = remote is null ? null : _repository.GetNote(remote.Id);
            var selectedItem = original is null
                ? Notes.FirstOrDefault(item => item.Id == copy.Id)
                : Notes.FirstOrDefault(item => item.Id == original.Id) ?? Notes.FirstOrDefault(item => item.Id == copy.Id);
            SelectedNote = selectedItem;
            _loading = false;
            if (original is not null) LoadNote(original, restoreDraft: false);
            else if (selectedItem is not null) LoadNote(selectedItem.Note, restoreDraft: false);
            _suppressDraftRestore = false;
            IsDirty = false;
            DraftLabel = string.Empty;
            StatusMessage = Localization.FormatCurrent("notes.save_conflict_format", copy.Title);
            return null;
        }
        catch (Exception ex) when (ex is NoteValidationException or Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException or System.Text.Json.JsonException)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", string.Join("；", (ex as NoteValidationException)?.Errors ?? [ex.Message]));
            return null;
        }
    }

    [RelayCommand]
    private void Delete() => DeleteCore();

    private bool DeleteCore()
    {
        if (_editingId is null || SelectedNote is null)
        {
            _localState.DeleteDraft(NoteLocalStateStore.NewDraftId);
            ClearEditor();
            StatusMessage = Localization.TCurrent("notes.empty_draft_cleared");
            return false;
        }
        try
        {
            var title = SelectedNote.Title;
            var id = _editingId;
            _repository.Delete(id);
            _localState.DeleteDraft(id);
            _localState.DeleteLink(id);
            _loading = true;
            SelectedNote = null;
            _editingId = null;
            LoadLists();
            ApplyFilter();
            ClearEditor();
            _loading = false;
            StatusMessage = Localization.FormatCurrent("notes.deleted_format", title);
            return true;
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException)
        {
            StatusMessage = Localization.FormatCurrent("notes.delete_failed_format", ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private void Refresh() => Reload();

    public void SelectNoteById(string id)
    {
        var item = Notes.FirstOrDefault(note => note.Id == id);
        if (item is null) return;
        SelectedNote = item;
    }

    [RelayCommand]
    private void SelectAllNotes() => SelectFolder(null);

    [RelayCommand]
    private void ToggleNoteSelection(NoteListItem? item)
    {
        if (item is null) return;
        var target = Notes.FirstOrDefault(note => string.Equals(note.Id, item.Id, StringComparison.Ordinal)) ?? item;
        target.IsSelected = !target.IsSelected;
        NotifySelectionChanged();
    }

    public void SetNoteSelection(NoteListItem item, bool selected)
    {
        var target = Notes.FirstOrDefault(note => string.Equals(note.Id, item.Id, StringComparison.Ordinal)) ?? item;
        target.IsSelected = selected;
        NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelectedNotes));
        OnPropertyChanged(nameof(SelectedCountLabel));
    }

    [RelayCommand]
    private void DeleteSelected() => DeleteSelectedCore();

    public int DeleteSelectedCore()
    {
        var ids = Notes.Where(item => item.IsSelected).Select(item => item.Id).ToList();
        if (ids.Count == 0)
        {
            StatusMessage = Localization.TCurrent("notes.batch.none_selected");
            return 0;
        }
        try
        {
            var deleted = _repository.DeleteMany(ids);
            foreach (var note in deleted)
            {
                _localState.DeleteDraft(note.Id);
                _localState.DeleteLink(note.Id);
            }
            if (_editingId is not null && ids.Contains(_editingId, StringComparer.Ordinal))
            {
                _editingId = null;
                SelectedNote = null;
                ClearEditor();
            }
            _loading = true;
            LoadLists();
            ApplyFilter();
            _loading = false;
            StatusMessage = Localization.FormatCurrent("notes.batch.deleted_format", deleted.Count);
            return deleted.Count;
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException)
        {
            StatusMessage = Localization.FormatCurrent("notes.delete_failed_format", ex.Message);
            return 0;
        }
    }

    // ---- Folders ----

    public NoteFolder? NewFolder(string? name, string? parentId = null)
    {
        try
        {
            var folder = _repository.SaveFolder(new NoteFolder { Name = name ?? NewFolderName, ParentId = parentId ?? string.Empty });
            NewFolderName = string.Empty;
            _loading = true;
            LoadLists();
            ApplyFilter();
            _loading = false;
            StatusMessage = Localization.FormatCurrent("notes.folder.created_format", folder.Name);
            return folder;
        }
        catch (NoteValidationException ex)
        {
            StatusMessage = Localization.FormatCurrent("notes.folder.failed_format", string.Join("；", ex.Errors));
            return null;
        }
    }

    [RelayCommand]
    private void CreateFolder() => NewFolder(NewFolderName, SelectedFolder?.Id);

    public NoteFolder? RenameSelectedFolder(string? name)
    {
        if (SelectedFolder is null) return null;
        try
        {
            var folder = _repository.SaveFolder(SelectedFolder.Folder with { Name = name ?? RenameFolderName });
            LoadLists();
            ApplyFilter();
            StatusMessage = Localization.FormatCurrent("notes.folder.renamed_format", folder.Name);
            return folder;
        }
        catch (NoteValidationException ex)
        {
            StatusMessage = Localization.FormatCurrent("notes.folder.failed_format", string.Join("；", ex.Errors));
            return null;
        }
    }

    [RelayCommand]
    private void RenameFolder() => RenameSelectedFolder(RenameFolderName);

    [RelayCommand]
    private void DeleteFolder()
    {
        if (SelectedFolder is null) return;
        var name = SelectedFolder.Name;
        var id = SelectedFolder.Id;
        if (_repository.DeleteFolder(id))
        {
            _localState.DeleteFolderLink(id);
            SelectedFolder = null;
            LoadLists();
            ApplyFilter();
            StatusMessage = Localization.FormatCurrent("notes.folder.deleted_format", name);
        }
    }

    public bool SelectFolder(string? folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId)) { SelectedFolder = null; return true; }
        var node = FolderNodes.FirstOrDefault(item => string.Equals(item.Id, folderId, StringComparison.Ordinal));
        if (node is null) return false;
        SelectedFolder = node;
        return true;
    }

    public void MoveNoteToFolder(NoteListItem item, string? folderId)
    {
        var moved = _repository.MoveNoteToFolder(item.Id, folderId);
        if (moved is null) { StatusMessage = Localization.TCurrent("notes.folder.move_failed"); return; }
        _loading = true;
        LoadLists();
        ApplyFilter();
        _loading = false;
        if (_editingId == moved.Id) LoadNote(moved, restoreDraft: false);
        StatusMessage = Localization.FormatCurrent("notes.folder.moved_format", moved.Title, _repository.GetFolder(folderId ?? string.Empty)?.Name ?? Localization.TCurrent("notes.folder.all"));
    }

    public bool MoveFolder(string folderId, string? parentId)
    {
        try
        {
            var moved = _repository.MoveFolder(folderId, parentId);
            if (moved is null) { StatusMessage = Localization.TCurrent("notes.folder.move_folder_failed"); return false; }
            _loading = true;
            LoadLists();
            ApplyFilter();
            _loading = false;
            var targetName = string.IsNullOrWhiteSpace(parentId)
                ? Localization.TCurrent("notes.folder.root")
                : _repository.GetFolder(parentId)?.Name ?? Localization.TCurrent("notes.folder.root");
            StatusMessage = Localization.FormatCurrent("notes.folder.moved_folder_format", moved.Name, targetName);
            return true;
        }
        catch (NoteValidationException ex)
        {
            StatusMessage = Localization.FormatCurrent("notes.folder.failed_format", string.Join("；", ex.Errors));
            return false;
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException)
        {
            StatusMessage = Localization.FormatCurrent("notes.folder.failed_format", ex.Message);
            return false;
        }
    }

    public bool MoveFolderOnDrop(NoteFolderNode source, NoteFolderNode? targetParent) =>
        MoveFolder(source.Id, targetParent?.Id);

    // ---- Tags ----

    [RelayCommand]
    private void SelectTag(string? tag)
    {
        var value = (tag ?? string.Empty).Trim().TrimStart('#');
        TagFilter = string.Equals(TagFilter, value, StringComparison.OrdinalIgnoreCase) ? string.Empty : value;
    }

    // ---- Reordering / drag & drop ----

    public bool ReorderNotes(IEnumerable<string> orderedIds)
    {
        var ids = orderedIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return false;
        var ok = _repository.ReorderNotes(ids);
        if (!ok) return false;
        Reload();
        StatusMessage = Localization.TCurrent("notes.order.updated");
        return true;
    }

    public bool MoveNote(NoteListItem source, NoteListItem target)
    {
        if (ReferenceEquals(source, target)) return false;
        var ordered = FilteredNotes.Where(item => !item.Note.IsPinned).Select(item => item.Id).ToList();
        var from = ordered.IndexOf(source.Id);
        if (from < 0)
        {
            // Cross-folder or pinned move: use all notes order.
            ordered = Notes.Where(item => !item.Note.IsPinned).Select(item => item.Id).ToList();
            from = ordered.IndexOf(source.Id);
        }
        if (from < 0) return false;
        ordered.RemoveAt(from);
        var targetIndex = ordered.IndexOf(target.Id);
        if (targetIndex < 0) targetIndex = ordered.Count;
        ordered.Insert(Math.Clamp(targetIndex, 0, ordered.Count), source.Id);
        var allOrdered = Notes.Where(item => item.Note.IsPinned).Select(item => item.Id).Concat(ordered).ToList();
        return ReorderNotes(allOrdered);
    }

    public bool MoveNoteBy(NoteListItem? item, int delta)
    {
        if (item is null) return false;
        var list = Notes.ToList();
        var index = list.FindIndex(entry => string.Equals(entry.Id, item.Id, StringComparison.Ordinal));
        if (index < 0) return false;
        var target = index + delta;
        if (target < 0 || target >= list.Count) return false;
        var reordered = list.ToList();
        var current = reordered[index];
        reordered.RemoveAt(index);
        reordered.Insert(target, current);
        return ReorderNotes(reordered.Select(entry => entry.Id));
    }

    [RelayCommand]
    private void MoveNoteUp(NoteListItem? item) => MoveNoteBy(item, -1);

    [RelayCommand]
    private void MoveNoteDown(NoteListItem? item) => MoveNoteBy(item, 1);

    // ---- Revisions ----

    [RelayCommand]
    private void RestoreRevision() => RestoreSelectedRevision();

    public bool RestoreSelectedRevision()
    {
        if (string.IsNullOrEmpty(_editingId) || SelectedRevision is null) return false;
        try
        {
            var restored = _repository.RestoreRevision(_editingId, SelectedRevision.Id);
            if (restored is null) { StatusMessage = Localization.TCurrent("notes.revision.restore_failed"); return false; }
            _loading = true;
            LoadLists();
            ApplyFilter();
            SelectedNote = Notes.FirstOrDefault(item => item.Id == restored.Id);
            _loading = false;
            LoadNote(restored, restoreDraft: false);
            StatusMessage = Localization.FormatCurrent("notes.revision.restored_format", SelectedRevision.Revision.Revision);
            return true;
        }
        catch (Exception ex) when (ex is NoteValidationException or Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException)
        {
            StatusMessage = Localization.FormatCurrent("notes.revision.restore_failed_format", ex.Message);
            return false;
        }
    }

    // ---- Markdown editor features ----

    public void SetEditorSelection(int start, int length)
    {
        SelectionStart = Math.Max(0, Math.Min(start, (Content ?? string.Empty).Length));
        SelectionLength = Math.Max(0, Math.Min(length, (Content ?? string.Empty).Length - SelectionStart));
    }

    public void ApplyFormat(NoteMarkdownFormat format)
    {
        var result = NoteMarkdownEditing.Apply(Content, SelectionStart, SelectionLength, format);
        ApplyEditResult(result, Localization.TCurrent("notes.format.applied"));
    }

    private void ApplyEditResult(NoteMarkdownEditResult result, string status)
    {
        Content = result.Text;
        SelectionStart = result.SelectionStart;
        SelectionLength = result.SelectionLength;
        StatusMessage = status;
    }

    [RelayCommand] private void FormatBold() => ApplyFormat(NoteMarkdownFormat.Bold);
    [RelayCommand] private void FormatItalic() => ApplyFormat(NoteMarkdownFormat.Italic);
    [RelayCommand] private void FormatStrikethrough() => ApplyFormat(NoteMarkdownFormat.Strikethrough);
    [RelayCommand] private void FormatHeading1() => ApplyFormat(NoteMarkdownFormat.Heading1);
    [RelayCommand] private void FormatHeading2() => ApplyFormat(NoteMarkdownFormat.Heading2);
    [RelayCommand] private void FormatHeading3() => ApplyFormat(NoteMarkdownFormat.Heading3);
    [RelayCommand] private void FormatInlineCode() => ApplyFormat(NoteMarkdownFormat.InlineCode);
    [RelayCommand] private void FormatCodeBlock() => ApplyFormat(NoteMarkdownFormat.CodeBlock);
    [RelayCommand] private void FormatQuote() => ApplyFormat(NoteMarkdownFormat.Quote);
    [RelayCommand] private void FormatBulletList() => ApplyFormat(NoteMarkdownFormat.BulletList);
    [RelayCommand] private void FormatNumberedList() => ApplyFormat(NoteMarkdownFormat.NumberedList);
    [RelayCommand] private void FormatLink() => ApplyFormat(NoteMarkdownFormat.Link);
    [RelayCommand] private void FormatTable() => ApplyFormat(NoteMarkdownFormat.Table);
    [RelayCommand] private void FormatHorizontalRule() => ApplyFormat(NoteMarkdownFormat.HorizontalRule);

    [RelayCommand]
    private void TogglePreview()
    {
        IsPreviewVisible = !IsPreviewVisible;
        if (IsPreviewVisible) Preview.UpdateMarkdown(Content);
    }

    public bool InsertImage(string url, string alt = "")
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var markdown = NoteMarkdownEditing.InsertImageMarkdown(alt, url);
        var start = Math.Clamp(SelectionStart, 0, (Content ?? string.Empty).Length);
        var length = Math.Clamp(SelectionLength, 0, (Content ?? string.Empty).Length - start);
        var updated = (Content ?? string.Empty)[..start] + markdown + (Content ?? string.Empty)[(start + length)..];
        if (Encoding.UTF8.GetByteCount(updated) > NoteMarkdownCodec.MaxBytes)
        {
            StatusMessage = Localization.TCurrent("notes.image.note_too_large");
            return false;
        }
        Content = updated;
        SelectionStart = start + markdown.Length;
        SelectionLength = 0;
        StatusMessage = Localization.TCurrent("notes.image.inserted");
        return true;
    }

    public bool InsertImageFromLocalPath(string path, string alt = "")
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { StatusMessage = Localization.TCurrent("notes.image.missing"); return false; }
        var linkDirectory = GetLinkedFilePath() is { } linked ? Path.GetDirectoryName(linked) : null;
        var url = path;
        if (!string.IsNullOrEmpty(linkDirectory))
        {
            var relative = Path.GetRelativePath(linkDirectory, Path.GetFullPath(path)).Replace('\\', '/');
            if (!relative.StartsWith("..", StringComparison.Ordinal)) url = relative;
        }
        return InsertImage(url, alt);
    }

    [RelayCommand]
    private void InsertLocalImage(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path)) InsertImageFromLocalPath(path, Path.GetFileNameWithoutExtension(path));
    }

    public bool InsertRemoteImage(string url, string alt = "")
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            StatusMessage = Localization.TCurrent("notes.image.remote_invalid");
            return false;
        }
        return InsertImage(url, alt);
    }

    [RelayCommand]
    private void InsertRemoteImageFromInput(string? url) => InsertRemoteImage(url ?? FindText, Localization.TCurrent("notes.image.remote_alt"));

    public bool InsertPastedImage(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0) { StatusMessage = Localization.TCurrent("notes.image.clipboard_empty"); return false; }
        try
        {
            var dataUri = _images.CreateDataUri(imageBytes);
            return InsertImage(dataUri, Localization.TCurrent("notes.image.pasted_alt"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            StatusMessage = Localization.FormatCurrent("notes.image.insert_failed_format", ex.Message);
            return false;
        }
    }

    private async Task<ImagePreviewData> LoadPreviewImageAsync(string url, CancellationToken cancellationToken)
    {
        var linkedPath = GetLinkedFilePath();
        return await _images.LoadAsync(url, linkedPath, cancellationToken);
    }

    public double MapPreviewScrollOffset(double sourceOffset, double sourceExtent, double sourceViewport,
        double previewExtent, double previewViewport) =>
        MarkdownScrollSync.MapOffset(sourceOffset, sourceExtent, sourceViewport, previewExtent, previewViewport);

    public string? GetLinkedFilePath() => _editingId is null ? null : _localState.GetLink(_editingId)?.Path;

    public bool FindNextMatch()
    {
        var query = FindText ?? string.Empty;
        if (query.Length == 0) { StatusMessage = Localization.TCurrent("notes.find.required"); return false; }
        var source = Content ?? string.Empty;
        var comparison = FindCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var index = _findCursor >= source.Length ? -1 : source.IndexOf(query, Math.Clamp(_findCursor, 0, source.Length), comparison);
        if (index < 0 && _findCursor > 0)
            index = source.IndexOf(query, 0, comparison);
        if (index < 0)
        {
            _findCursor = 0;
            StatusMessage = Localization.TCurrent("notes.find.no_match");
            return false;
        }
        _findCursor = index + query.Length;
        if (_findCursor >= source.Length) _findCursor = 0;
        var line = source.Take(index).Count(ch => ch == '\n') + 1;
        SelectionStart = index;
        SelectionLength = query.Length;
        StatusMessage = Localization.FormatCurrent("notes.find.found_format", line);
        return true;
    }

    public int ReplaceAllMatches()
    {
        var query = FindText ?? string.Empty;
        if (query.Length == 0) { StatusMessage = Localization.TCurrent("notes.find.required"); return 0; }
        var source = Content ?? string.Empty;
        var comparison = FindCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var builder = new StringBuilder(source.Length);
        var index = 0;
        var count = 0;
        while (index < source.Length)
        {
            var found = source.IndexOf(query, index, comparison);
            if (found < 0) { builder.Append(source, index, source.Length - index); break; }
            builder.Append(source, index, found - index);
            builder.Append(ReplaceText ?? string.Empty);
            index = found + query.Length;
            count++;
        }
        if (count == 0) { StatusMessage = Localization.TCurrent("notes.find.no_match"); return 0; }
        Content = builder.ToString();
        _findCursor = 0;
        StatusMessage = Localization.FormatCurrent("notes.find.replaced_format", count);
        return count;
    }

    [RelayCommand] private void FindNext() => FindNextMatch();
    [RelayCommand] private void ReplaceAll() => ReplaceAllMatches();

    // ---- Import / export ----

    public string? ExportMarkdown(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var note = BuildCurrentNoteForExport();
            NoteMarkdownCodec.ExportToFile(note, path);
            StatusMessage = Localization.FormatCurrent("notes.export.success_format", Path.GetFileName(path));
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NoteValidationException or ArgumentException)
        {
            StatusMessage = Localization.FormatCurrent("notes.export.failed_format", ex.Message);
            return null;
        }
    }

    private Note BuildCurrentNoteForExport()
    {
        Note? existing = _editingId is null ? null : _repository.GetNote(_editingId);
        return new Note
        {
            Id = existing?.Id ?? string.Empty,
            Title = NoteTitle,
            Content = Content,
            FolderId = existing?.FolderId ?? CurrentNoteFolderId(),
            Tags = ParseTags(TagsText),
            HostIds = GatherHostIds(existing),
            HostGroups = GatherHostGroups(existing),
            IsPinned = IsPinned,
            SortOrder = existing?.SortOrder ?? 0,
            CreatedAt = existing?.CreatedAt ?? string.Empty,
        };
    }

    public Note? ImportMarkdown(string path)
    {
        try
        {
            var imported = NoteMarkdownCodec.ImportFromFile(path, string.Empty);
            var note = _repository.Save(new Note
            {
                Title = imported.Title,
                Content = imported.Content,
                Tags = imported.Tags,
                HostIds = imported.HostIds,
                HostGroups = imported.HostGroups,
                IsPinned = imported.IsPinned,
                FolderId = SelectedFolder?.Id ?? string.Empty,
            });
            _loading = true;
            LoadLists();
            ApplyFilter();
            SelectedNote = Notes.FirstOrDefault(item => item.Id == note.Id);
            _loading = false;
            LoadNote(note, restoreDraft: false);
            StatusMessage = Localization.FormatCurrent("notes.import.success_format", note.Title);
            return note;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NoteValidationException or ArgumentException)
        {
            StatusMessage = Localization.FormatCurrent("notes.import.failed_format", ex.Message);
            return null;
        }
    }

    // ---- Host association ----

    public void SetHostLinked(string hostId, bool linked)
    {
        var option = HostOptions.FirstOrDefault(item =>
            string.Equals(item.Id, hostId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Host.Label, hostId, StringComparison.OrdinalIgnoreCase));
        if (option is not null) option.IsLinked = linked;
    }

    public void SetHostGroupLinked(string group, bool linked)
    {
        var option = HostGroupOptions.FirstOrDefault(item => string.Equals(item.Group, group, StringComparison.OrdinalIgnoreCase));
        if (option is not null)
        {
            option.IsLinked = linked;
            UpdateInlineHostReferences();
        }
    }

    public bool InsertHostMarker(string hostId)
    {
        var host = _hosts?.List().FirstOrDefault(item =>
            string.Equals(item.Id, hostId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Label, hostId, StringComparison.OrdinalIgnoreCase));
        if (host is null) { StatusMessage = Localization.TCurrent("notes.host.not_found"); return false; }
        var marker = NoteHostLinkParser.BuildMarker(host);
        var result = NoteMarkdownEditing.Insert(Content, SelectionStart, marker);
        ApplyEditResult(result, Localization.FormatCurrent("notes.host.marker_inserted_format", host.Label));
        return true;
    }

    [RelayCommand]
    private void InsertHostMarkerFromInput(string? hostId) => InsertHostMarker(hostId ?? string.Empty);

    // ---- Local Markdown / folder links ----

    public bool LinkLocalFile(string path)
    {
        if (string.IsNullOrEmpty(_editingId))
        {
            if (string.IsNullOrWhiteSpace(NoteTitle) && string.IsNullOrWhiteSpace(Content))
            {
                StatusMessage = Localization.TCurrent("notes.link.save_first");
                return false;
            }
            if (SaveCore() is null) return false;
        }
        if (string.IsNullOrEmpty(_editingId)) return false;
        var result = _fileLinks.LinkFile(_editingId, path);
        ApplyFileLinkResult(result);
        return result.Success;
    }

    public bool SyncLocalFile(bool silent = false) => SyncLocalFileCore(silent);

    private bool SyncLocalFileCore(bool silent)
    {
        if (string.IsNullOrEmpty(_editingId)) return false;
        var result = _fileLinks.SyncNote(_editingId);
        if (result.Status == NoteFileLinkService.StatusNotLinked) return false;
        ApplyFileLinkResult(result, silent, reloadEditor: true);
        return result.Success;
    }

    [RelayCommand]
    private void SyncLinkedFile() => SyncLocalFile();

    public bool UnlinkLocalFile()
    {
        if (string.IsNullOrEmpty(_editingId)) return false;
        _fileLinks.UnlinkFile(_editingId);
        LocalLinkPath = string.Empty;
        LocalLinkStatus = string.Empty;
        StatusMessage = Localization.TCurrent("notes.link.unlinked");
        return true;
    }

    [RelayCommand]
    private void UnlinkLinkedFile() => UnlinkLocalFile();

    public bool LinkLocalFolder(string directory)
    {
        if (SelectedFolder is null) { StatusMessage = Localization.TCurrent("notes.link.folder_select_first"); return false; }
        var result = _fileLinks.LinkFolder(SelectedFolder.Id, directory);
        LocalLinkStatus = result.Message;
        StatusMessage = result.Message;
        return result.Success;
    }

    [RelayCommand]
    private void SyncLinkedFolder() => SyncLocalFolder();

    public NoteFolderSyncResult? SyncLocalFolder()
    {
        if (SelectedFolder is null) { StatusMessage = Localization.TCurrent("notes.link.folder_select_first"); return null; }
        var result = _fileLinks.SyncFolder(SelectedFolder.Id);
        LocalLinkStatus = result.Message;
        StatusMessage = result.Message;
        _loading = true;
        LoadLists();
        ApplyFilter();
        _loading = false;
        if (!string.IsNullOrEmpty(_editingId))
        {
            var current = _repository.GetNote(_editingId);
            if (current is not null) LoadNote(current, restoreDraft: false);
        }
        return result;
    }

    public IReadOnlyList<NoteFileSyncResult> SyncAllLinks()
    {
        var results = _fileLinks.SyncAllLinked();
        var conflicts = results.Count(result => result.Status == NoteFileLinkService.StatusFileConflict);
        StatusMessage = Localization.FormatCurrent("notes.link.sync_all_format", results.Count, conflicts);
        _loading = true;
        LoadLists();
        ApplyFilter();
        _loading = false;
        return results;
    }

    private void ApplyFileLinkResult(NoteFileSyncResult result, bool silent = false, bool reloadEditor = false)
    {
        LocalLinkStatus = result.Message;
        if (!silent) StatusMessage = result.Message;
        if (result.Note is not null && !string.IsNullOrEmpty(_editingId) && result.Success)
        {
            _loading = true;
            LoadLists();
            ApplyFilter();
            var item = Notes.FirstOrDefault(note => note.Id == _editingId);
            if (item is not null) SelectedNote = item;
            _loading = false;
            if (reloadEditor || result.Status is NoteFileLinkService.StatusPulled or NoteFileLinkService.StatusFileConflict or NoteFileLinkService.StatusSynced)
                LoadNote(result.Note, restoreDraft: false);
            if (result.ConflictCopy is not null)
                StatusMessage = result.Message;
        }
    }

    [RelayCommand]
    private void OpenIndependentWindow() => OpenIndependentWindowRequested?.Invoke();
}
