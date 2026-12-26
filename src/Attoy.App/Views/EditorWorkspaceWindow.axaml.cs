using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class EditorWorkspaceWindow : Window
{
    private bool _forceClose;

    public EditorWorkspaceWindow()
    {
        InitializeComponent();
        Closing += async (_, e) =>
        {
            if (_forceClose || DataContext is not EditorWorkspaceViewModel vm || vm.DirtyCount == 0) return;
            e.Cancel = true;
            var confirm = new ConfirmDialog("未保存修改", $"有 {vm.DirtyCount} 个标签存在未保存修改，确认放弃并关闭？", "放弃并关闭", "继续编辑");
            if (await confirm.ShowDialog<bool>(this))
            {
                _forceClose = true;
                Close();
            }
        };
        Closed += (_, _) =>
        {
            if (DataContext is EditorWorkspaceViewModel vm) vm.Dispose();
        };
    }

    private EditorWorkspaceViewModel? ViewModel => DataContext as EditorWorkspaceViewModel;

    private async void OnCloseTab(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FileEditorViewModel editor }) await CloseTabAsync(editor);
    }

    private async void OnCloseSelectedTab(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedEditor is { } editor) await CloseTabAsync(editor);
    }

    private async Task CloseTabAsync(FileEditorViewModel editor)
    {
        if (ViewModel is not { } vm) return;
        if (editor.IsDirty)
        {
            var confirm = new ConfirmDialog("未保存修改", $"「{editor.FileName}」有未保存的修改，确认放弃并关闭？", "放弃并关闭", "继续编辑");
            if (!await confirm.ShowDialog<bool>(this)) return;
        }
        vm.CloseEditor(editor);
        if (!vm.HasEditors) Close();
    }
}
