using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class TerminalWorkspaceView : UserControl
{
    private TerminalTabViewModel? _menuTab;
    private static readonly DataFormat<TerminalTabViewModel> TabDragFormat =
        DataFormat.CreateInProcessFormat<TerminalTabViewModel>("attoy-tab");
    private TerminalTabViewModel? _pointerTab;
    private Point _pressPoint;
    private PointerPressedEventArgs? _pressArgs;
    private bool _dragStarted;
    private DispatcherTimer? _hoverTimer;
    private TerminalTabViewModel? _hoverTab;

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


    private void OnTabMenuOpened(object? sender, CancelEventArgs e) => CaptureMenuTab(sender);

    private void CaptureMenuTab(object? sender)
    {
        _menuTab = (sender as ContextMenu)?.PlacementTarget is Control control
            ? control.DataContext as TerminalTabViewModel
            : _menuTab;
    }

    private void OnTabDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: TerminalTabViewModel tab } && Workspace is { } workspace)
        {
            workspace.SelectTab(tab);
            if (workspace.DoubleClickAction == "rename")
            {
                _menuTab = tab;
                _ = RenameSelectedAsync(workspace);
            }
            e.Handled = true;
        }
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: TerminalTabViewModel tab })
        {
            _pointerTab = tab;
            _pressPoint = e.GetPosition(this);
            _pressArgs = e;
            _dragStarted = false;
        }
    }

    private async void OnTabPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pointerTab is null || _dragStarted) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _pressPoint.X) < 8 && Math.Abs(point.Y - _pressPoint.Y) < 8) return;
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed ||
            (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
        {
            _dragStarted = true;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(TabDragFormat, _pointerTab));
            try
            {
                if (_pressArgs is not null)
                    await DragDrop.DoDragDropAsync(_pressArgs, data, DragDropEffects.Move);
            }
            catch (Exception) { }
            _dragStarted = false;
            _pointerTab = null;
            _pressArgs = null;
        }
    }

    private void OnTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragStarted)
        {
            _pointerTab = null;
            _pressArgs = null;
        }
    }

    private void OnTabDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(TabDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTabDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(TabDragFormat) is not { } dragged || Workspace is not { } workspace) return;
        var target = (e.Source as Control)?.DataContext as TerminalTabViewModel;
        if (target is null && sender is Control { DataContext: TerminalWorkspaceViewModel workspaceVm })
            target = workspaceVm.SelectedTab;
        if (target is null) return;
        var targetIndex = workspace.Tabs.IndexOf(target);
        workspace.MoveTabTo(dragged, targetIndex);
        e.Handled = true;
    }

    private void OnTabPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: TerminalTabViewModel tab } && Workspace is { HoverSwitchTabs: true } workspace &&
            !ReferenceEquals(tab, workspace.SelectedTab))
        {
            _hoverTab = tab;
            _hoverTimer?.Stop();
            _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _hoverTimer.Tick += (_, _) =>
            {
                _hoverTimer?.Stop();
                if (_hoverTab is not null && ReferenceEquals(_hoverTab, tab)) workspace.SelectTab(tab);
            };
            _hoverTimer.Start();
        }
    }

    private void OnTabPointerExited(object? sender, PointerEventArgs e)
    {
        _hoverTimer?.Stop();
        _hoverTab = null;
    }

    private void OnMoveNewWindowMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.RequestMoveTabToNewWindow(_menuTab);
    }

    private void ApplyMenuTabColor(string? color)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.SetTabColor(_menuTab, color);
    }

    private void OnColorRedMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor("red");
    private void OnColorOrangeMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor("orange");
    private void OnColorGreenMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor("green");
    private void OnColorBlueMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor("blue");
    private void OnColorPurpleMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor("purple");
    private void OnColorGrayMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor("gray");
    private void OnColorClearMenu(object? sender, RoutedEventArgs e) => ApplyMenuTabColor(null);

    private void OnToggleLockMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace)
            workspace.SetTabLocked(_menuTab, !_menuTab.IsLocked);
    }

    private void OnCloseOthersMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.CloseOtherTabs(_menuTab);
    }

    private void OnCloseRightMenu(object? sender, RoutedEventArgs e)
    {
        if (_menuTab is not null && Workspace is { } workspace) workspace.CloseTabsToRight(_menuTab);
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
