using System.Collections.ObjectModel;
using System.ComponentModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

/// <summary>Multi-tab editor workspace; each tab owns a FileEditorViewModel and stops its monitors on close.</summary>
public sealed partial class EditorWorkspaceViewModel : ObservableObject, IDisposable
{
    private bool _disposed;

    public EditorWorkspaceViewModel(long maxBytes = FileEditorViewModel.DefaultMaxBytes)
    {
        MaxBytes = maxBytes;
    }

    /// <summary>Load limit for files opened from this workspace afterwards (0 = unlimited).</summary>
    public long MaxBytes { get; set; } = FileEditorViewModel.DefaultMaxBytes;

    public ObservableCollection<FileEditorViewModel> Editors { get; } = [];
    [ObservableProperty] private FileEditorViewModel? _selectedEditor;

    public bool HasEditors => Editors.Count > 0;
    public int TabCount => Editors.Count;
    public int DirtyCount => Editors.Count(editor => editor.IsDirty);
    public string WindowTitle => SelectedEditor is { } selected
        ? Localization.FormatCurrent("i18n.vm.editor_workspace.window_title_format", selected.TabTitle)
        : Localization.TCurrent("i18n.vm.editor_workspace.window_title_default");
    public string TabSummary => Localization.FormatCurrent("i18n.vm.editor_workspace.tab_summary_format", TabCount)
        + (DirtyCount > 0 ? Localization.FormatCurrent("i18n.vm.editor_workspace.dirty_summary_suffix_format", DirtyCount) : string.Empty);

    public void AddEditor(FileEditorViewModel editor, bool select = true)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (!Editors.Contains(editor))
        {
            Editors.Add(editor);
            editor.PropertyChanged += OnEditorPropertyChanged;
        }
        if (select || SelectedEditor is null) SelectedEditor = editor;
        NotifyWorkspaceChanged();
    }

    public async Task<FileEditorViewModel> AddFileAsync(IFileBackend backend, FileEntry entry)
    {
        var editor = new FileEditorViewModel(backend, entry, MaxBytes);
        await editor.LoadAsync();
        AddEditor(editor);
        return editor;
    }

    public bool CloseEditor(FileEditorViewModel editor)
    {
        var index = Editors.IndexOf(editor);
        if (index < 0) return false;
        Editors.RemoveAt(index);
        editor.PropertyChanged -= OnEditorPropertyChanged;
        editor.Dispose();
        if (ReferenceEquals(SelectedEditor, editor))
            SelectedEditor = Editors.Count == 0 ? null : Editors[Math.Min(index, Editors.Count - 1)];
        NotifyWorkspaceChanged();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var editor in Editors.ToList())
        {
            editor.PropertyChanged -= OnEditorPropertyChanged;
            editor.Dispose();
        }
        Editors.Clear();
        SelectedEditor = null;
        NotifyWorkspaceChanged();
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FileEditorViewModel.IsDirty) or nameof(FileEditorViewModel.TabTitle))
            NotifyWorkspaceChanged();
    }

    partial void OnSelectedEditorChanged(FileEditorViewModel? value) => NotifyWorkspaceChanged();

    private void NotifyWorkspaceChanged()
    {
        OnPropertyChanged(nameof(HasEditors));
        OnPropertyChanged(nameof(TabCount));
        OnPropertyChanged(nameof(DirtyCount));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(TabSummary));
    }
}
