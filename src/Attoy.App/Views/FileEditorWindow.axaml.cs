using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;

namespace Attoy.App.Views;

public partial class FileEditorWindow : Window
{
    private FileEditorViewModel? _viewModel;

    public FileEditorWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        EditorBox.PropertyChanged += OnEditorPropertyChanged;
        Closing += async (_, e) =>
        {
            if (DataContext is not FileEditorViewModel { IsDirty: true } vm) return;
            e.Cancel = true;
            var confirm = new ConfirmDialog("未保存修改", $"「{vm.FileName}」有未保存的修改，确认放弃并关闭？", "放弃并关闭", "继续编辑");
            if (await confirm.ShowDialog<bool>(this)) Close();
        };
    }

    private void AttachViewModel()
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= Close;
            _viewModel.SelectRequested -= OnSelectRequested;
            _viewModel.CaretRequested -= OnCaretRequested;
            _viewModel.DiffRequested -= OnDiffRequested;
        }
        _viewModel = DataContext as FileEditorViewModel;
        if (_viewModel is null) return;
        _viewModel.CloseRequested += Close;
        _viewModel.SelectRequested += OnSelectRequested;
        _viewModel.CaretRequested += OnCaretRequested;
        _viewModel.DiffRequested += OnDiffRequested;
        UpdateViewModelCaret();
    }

    private async void OnDiffRequested(Attoy.App.Services.DiffResult diff)
    {
        try
        {
            var window = new FileDiffWindow
            {
                DataContext = new FileDiffViewModel(diff, _viewModel?.FileName ?? string.Empty),
            };
            await window.ShowDialog(this);
        }
        catch (Exception) { }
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
