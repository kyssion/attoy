using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class FileEditorView : UserControl
{
    private FileEditorViewModel? _viewModel;

    public FileEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        EditorBox.PropertyChanged += OnEditorPropertyChanged;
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
                DataContext = new MarkdownPreviewViewModel(vm.FileName, vm.Text),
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
    }

    private void UpdateViewModelCaret() =>
        _viewModel?.UpdateCaret(EditorBox.CaretIndex, EditorBox.SelectionStart, EditorBox.SelectionEnd);
}
