using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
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
