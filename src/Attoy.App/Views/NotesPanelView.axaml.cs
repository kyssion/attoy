using System.ComponentModel;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Attoy.App.Views;

public partial class NotesPanelView : UserControl
{
    private const double EditorLineHeight = 18;
    private static readonly DataFormat<NoteListItem> NoteDragFormat = DataFormat.CreateInProcessFormat<NoteListItem>("attoy-note-item");
    private static readonly DataFormat<NoteFolderNode> FolderDragFormat = DataFormat.CreateInProcessFormat<NoteFolderNode>("attoy-note-folder-item");
    private static readonly IBrush[] TokenBrushes = BuildBrushes();
    private readonly CodeSyntaxHighlighter.IncrementalSyntaxCache _syntaxCache = new();
    private NotesPanelViewModel? _viewModel;
    private TextPresenter? _textPresenter;
    private ScrollViewer? _editorScroll;
    private ScrollViewer? _previewScroll;
    private bool _scrollWired;
    private bool _syncingScroll;
    private bool _syncingSelection;
    private IBrush? _defaultForeground;
    private NoteListItem? _dragItem;
    private PointerPressedEventArgs? _dragArgs;
    private Point _dragStart;
    private NoteFolderNode? _dragFolder;
    private PointerPressedEventArgs? _dragFolderArgs;
    private Point _dragFolderStart;
    private static readonly FilePickerFileType MarkdownFileType = AppFileDialogService.FileType("Markdown", "*.md", "*.markdown");
    private static readonly FilePickerFileType ImageFileType = AppFileDialogService.FileType("Images", "*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp");

    public NotesPanelView()
    {
        InitializeComponent();
        _defaultForeground = NoteEditor.Foreground;
        DataContextChanged += (_, _) => AttachViewModel();
        NoteEditor.PropertyChanged += OnEditorPropertyChanged;
        NoteEditor.TemplateApplied += (_, _) => AttachEditorChrome();
        NoteEditor.Loaded += (_, _) => AttachEditorChrome();
        NoteEditor.SizeChanged += (_, _) => UpdateEditorChrome();
        NoteEditor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        NoteList.AddHandler(PointerPressedEvent, OnNotePointerPressed, RoutingStrategies.Tunnel);
        NoteList.PointerMoved += OnNotePointerMoved;
        NoteList.PointerReleased += OnNotePointerReleased;
        NoteList.AddHandler(DragDrop.DragOverEvent, OnNoteDragOver);
        NoteList.AddHandler(DragDrop.DropEvent, OnNoteDrop);
        NoteList.AddHandler(PointerPressedEvent, OnNoteClickSelect, RoutingStrategies.Tunnel);
        FolderList.AddHandler(PointerPressedEvent, OnFolderPointerPressed, RoutingStrategies.Tunnel);
        FolderList.PointerMoved += OnFolderPointerMoved;
        FolderList.PointerReleased += OnFolderPointerReleased;
        FolderList.AddHandler(DragDrop.DragOverEvent, OnFolderDragOver);
        FolderList.AddHandler(DragDrop.DropEvent, OnFolderDrop);
        AllNotesButton.AddHandler(DragDrop.DragOverEvent, OnFolderDragOver);
        AllNotesButton.AddHandler(DragDrop.DropEvent, OnFolderRootDrop);
    }

    private static IBrush[] BuildBrushes() =>
    [
        Brushes.Transparent,
        new SolidColorBrush(Color.Parse("#6B7280")),
        new SolidColorBrush(Color.Parse("#B45309")),
        new SolidColorBrush(Color.Parse("#7C3AED")),
        new SolidColorBrush(Color.Parse("#0F766E")),
        new SolidColorBrush(Color.Parse("#0369A1")),
        new SolidColorBrush(Color.Parse("#BE123C")),
        new SolidColorBrush(Color.Parse("#1D4ED8")),
    ];

    private TopLevel? Top => TopLevel.GetTopLevel(this);
    private Window? OwnerWindow => Top as Window;

    private void AttachViewModel()
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as NotesPanelViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _previewScroll = PreviewView.Scroll;
        UpdateEditorChrome();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NotesPanelViewModel.Content) or nameof(NotesPanelViewModel.SyntaxHighlightEnabled))
            UpdateEditorChrome();
        if (e.PropertyName is nameof(NotesPanelViewModel.SelectionStart) or nameof(NotesPanelViewModel.SelectionLength))
            SyncSelectionToEditor();
        if (e.PropertyName is nameof(NotesPanelViewModel.IsPreviewVisible))
        {
            UpdateEditorChrome();
            Dispatcher.UIThread.Post(AttachScrollSync);
        }
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_syncingSelection) return;
        var property = e.Property;
        if (property != TextBox.SelectionStartProperty && property != TextBox.SelectionEndProperty && property != TextBox.CaretIndexProperty) return;
        if (_viewModel is null) return;
        var start = Math.Min(NoteEditor.SelectionStart, NoteEditor.SelectionEnd);
        var length = Math.Abs(NoteEditor.SelectionEnd - NoteEditor.SelectionStart);
        _syncingSelection = true;
        _viewModel.SetEditorSelection(start, length);
        _syncingSelection = false;
    }

    private void SyncSelectionToEditor()
    {
        if (_viewModel is null || _syncingSelection) return;
        _syncingSelection = true;
        try
        {
            var start = Math.Clamp(_viewModel.SelectionStart, 0, (NoteEditor.Text ?? string.Empty).Length);
            var length = Math.Clamp(_viewModel.SelectionLength, 0, (NoteEditor.Text ?? string.Empty).Length - start);
            NoteEditor.SelectionStart = start;
            NoteEditor.SelectionEnd = start + length;
            NoteEditor.CaretIndex = start + length;
        }
        finally { _syncingSelection = false; }
    }

    private void AttachEditorChrome()
    {
        _editorScroll ??= NoteEditor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        _textPresenter ??= NoteEditor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (_editorScroll is not null && !_scrollWired)
        {
            _editorScroll.ScrollChanged += OnEditorScrollChanged;
            _scrollWired = true;
        }
        AttachScrollSync();
        UpdateEditorChrome();
    }

    private void AttachScrollSync()
    {
        _previewScroll ??= PreviewView.Scroll;
        if (_previewScroll is not null && _previewScroll.Tag is not true)
        {
            _previewScroll.ScrollChanged += OnPreviewScrollChanged;
            _previewScroll.Tag = true;
        }
    }

    private void OnEditorScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        UpdateEditorChrome();
        if (_syncingScroll || _viewModel is null || !_viewModel.IsPreviewVisible || _editorScroll is null || _previewScroll is null) return;
        _syncingScroll = true;
        try
        {
            var y = _viewModel.MapPreviewScrollOffset(
                _editorScroll.Offset.Y, _editorScroll.Extent.Height, _editorScroll.Viewport.Height,
                _previewScroll.Extent.Height, _previewScroll.Viewport.Height);
            _previewScroll.Offset = new Vector(_previewScroll.Offset.X, y);
        }
        finally { _syncingScroll = false; }
    }

    private void OnPreviewScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll || _viewModel is null || !_viewModel.IsPreviewVisible || _editorScroll is null || _previewScroll is null) return;
        _syncingScroll = true;
        try
        {
            var y = _viewModel.MapPreviewScrollOffset(
                _previewScroll.Offset.Y, _previewScroll.Extent.Height, _previewScroll.Viewport.Height,
                _editorScroll.Extent.Height, _editorScroll.Viewport.Height);
            _editorScroll.Offset = new Vector(_editorScroll.Offset.X, y);
        }
        finally { _syncingScroll = false; }
    }

    private void UpdateEditorChrome()
    {
        SyntaxOverlayCanvas.Children.Clear();
        if (_viewModel is null || _textPresenter is null || !_viewModel.SyntaxHighlightEnabled || NoteEditor.Text is null)
        {
            NoteEditor.Foreground = _defaultForeground;
            return;
        }
        var text = NoteEditor.Text;
        var lines = text.Count(ch => ch == '\n') + 1;
        if (lines > 20_000)
        {
            NoteEditor.Foreground = _defaultForeground;
            return;
        }
        var origin = _textPresenter.TranslatePoint(new Point(0, 0), SyntaxOverlayCanvas);
        if (origin is null) return;
        if (SyntaxOverlayCanvas.Bounds.Width <= 0) SyntaxOverlayCanvas.Width = Math.Max(1, NoteEditor.Bounds.Width);
        NoteEditor.Foreground = Brushes.Transparent;
        _syntaxCache.Update(text, "markdown");
        var first = Math.Max(0, (int)Math.Floor(-origin.Value.Y / EditorLineHeight) - 1);
        var last = Math.Min(lines - 1, (int)Math.Ceiling((-origin.Value.Y + NoteEditor.Bounds.Height) / EditorLineHeight) + 1);
        for (var lineNumber = first; lineNumber <= last; lineNumber++)
        {
            var tokens = _syntaxCache.TokensForLine(lineNumber);
            if (tokens.Count == 0) continue;
            var block = new TextBlock
            {
                FontFamily = new FontFamily("monospace"),
                FontSize = 13,
                LineHeight = EditorLineHeight,
                TextWrapping = TextWrapping.NoWrap,
            };
            foreach (var token in tokens)
            {
                var run = new Run(token.Text) { Foreground = TokenBrushes[(int)token.Kind] };
                if (token.Kind == CodeTokenKind.Keyword) run.FontWeight = FontWeight.SemiBold;
                block.Inlines!.Add(run);
            }
            Canvas.SetLeft(block, origin.Value.X);
            Canvas.SetTop(block, origin.Value.Y + lineNumber * EditorLineHeight);
            SyntaxOverlayCanvas.Children.Add(block);
        }
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;
        var primary = OperatingSystem.IsMacOS() ? e.KeyModifiers.HasFlag(KeyModifiers.Meta) : e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (!primary) return;
        if (e.Key == Key.B && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _viewModel.FormatBoldCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.I && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _viewModel.FormatItalicCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.V && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _ = PasteClipboardAsync();
            e.Handled = true;
        }
    }

    private async Task PasteClipboardAsync()
    {
        if (_viewModel is null) return;
        var clipboard = Top?.Clipboard;
        if (clipboard is null) return;
        try
        {
            var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is not null)
            {
                using var stream = new MemoryStream();
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                _viewModel.InsertPastedImage(stream.ToArray());
                return;
            }
            var text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text))
            {
                var result = NoteMarkdownEditing.Insert(_viewModel.Content, _viewModel.SelectionStart, text);
                _viewModel.Content = result.Text;
                _viewModel.SetEditorSelection(result.SelectionStart, 0);
            }
        }
        catch (Exception)
        {
            _viewModel.StatusMessage = Localization.TCurrent("notes.image.clipboard_empty");
        }
    }

    private async void OnPasteImageClick(object? sender, RoutedEventArgs e) => await PasteClipboardAsync();

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var path = await AppFileDialogService.PickOpenFileAsync(Top, Localization.TCurrent("notes.import.prompt"), filters: [MarkdownFileType]);
        if (!string.IsNullOrWhiteSpace(path)) _viewModel.ImportMarkdown(path);
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var name = string.IsNullOrWhiteSpace(_viewModel.NoteTitle)
            ? Localization.TCurrent("notes.untitled")
            : _viewModel.NoteTitle;
        var suggested = NoteFileLinkService.SanitizeFileName(name) + ".md";
        var path = await AppFileDialogService.PickSaveFileAsync(Top, Localization.TCurrent("notes.export.prompt"),
            string.IsNullOrWhiteSpace(suggested) || suggested == ".md" ? "note.md" : suggested, ".md", [MarkdownFileType]);
        if (!string.IsNullOrWhiteSpace(path)) _viewModel.ExportMarkdown(path);
    }

    private async void OnLinkFileClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var path = await AppFileDialogService.PickOpenFileAsync(Top, Localization.TCurrent("notes.link.pick_file"), filters: [MarkdownFileType]);
        if (!string.IsNullOrWhiteSpace(path)) _viewModel.LinkLocalFile(path);
    }

    private async void OnLinkFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var path = await AppFileDialogService.PickFolderAsync(Top, Localization.TCurrent("notes.link.pick_folder"));
        if (!string.IsNullOrWhiteSpace(path)) _viewModel.LinkLocalFolder(path);
    }

    private async void OnInsertLocalImageClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var path = await AppFileDialogService.PickOpenFileAsync(Top, Localization.TCurrent("notes.image.pick_local"), filters: [ImageFileType]);
        if (!string.IsNullOrWhiteSpace(path)) _viewModel.InsertImageFromLocalPath(path, Path.GetFileNameWithoutExtension(path));
    }

    private async void OnInsertRemoteImageClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || OwnerWindow is not { } owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("notes.image.remote_prompt"), "https://");
        var url = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(url)) _viewModel.InsertRemoteImage(url.Trim());
    }

    private async void OnInsertHostMarkerClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || OwnerWindow is not { } owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("notes.host.marker_prompt"), string.Empty);
        var id = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(id)) _viewModel.InsertHostMarker(id.Trim());
    }

    private void OnNotePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(NoteList).Properties.IsLeftButtonPressed == false) return;
        _dragStart = e.GetPosition(NoteList);
        _dragArgs = e;
        _dragItem = ItemAt(e.Source);
    }

    private async void OnNotePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is null || _dragArgs is null) return;
        if (!e.GetCurrentPoint(NoteList).Properties.IsLeftButtonPressed) { _dragItem = null; _dragArgs = null; return; }
        var position = e.GetPosition(NoteList);
        if (Math.Abs(position.X - _dragStart.X) < 8 && Math.Abs(position.Y - _dragStart.Y) < 8) return;
        var item = _dragItem;
        var args = _dragArgs;
        _dragItem = null;
        _dragArgs = null;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(NoteDragFormat, item));
            await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);
        }
        catch (Exception) { }
    }

    private void OnNotePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragItem = null;
        _dragArgs = null;
    }

    private void OnNoteDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(NoteDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnNoteDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is null || e.DataTransfer.TryGetValue(NoteDragFormat) is not { } dragged) return;
        var target = ItemAt(e.Source) ?? _viewModel.FilteredNotes.LastOrDefault();
        if (target is not null) _viewModel.MoveNote(dragged, target);
        e.Handled = true;
    }

    private void OnNoteClickSelect(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null) return;
        var item = ItemAt(e.Source);
        if (item is not null && e.GetCurrentPoint(NoteList).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            _viewModel.SelectedNote = item;
    }

    private void OnFolderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(FolderList).Properties.IsLeftButtonPressed) return;
        _dragFolderStart = e.GetPosition(FolderList);
        _dragFolderArgs = e;
        _dragFolder = FolderAt(e.Source);
    }

    private async void OnFolderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragFolder is null || _dragFolderArgs is null) return;
        if (!e.GetCurrentPoint(FolderList).Properties.IsLeftButtonPressed) { _dragFolder = null; _dragFolderArgs = null; return; }
        var position = e.GetPosition(FolderList);
        if (Math.Abs(position.X - _dragFolderStart.X) < 8 && Math.Abs(position.Y - _dragFolderStart.Y) < 8) return;
        var folder = _dragFolder;
        var args = _dragFolderArgs;
        _dragFolder = null;
        _dragFolderArgs = null;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(FolderDragFormat, folder));
            await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);
        }
        catch (Exception) { }
    }

    private void OnFolderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragFolder = null;
        _dragFolderArgs = null;
    }

    private void OnFolderDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(FolderDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFolderDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is null || e.DataTransfer.TryGetValue(FolderDragFormat) is not { } dragged) return;
        var target = FolderAt(e.Source);
        _viewModel.MoveFolderOnDrop(dragged, target);
        e.Handled = true;
    }

    private void OnFolderRootDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is null || e.DataTransfer.TryGetValue(FolderDragFormat) is not { } dragged) return;
        _viewModel.MoveFolderOnDrop(dragged, null);
        e.Handled = true;
    }

    private static NoteFolderNode? FolderAt(object? source)
    {
        if (source is not Visual visual) return null;
        return visual.DataContext as NoteFolderNode ??
               visual.GetVisualAncestors().Select(ancestor => (ancestor as Control)?.DataContext as NoteFolderNode).FirstOrDefault(folder => folder is not null);
    }

    private static NoteListItem? ItemAt(object? source)
    {
        if (source is not Visual visual) return null;
        return visual.DataContext as NoteListItem ??
               visual.GetVisualAncestors().Select(ancestor => (ancestor as Control)?.DataContext as NoteListItem).FirstOrDefault(item => item is not null);
    }
}
