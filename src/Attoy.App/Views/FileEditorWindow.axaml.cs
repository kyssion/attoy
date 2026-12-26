using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class FileEditorWindow : Window
{
    private FileEditorViewModel? _viewModel;
    private ExternalEditorSession? _externalSession;
    private CancellationTokenSource? _externalCts;

    public FileEditorWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        EditorBox.PropertyChanged += OnEditorPropertyChanged;
        Closed += (_, _) => StopExternalSession();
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

    private async void OnDiffRequested(DiffResult diff)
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

    private async void OnMarkdownPreview(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm) return;
        try
        {
            var preview = new MarkdownPreviewWindow
            {
                DataContext = new MarkdownPreviewViewModel(vm.FileName, vm.Text),
            };
            await preview.ShowDialog(this);
        }
        catch (Exception) { }
    }

    private async void OnExternalEdit(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm) return;
        if (vm.IsReadOnly)
        {
            vm.ErrorMessage = "当前文件为只读，无法外部编辑。";
            return;
        }
        var dialog = new TextInputDialog("外部编辑器（system / vscode / zed / 自定义命令）", ExternalEditorService.DefaultEditorChoice());
        var choice = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(choice)) return;
        try
        {
            if (vm.IsDirty)
            {
                await vm.SaveAsync();
                if (vm.HasError) return;
            }
            StopExternalSession();
            var session = await vm.StageExternalAsync();
            _externalSession = session;
            _externalCts = new CancellationTokenSource();
            await ExternalEditorService.LaunchAsync(choice, session.TempFilePath);
            vm.StatusMessage = $"外部编辑器已启动（{choice.Trim()}），正在监视临时文件…";
            _ = MonitorExternalAsync(vm, session, _externalCts.Token);
        }
        catch (Exception ex)
        {
            StopExternalSession();
            vm.ErrorMessage = "启动外部编辑失败：" + ex.Message;
        }
    }

    private static async Task MonitorExternalAsync(FileEditorViewModel vm, ExternalEditorSession session, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!await session.WaitForChangeAsync(TimeSpan.FromMilliseconds(300), token)) continue;
                var result = await session.ApplyAsync(force: false, token);
                if (result.Kind == ExternalApplyKind.Applied)
                {
                    await vm.LoadAsync();
                    vm.StatusMessage = result.Message;
                }
                else if (result.Kind == ExternalApplyKind.Conflict)
                {
                    vm.ErrorMessage = "外部编辑冲突：" + result.Message + " 可使用“重新载入”或“强制覆盖”处理。";
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            vm.ErrorMessage = "外部编辑监视失败：" + ex.Message;
        }
    }

    private void StopExternalSession()
    {
        try { _externalCts?.Cancel(); } catch (Exception) { }
        _externalCts?.Dispose();
        _externalCts = null;
        _externalSession?.Dispose();
        _externalSession = null;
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
