using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Notes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record NoteListItem(Note Note)
{
    public string Id => Note.Id;
    public string Title => string.IsNullOrWhiteSpace(Note.Title) ? Localization.TCurrent("notes.untitled") : Note.Title;
    public string Summary => string.IsNullOrWhiteSpace(Note.Content)
        ? Localization.TCurrent("notes.empty_content")
        : Note.Content.Replace("\r", string.Empty).Replace('\n', ' ') is var line && line.Length > 80 ? line[..80] + "…" : line;
    public string Meta => (Note.IsPinned ? "📌 " : string.Empty) +
        (string.IsNullOrWhiteSpace(Note.UpdatedAt) ? Localization.TCurrent("notes.unsaved") : DateTimeOffset.TryParse(Note.UpdatedAt, out var time) ? time.ToLocalTime().ToString("MM-dd HH:mm") : Note.UpdatedAt) +
        (Note.Tags.Count == 0 ? string.Empty : " · " + string.Join(" ", Note.Tags.Select(tag => "#" + tag)));
}

public sealed partial class NotesPanelViewModel : PageViewModel
{
    private readonly NoteRepository _repository;
    private bool _loading;
    private string? _editingId;

    public NotesPanelViewModel(NoteRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        Reload();
    }

    public override string Title => Localization.TCurrent("notes.title");
    public override string Subtitle => Localization.TCurrent("notes.subtitle");
    public ObservableCollection<NoteListItem> Notes { get; } = [];
    public ObservableCollection<NoteListItem> FilteredNotes { get; } = [];

    [ObservableProperty] private NoteListItem? _selectedNote;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _noteTitle = string.Empty;
    [ObservableProperty] private string _content = string.Empty;
    [ObservableProperty] private string _tagsText = string.Empty;
    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasNotes => FilteredNotes.Count > 0;
    public string CountLabel => Localization.FormatCurrent("notes.count_format", FilteredNotes.Count, Notes.Count);
    public string DirtyLabel => IsDirty ? Localization.TCurrent("notes.dirty") : string.Empty;

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(DirtyLabel));
    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnNoteTitleChanged(string value) => MarkDirty();
    partial void OnContentChanged(string value) => MarkDirty();
    partial void OnTagsTextChanged(string value) => MarkDirty();
    partial void OnIsPinnedChanged(bool value) => MarkDirty();

    partial void OnSelectedNoteChanged(NoteListItem? value)
    {
        if (_loading || value is null) return;
        LoadNote(value.Note);
    }

    private void MarkDirty()
    {
        if (_loading) return;
        if (!IsDirty) IsDirty = true;
    }

    public void Reload()
    {
        _loading = true;
        var selectedId = _editingId;
        Notes.Clear();
        foreach (var note in _repository.ListNotes()) Notes.Add(new NoteListItem(note));
        _loading = false;
        ApplyFilter();
        if (!string.IsNullOrEmpty(selectedId))
        {
            var previous = Notes.FirstOrDefault(item => item.Id == selectedId);
            if (previous is not null)
            {
                _loading = true;
                SelectedNote = previous;
                _loading = false;
                return;
            }
        }
        if (SelectedNote is not null && !Notes.Contains(SelectedNote))
        {
            _loading = true;
            SelectedNote = null;
            _loading = false;
            ClearEditor();
        }
    }

    public void RefreshFromStore() => Reload();

    private void ApplyFilter()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        FilteredNotes.Clear();
        foreach (var item in Notes)
        {
            if (query.Length == 0 ||
                item.Note.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Note.Content.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Note.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase)))
                FilteredNotes.Add(item);
        }
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(CountLabel));
    }

    private void LoadNote(Note note)
    {
        _loading = true;
        _editingId = note.Id;
        NoteTitle = note.Title;
        Content = note.Content;
        TagsText = string.Join(", ", note.Tags);
        IsPinned = note.IsPinned;
        IsDirty = false;
        _loading = false;
        StatusMessage = Localization.FormatCurrent("notes.opened_format", string.IsNullOrWhiteSpace(note.Title) ? Localization.TCurrent("notes.untitled") : note.Title);
    }

    private void ClearEditor()
    {
        _loading = true;
        _editingId = null;
        NoteTitle = string.Empty;
        Content = string.Empty;
        TagsText = string.Empty;
        IsPinned = false;
        IsDirty = false;
        _loading = false;
    }

    public void DiscardChanges()
    {
        var selected = SelectedNote?.Note;
        if (selected is not null) LoadNote(selected);
        else ClearEditor();
        StatusMessage = Localization.TCurrent("notes.discarded");
    }

    [RelayCommand]
    private void NewNote()
    {
        _loading = true;
        SelectedNote = null;
        ClearEditor();
        StatusMessage = Localization.TCurrent("notes.draft_status");
        _loading = false;
    }

    [RelayCommand]
    private void Save()
    {
        StatusMessage = string.Empty;
        var tags = (TagsText ?? string.Empty)
            .Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var existing = _editingId is null ? null : Notes.FirstOrDefault(item => item.Id == _editingId)?.Note;
        var note = new Note
        {
            Id = _editingId ?? string.Empty,
            Title = NoteTitle,
            Content = Content,
            Tags = tags,
            IsPinned = IsPinned,
            CreatedAt = existing?.CreatedAt ?? string.Empty,
            UpdatedAt = string.Empty,
        };
        try
        {
            var saved = _repository.Save(note);
            _editingId = saved.Id;
            _loading = true;
            Reload();
            _loading = true;
            SelectedNote = Notes.FirstOrDefault(item => item.Id == saved.Id);
            IsDirty = false;
            _loading = false;
            StatusMessage = Localization.FormatCurrent("notes.saved_format", string.IsNullOrWhiteSpace(saved.Title) ? Localization.TCurrent("notes.untitled") : saved.Title);
        }
        catch (NoteValidationException ex)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", string.Join("；", ex.Errors));
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException or System.Text.Json.JsonException)
        {
            StatusMessage = Localization.FormatCurrent("notes.saved_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void Delete()
    {
        if (_editingId is null || SelectedNote is null)
        {
            ClearEditor();
            StatusMessage = Localization.TCurrent("notes.empty_draft_cleared");
            return;
        }
        try
        {
            var title = SelectedNote.Title;
            _repository.Delete(_editingId);
            _loading = true;
            SelectedNote = null;
            _editingId = null;
            Reload();
            ClearEditor();
            _loading = false;
            StatusMessage = Localization.FormatCurrent("notes.deleted_format", title);
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException)
        {
            StatusMessage = Localization.FormatCurrent("notes.delete_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void Refresh() => Reload();
}
