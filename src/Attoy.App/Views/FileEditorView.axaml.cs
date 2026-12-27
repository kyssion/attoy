using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Attoy.App.Views;

public partial class FileEditorView : UserControl
{
    private const double EditorLineHeight = 18;
    private FileEditorViewModel? _viewModel;
    private TextPresenter? _textPresenter;
    private ScrollViewer? _editorScroll;
    private bool _editorScrollWired;
    private readonly List<TextBlock> _lineNumberBlocks = [];

    public FileEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        EditorBox.PropertyChanged += OnEditorPropertyChanged;
        EditorBox.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        EditorBox.TextInput += OnEditorTextInput;
        EditorBox.TemplateApplied += (_, _) => AttachEditorChrome();
        EditorBox.Loaded += (_, _) => AttachEditorChrome();
        EditorBox.SizeChanged += (_, _) => UpdateEditorChrome();
    }

    private void AttachEditorChrome()
    {
        _editorScroll ??= EditorBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        _textPresenter ??= EditorBox.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (_editorScroll is not null && !_editorScrollWired)
        {
            _editorScroll.ScrollChanged += OnEditorScrollChanged;
            _editorScrollWired = true;
        }
        UpdateEditorChrome();
    }

    private void OnEditorScrollChanged(object? sender, ScrollChangedEventArgs e) => UpdateEditorChrome();

    private void UpdateEditorChrome()
    {
        if (_viewModel is not { } vm || vm.WordWrap || _textPresenter is null ||
            EditorArea.Bounds.Height <= 0 || EditorBox.Text is null)
        {
            LineNumberGutter.IsVisible = false;
            CurrentLineHighlight.IsVisible = false;
            return;
        }
        if (_editorScroll is null) AttachEditorChrome();
        var origin = _textPresenter.TranslatePoint(new Point(0, 0), EditorArea);
        if (origin is null) return;
        LineNumberGutter.IsVisible = true;
        var text = EditorBox.Text;
        var lineCount = EditorTextOperations.CountLines(text);
        var (first, last) = EditorViewportMath.VisibleLineRange(
            origin.Value.Y, EditorArea.Bounds.Height, lineCount, EditorLineHeight);
        var visibleCount = last >= first ? last - first + 1 : 0;
        while (_lineNumberBlocks.Count < visibleCount)
        {
            var block = new TextBlock
            {
                Width = 34,
                FontFamily = new FontFamily("monospace"),
                FontSize = 11,
                LineHeight = EditorLineHeight,
                TextAlignment = TextAlignment.Right,
                Opacity = 0.55,
            };
            Canvas.SetLeft(block, 4);
            _lineNumberBlocks.Add(block);
            LineNumberCanvas.Children.Add(block);
        }
        for (var i = 0; i < _lineNumberBlocks.Count; i++)
        {
            var block = _lineNumberBlocks[i];
            if (i >= visibleCount)
            {
                block.IsVisible = false;
                continue;
            }
            block.IsVisible = true;
            block.Text = (first + i).ToString();
            Canvas.SetTop(block, EditorViewportMath.LineTop(origin.Value.Y, first + i, EditorLineHeight));
        }
        var caretLine = EditorTextOperations.GetLineBounds(text, EditorBox.CaretIndex).LineNumber;
        var highlightTop = EditorViewportMath.LineTop(origin.Value.Y, caretLine, EditorLineHeight);
        CurrentLineHighlight.Height = EditorLineHeight;
        CurrentLineHighlight.Width = EditorArea.Bounds.Width;
        CurrentLineHighlight.RenderTransform = new TranslateTransform(0, highlightTop);
        CurrentLineHighlight.IsVisible = highlightTop + EditorLineHeight >= 0 && highlightTop <= EditorArea.Bounds.Height;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is not { } vm || vm.IsEditorReadOnly) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt) ||
            e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
        if (e.Key == Key.Enter)
        {
            if (vm.InsertNewLineWithAutoIndent()) e.Handled = true;
            return;
        }
        if (e.Key == Key.Back && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && vm.TryBackspacePair())
        {
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Tab) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.OutdentSelection();
        else vm.IndentSelection();
        e.Handled = true;
    }

    private void OnEditorTextInput(object? sender, TextInputEventArgs e)
    {
        if (_viewModel is not { } vm || vm.IsEditorReadOnly || string.IsNullOrEmpty(e.Text) || e.Text.Length != 1) return;
        var opening = e.Text[0];
        if ((opening is ')' or ']' or '}' or '"' or '\'' or '`') && vm.TrySkipClosing(opening))
        {
            e.Handled = true;
            return;
        }
        var closing = opening switch
        {
            '(' => ')',
            '[' => ']',
            '{' => '}',
            '"' => '"',
            '\'' => '\'',
            '`' => '`',
            _ => '\0',
        };
        if (closing == '\0') return;
        if (vm.TryInsertPaired(opening, closing)) e.Handled = true;
    }

    private void AttachViewModel()
    {
        if (_viewModel is not null)
        {
            _viewModel.SelectRequested -= OnSelectRequested;
            _viewModel.CaretRequested -= OnCaretRequested;
            _viewModel.DiffRequested -= OnDiffRequested;
        }
        _viewModel = DataContext as FileEditorViewModel;
        if (_viewModel is null) return;
        _viewModel.SelectRequested += OnSelectRequested;
        _viewModel.CaretRequested += OnCaretRequested;
        _viewModel.DiffRequested += OnDiffRequested;
        UpdateViewModelCaret();
        UpdateEditorChrome();
    }

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    private async void OnDiffRequested(DiffResult diff)
    {
        if (OwnerWindow is not { } owner) return;
        try
        {
            var window = new FileDiffWindow
            {
                DataContext = new FileDiffViewModel(diff, _viewModel?.FileName ?? string.Empty),
            };
            await window.ShowDialog(owner);
        }
        catch (Exception) { }
    }

    private async void OnMarkdownPreview(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || OwnerWindow is not { } owner) return;
        try
        {
            var preview = new MarkdownPreviewWindow
            {
                DataContext = new MarkdownPreviewViewModel(vm.FileName, vm.Text, vm.LoadMarkdownImageAsync),
            };
            await preview.ShowDialog(owner);
        }
        catch (Exception) { }
    }

    private async void OnExternalEdit(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || OwnerWindow is not { } owner) return;
        if (vm.IsReadOnly)
        {
            vm.ErrorMessage = "当前文件为只读，无法外部编辑。";
            return;
        }
        var dialog = new TextInputDialog("外部编辑器（system / vscode / zed / 自定义命令）", ExternalEditorService.DefaultEditorChoice());
        var choice = await dialog.ShowDialog<string?>(owner);
        if (string.IsNullOrWhiteSpace(choice)) return;
        await vm.StartExternalEditAsync(choice);
    }

    private void OnSelectRequested(int start, int length)
    {
        EditorBox.SelectionStart = start;
        EditorBox.SelectionEnd = start + length;
        EditorBox.CaretIndex = start + length;
        EditorBox.Focus();
    }

    private void OnCaretRequested(int index)
    {
        EditorBox.CaretIndex = index;
        EditorBox.SelectionStart = index;
        EditorBox.SelectionEnd = index;
        EditorBox.Focus();
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.CaretIndexProperty ||
            e.Property == TextBox.SelectionStartProperty ||
            e.Property == TextBox.SelectionEndProperty)
            UpdateViewModelCaret();
        if (e.Property == TextBox.CaretIndexProperty ||
            e.Property == TextBox.SelectionStartProperty ||
            e.Property == TextBox.SelectionEndProperty ||
            e.Property == TextBox.TextProperty ||
            e.Property == TextBox.TextWrappingProperty ||
            e.Property == TextBox.LineHeightProperty)
            UpdateEditorChrome();
    }

    private void UpdateViewModelCaret() =>
        _viewModel?.UpdateCaret(EditorBox.CaretIndex, EditorBox.SelectionStart, EditorBox.SelectionEnd);
}
