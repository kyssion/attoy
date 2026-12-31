using Attoy.App.Services;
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
            var confirm = new ConfirmDialog(
                Localization.TCurrent("i18n.view.editor_workspace_unsaved_changes_title"),
                Localization.FormatCurrent("i18n.view.editor_workspace_unsaved_tabs_message_format", vm.DirtyCount),
                Localization.TCurrent("i18n.view.editor_workspace_discard_and_close"),
                Localization.TCurrent("i18n.view.editor_workspace_continue_editing"));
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
            var confirm = new ConfirmDialog(
                Localization.TCurrent("i18n.view.editor_workspace_unsaved_changes_title"),
                Localization.FormatCurrent("i18n.view.editor_workspace_unsaved_file_message_format", editor.FileName),
                Localization.TCurrent("i18n.view.editor_workspace_discard_and_close"),
                Localization.TCurrent("i18n.view.editor_workspace_continue_editing"));
            if (!await confirm.ShowDialog<bool>(this)) return;
        }
        vm.CloseEditor(editor);
        if (!vm.HasEditors) Close();
    }
}
