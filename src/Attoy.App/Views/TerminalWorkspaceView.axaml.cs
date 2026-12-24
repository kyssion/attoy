using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class TerminalWorkspaceView : UserControl
{
    private TerminalTabViewModel? _menuTab;

    public TerminalWorkspaceView()
    {
        InitializeComponent();
    }

    private TerminalWorkspaceViewModel? Workspace => DataContext as TerminalWorkspaceViewModel;

    private void OnCloseTab(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TerminalTabViewModel tab } && Workspace is { } workspace)
        {
            workspace.RequestCloseTab(tab);
            e.Handled = true;
        }
    }

    private void OnTabMenuOpened(object? sender, CancelEventArgs e)
    {
        _menuTab = (sender as ContextMenu)?.PlacementTarget is Control control
            ? control.DataContext as TerminalTabViewModel
            : null;
    }

    private async void OnRenameTabMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is null || Workspace is not { } workspace) return;
        workspace.SelectTab(_menuTab);
        await RenameSelectedAsync(workspace);
    }

    private async System.Threading.Tasks.Task RenameSelectedAsync(TerminalWorkspaceViewModel workspace)
    {
        if (workspace.SelectedSession is not { } session) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog("重命名标签（留空恢复默认）", session.CustomTitle ?? string.Empty);
        var result = await dialog.ShowDialog<string?>(owner);
        if (result is not null) workspace.RenameSelectedTab(result);
    }

    private void OnDuplicateTabMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is null || Workspace is not { } workspace) return;
        workspace.SelectTab(_menuTab);
        if (workspace.DuplicateSelectedTabCommand.CanExecute(null)) workspace.DuplicateSelectedTabCommand.Execute(null);
    }

    private void OnMoveLeftMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.MoveTab(_menuTab, -1);
    }

    private void OnMoveRightMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.MoveTab(_menuTab, 1);
    }

    private void OnCloseTabMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.RequestCloseTab(_menuTab);
    }
}
