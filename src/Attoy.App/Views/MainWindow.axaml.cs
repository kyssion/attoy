using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Attoy.App.ViewModels;
using Avalonia;
using Attoy.App.Services;
using Avalonia.Media;

namespace Attoy.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Loaded += (_, _) => ApplyMenuMnemonics();
        AttachedToVisualTree += (_, _) =>
        {
            LocalizationManager.Instance.PropertyChanged += OnLocalizationChanged;
            ApplyMenuMnemonics();
        };
        DetachedFromVisualTree += (_, _) => LocalizationManager.Instance.PropertyChanged -= OnLocalizationChanged;
    }

    private void OnLocalizationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => ApplyMenuMnemonics();

    private void ApplyMenuMnemonics()
    {
        // Add explicit access-key markers for top-level and common submenu commands.
        var menu = this.FindControl<Menu>("MainMenu");
        if (menu is null) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Header is string header && !header.StartsWith('_') && !header.Contains("(_", StringComparison.Ordinal))
                item.Header = "_" + header;
            foreach (var sub in item.Items.OfType<MenuItem>())
            {
                if (sub.Header is string subHeader && !subHeader.StartsWith('_') && !subHeader.Contains("(_", StringComparison.Ordinal))
                    sub.Header = "_" + subHeader;
            }
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.IsAppLocked)
        {
            if (e.Key == Key.Enter)
            {
                vm.TryUnlockApp(AppLockPassword.Text ?? string.Empty);
                AppLockPassword.Text = string.Empty;
                e.Handled = true;
            }
            return;
        }
        if (vm.IsCommandPaletteOpen)
        {
            if (e.Key == Key.Escape)
            {
                vm.CloseCommandPalette();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                vm.ExecuteSelectedPaletteItem();
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                vm.MovePaletteSelection(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                vm.MovePaletteSelection(-1);
                e.Handled = true;
            }
            return;
        }

        if (vm.HandleCommandShortcut(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            if (e.Key == Key.P) Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("PaletteSearch")?.Focus());
            return;
        }

        var primary = OperatingSystem.IsMacOS()
            ? (e.KeyModifiers & KeyModifiers.Meta) != 0
            : (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var control = (e.KeyModifiers & KeyModifiers.Control) != 0;

        if (primary && shift && e.Key == Key.P)
        {
            vm.OpenCommandPalette();
            e.Handled = true;
            Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("PaletteSearch")?.Focus());
            return;
        }
        if (primary && shift && e.Key == Key.T)
        {
            vm.NewLocalTerminalShortcut();
            e.Handled = true;
            return;
        }
        if (primary && shift && e.Key == Key.L)
        {
            vm.LockAppShortcut();
            e.Handled = true;
            return;
        }
        if (primary && shift && e.Key == Key.M)
        {
            vm.ToggleMaximizeShortcut();
            e.Handled = true;
            return;
        }
        if (primary && e.Key == Key.W)
        {
            vm.CloseTabShortcut();
            e.Handled = true;
            return;
        }
        if (control && e.Key == Key.Tab)
        {
            if (shift) vm.PreviousTabShortcut();
            else vm.NextTabShortcut();
            e.Handled = true;
            return;
        }
        if (primary && e.Key is >= Key.D1 and <= Key.D9)
        {
            var index = e.Key - Key.D1 + 1;
            if (vm.SelectTabShortcut(index)) e.Handled = true;
            return;
        }
    }


    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private bool _sidePanelHeaderDragging;
    private Point _sidePanelHeaderStart;
    private string? _sidePanelHeaderSide;

    private void OnSidePanelHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control) return;
        _sidePanelHeaderDragging = true;
        _sidePanelHeaderStart = e.GetPosition(this);
        _sidePanelHeaderSide = control.Tag as string;
    }

    private void OnSidePanelHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_sidePanelHeaderDragging) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _sidePanelHeaderDragging = false; return; }
        var current = e.GetPosition(this);
        var delta = current.X - _sidePanelHeaderStart.X;
        if (!PanelDragGestures.ShouldDetach(_sidePanelHeaderSide, delta)) return;
        _sidePanelHeaderDragging = false;
        _sidePanelHeaderSide = null;
        Vm?.DetachSidePanelCommand.Execute(null);
    }

    private void OnSidePanelHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _sidePanelHeaderDragging = false;
        _sidePanelHeaderSide = null;
    }

    private static readonly DataFormat<string> WindowToolbarDragFormat = DataFormat.CreateInProcessFormat<string>("attoy-window-toolbar-item");
    private ToolbarItemState? _windowToolbarDragItem;
    private Point _windowToolbarPressPoint;
    private PointerPressedEventArgs? _windowToolbarPressArgs;

    private void OnWindowToolbarItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ToolbarItemState item }) Vm?.ExecuteWindowToolbarItem(item.Id);
    }

    private void OnWindowToolbarItemPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: ToolbarItemState item } control) return;
        if (e.GetCurrentPoint(control).Properties.IsRightButtonPressed && Vm is { } vm)
        {
            ShowWindowToolbarContextMenu(control, item, vm.Workspace.Toolbar);
            e.Handled = true;
            return;
        }
        _windowToolbarDragItem = item;
        _windowToolbarPressPoint = e.GetPosition(this);
        _windowToolbarPressArgs = e;
    }

    private void ShowWindowToolbarContextMenu(Control control, ToolbarItemState item, ToolbarDockController toolbar)
    {
        var menu = new ContextMenu();
        foreach (var zone in ToolbarDockController.Zones)
        {
            var copy = zone;
            var entry = new MenuItem { Header = Localization.FormatCurrent("toolbar.move_to_zone_format", "移动到区域：{0}", zone), IsChecked = item.Zone == zone };
            entry.Click += (_, _) => toolbar.Move(item.Id, copy);
            menu.Items.Add(entry);
        }
        var hide = new MenuItem { Header = Localization.TCurrent("toolbar.hide_button", "隐藏此按钮") };
        hide.Click += (_, _) => toolbar.Hide(item.Id);
        menu.Items.Add(hide);
        var reset = new MenuItem { Header = Localization.TCurrent("toolbar.reset_layout", "恢复默认工具栏布局") };
        reset.Click += (_, _) => toolbar.Reset();
        menu.Items.Add(reset);
        control.ContextMenu = menu;
        menu.Open(control);
    }

    private async void OnWindowToolbarItemPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_windowToolbarDragItem is null || _windowToolbarPressArgs is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _windowToolbarDragItem = null; return; }
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _windowToolbarPressPoint.X) < 8 && Math.Abs(point.Y - _windowToolbarPressPoint.Y) < 8) return;
        var item = _windowToolbarDragItem;
        _windowToolbarDragItem = null;
        var args = _windowToolbarPressArgs;
        _windowToolbarPressArgs = null;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(WindowToolbarDragFormat, item.Id));
            await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);
        }
        catch (Exception) { }
    }

    private void OnWindowToolbarDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(WindowToolbarDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowToolbarDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(WindowToolbarDragFormat) is not { Length: > 0 } id || Vm is not { } vm) return;
        var zone = (sender as Control)?.Tag as string ?? "top-left";
        if (!vm.Workspace.Toolbar.Move(id, zone))
            vm.Workspace.ReportToolbarError(vm.Workspace.Toolbar.LastError.Length > 0 ? vm.Workspace.Toolbar.LastError : "无法移动到该区域。");
        e.Handled = true;
    }

    private void OnToastPressed(object? sender, PointerPressedEventArgs e) => Vm?.FocusNotificationTarget();

    private void OnMenuNewTab(object? sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ShowNewTabPickerAsync(); }
    private void OnMenuNewLocal(object? sender, RoutedEventArgs e) => Vm?.NewLocalTerminalShortcut();
    private void OnMenuNewWindow(object? sender, RoutedEventArgs e) => Vm?.RequestNewWindow();
    private void OnMenuSettings(object? sender, RoutedEventArgs e) => Vm?.SelectCommand.Execute("settings");
    private void OnMenuExit(object? sender, RoutedEventArgs e)
    {
        if (Vm is { HasExitHandler: true } vm) vm.RequestExit();
        else Close();
    }
    private void OnMenuSplitColumns(object? sender, RoutedEventArgs e) => Vm?.SplitShortcut(rows: false);
    private void OnMenuSplitRows(object? sender, RoutedEventArgs e) => Vm?.SplitShortcut(rows: true);
    private void OnMenuToggleMaximize(object? sender, RoutedEventArgs e) => Vm?.ToggleMaximizeShortcut();
    private void OnMenuToggleBroadcast(object? sender, RoutedEventArgs e) => Vm?.ToggleBroadcastInput();
    private void OnMenuToggleLock(object? sender, RoutedEventArgs e) => Vm?.ToggleSelectedTabLocked();
    private void OnMenuCloseOthers(object? sender, RoutedEventArgs e) => Vm?.CloseOtherTabs();
    private void OnMenuCloseRight(object? sender, RoutedEventArgs e) => Vm?.CloseTabsToRight();
    private void OnMenuCloseTab(object? sender, RoutedEventArgs e) => Vm?.CloseTabShortcut();
    private void OnMenuPalette(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.OpenCommandPalette();
        Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("PaletteSearch")?.Focus());
    }
    private void OnMenuToggleTheme(object? sender, RoutedEventArgs e) => Vm?.ToggleThemeCommand.Execute(null);
    private void OnMenuNextTab(object? sender, RoutedEventArgs e) => Vm?.NextTabShortcut();
    private void OnMenuPreviousTab(object? sender, RoutedEventArgs e) => Vm?.PreviousTabShortcut();
    private void OnMenuLockApp(object? sender, RoutedEventArgs e) => Vm?.LockAppShortcut();
    private void OnMenuAbout(object? sender, RoutedEventArgs e) =>
        Vm?.ShowToast("关于 Attoy", $"Attoy {Vm.Version} · .NET 10 / Avalonia 12");

    private void OnUnlockAppClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        vm.TryUnlockApp(AppLockPassword.Text ?? string.Empty);
        AppLockPassword.Text = string.Empty;
    }
}
