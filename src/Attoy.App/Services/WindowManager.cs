using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Attoy.App.ViewModels;
using Attoy.App.Views;

namespace Attoy.App.Services;

/// <summary>
/// Owns every Attoy window in the primary process: session-aware first window,
/// multi-window support, close-to-tray, window bounds memory, tray menu, global
/// hotkey and external launch-argument routing.
/// </summary>
public sealed class WindowManager : IDisposable
{
    private sealed class WindowEntry
    {
        public required MainWindow Window { get; init; }
        public required MainWindowViewModel ViewModel { get; init; }
        public required bool OwnsSessionState { get; init; }
    }

    private readonly AppServices _services;
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly List<WindowEntry> _windows = [];
    private readonly List<NotesWindow> _noteWindows = [];
    private readonly GlobalHotkeyService _hotkeys = new();
    private TrayIcon? _tray;
    private bool _shuttingDown;
    private bool _disposed;
    private bool _hotkeyRefreshQueued;
    private int _activeSessionCount;
    private IDisposable? _sessionEventSubscription;

    public WindowManager(AppServices services, IClassicDesktopStyleApplicationLifetime desktop)
    {
        _services = services;
        _desktop = desktop;
        _desktop.ShutdownRequested += (_, _) => Dispose();
        _tray = CreateTray();
        _sessionEventSubscription = _services.Events.Subscribe<AppSessionEvent>(evt =>
        {
            if (evt.Kind == "opened") _activeSessionCount++;
            else if (evt.Kind == "closed") _activeSessionCount = Math.Max(0, _activeSessionCount - 1);
            Dispatcher.UIThread.Post(UpdateTrayStatus);
        });
        RefreshIntegrationSettings();
    }

    public MainWindowViewModel? LastViewModel => _windows.LastOrDefault()?.ViewModel;
    public int WindowCount => _windows.Count;

    public void OpenInitial(AppLaunchOptions launch) => OpenWindow(launch, ownsSessionState: true);

    public WindowEntryView OpenNewWindow(AppLaunchOptions? launch = null) =>
        OpenWindow(launch ?? new AppLaunchOptions(), ownsSessionState: false);

    private static void LogWindowEvent(string message)
    {
        var path = Environment.GetEnvironmentVariable("ATTOY_WINDOW_LOG");
        if (string.IsNullOrWhiteSpace(path)) return;
        try { File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch (Exception) { }
    }

    public readonly record struct WindowEntryView(MainWindow Window, MainWindowViewModel ViewModel);

    private WindowEntryView OpenWindow(AppLaunchOptions launch, bool ownsSessionState)
    {
        var vm = new MainWindowViewModel(_services, launch, ownsSessionState: ownsSessionState);
        var window = new MainWindow { DataContext = vm };
        ApplyWindowState(window);
        var entry = new WindowEntry { Window = window, ViewModel = vm, OwnsSessionState = ownsSessionState };
        _windows.Add(entry);
        vm.NewWindowRequested += () => Dispatcher.UIThread.Post(() => OpenWindow(new AppLaunchOptions(), ownsSessionState: false));
        vm.NotesWindowRequested += page => Dispatcher.UIThread.Post(() => OpenNotesWindow(page));
        vm.ExitRequested += () => Dispatcher.UIThread.Post(ExitApplication);
        vm.MoveTabToNewWindowRequested += state => Dispatcher.UIThread.Post(() =>
        {
            var opened = OpenWindow(new AppLaunchOptions(), ownsSessionState: false);
            _ = opened.ViewModel.ApplySessionStateAsync(new SessionState([state], 0));
            LogWindowEvent($"moved tab to new window count={_windows.Count}");
        });
        vm.IntegrationSettingsChanged += RefreshIntegrationSettings;
        window.Closing += (_, args) => OnWindowClosing(entry, args);
        window.Closed += (_, _) => OnWindowClosed(entry);
        vm.AttachWindow(window);
        if (_desktop.MainWindow is null) _desktop.MainWindow = window;
        window.Show();
        LogWindowEvent($"open window count={_windows.Count} ownsSession={ownsSessionState} page={vm.CurrentPageTitle}");
        var maximized = ReadBool("window_maximized", false);
        if (maximized) window.WindowState = WindowState.Maximized;
        if (!string.IsNullOrWhiteSpace(launch.Error)) vm.ShowToast(Localization.TCurrent("i18n.service.window.launch_args_title"), launch.Error!);
        return new WindowEntryView(window, vm);
    }

    public NotesWindow OpenNotesWindow(NotesPanelViewModel page)
    {
        var existing = _noteWindows.FirstOrDefault(window => window.IsVisible && ReferenceEquals(window.ViewModel, page));
        if (existing is not null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            existing.Focus();
            return existing;
        }
        var notesWindow = new NotesWindow(page);
        _noteWindows.Add(notesWindow);
        notesWindow.Closed += (_, _) => _noteWindows.Remove(notesWindow);
        if (_desktop.MainWindow is { IsVisible: true } owner) notesWindow.Show(owner);
        else notesWindow.Show();
        LogWindowEvent("open notes window");
        return notesWindow;
    }

    private void ApplyWindowState(MainWindow window)
    {
        var width = Math.Clamp(ReadInt("window_width", 1180), 640, 10000);
        var height = Math.Clamp(ReadInt("window_height", 760), 480, 10000);
        window.Width = width;
        window.Height = height;
        var x = ReadInt("window_x", 0);
        var y = ReadInt("window_y", 0);
        if (x != 0 || y != 0)
        {
            var offset = _windows.Count * 28;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(x + offset, y + offset);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void OnWindowClosing(WindowEntry entry, WindowClosingEventArgs args)
    {
        SaveWindowState(entry.Window);
        if (_shuttingDown) return;
        if (ReadBool("close_to_tray", false) && ReadBool("tray_enabled", true) && _tray is not null)
        {
            args.Cancel = true;
            entry.Window.Hide();
            _tray.IsVisible = true;
            LogWindowEvent("close-to-tray hide");
        }
    }

    private void OnWindowClosed(WindowEntry entry)
    {
        if (!_windows.Remove(entry)) return;
        LogWindowEvent($"window closed remaining={_windows.Count}");
        entry.ViewModel.Dispose();
        if (!_shuttingDown && _windows.Count == 0)
            _desktop.Shutdown(0);
    }

    private void SaveWindowState(Window window)
    {
        try
        {
            var state = window.WindowState;
            _services.Settings.Set("window_maximized", state == WindowState.Maximized);
            if (state == WindowState.Normal)
            {
                var width = (int)Math.Round(window.Bounds.Width > 0 ? window.Bounds.Width : window.Width);
                var height = (int)Math.Round(window.Bounds.Height > 0 ? window.Bounds.Height : window.Height);
                _services.Settings.Set("window_width", Math.Clamp(width, 640, 10000));
                _services.Settings.Set("window_height", Math.Clamp(height, 480, 10000));
                _services.Settings.Set("window_x", Math.Clamp(window.Position.X, -20000, 20000));
                _services.Settings.Set("window_y", Math.Clamp(window.Position.Y, -20000, 20000));
            }
        }
        catch (Exception)
        {
            // Window geometry persistence is best effort.
        }
    }

    /// <summary>Handles args forwarded from a second process invocation.</summary>
    public void HandleExternalArgs(IReadOnlyList<string> args)
    {
        if (_shuttingDown) return;
        var launch = AppLaunchOptions.Parse(args);
        LogWindowEvent($"external args=[{string.Join(' ', args)}] new={launch.NewWindow} reuse={launch.ReuseWindow}");
        if (launch.NewWindow)
        {
            OpenWindow(launch, ownsSessionState: false);
            return;
        }
        var hasWork = launch.QuickConnect is not null || launch.Directory is not null ||
                      launch.LocalShell is not null || launch.Command is not null ||
                      !string.IsNullOrWhiteSpace(launch.StartPage) || !string.IsNullOrWhiteSpace(launch.Error);
        if (launch.ReuseWindow)
        {
            if (_windows.Count == 0)
            {
                OpenInitial(launch);
                return;
            }
            ShowLastWindow();
            _windows.Last().ViewModel.ApplyLaunchOptions(launch);
            LogWindowEvent($"reused window count={_windows.Count}");
            return;
        }
        if (!hasWork)
        {
            LogWindowEvent("focus existing window");
            ShowLastWindow();
            return;
        }
        OpenWindow(launch, ownsSessionState: false);
    }

    private void ShowLastWindow()
    {
        var entry = _windows.LastOrDefault(candidate => candidate.Window.IsVisible) ??
                    _windows.LastOrDefault();
        if (entry is null)
        {
            OpenWindow(new AppLaunchOptions(), ownsSessionState: false);
            return;
        }
        if (!entry.Window.IsVisible) entry.Window.Show();
        if (entry.Window.WindowState == WindowState.Minimized)
            entry.Window.WindowState = WindowState.Normal;
        entry.Window.Activate();
        entry.Window.Focus();
        LogWindowEvent("show/focus window");
        _windows.Remove(entry);
        _windows.Add(entry);
    }

    private void ExitApplication()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        foreach (var notesWindow in _noteWindows.ToList()) { try { notesWindow.CloseForShutdown(); } catch (Exception) { } }
        _noteWindows.Clear();
        foreach (var entry in _windows.ToList()) SaveWindowState(entry.Window);
        _desktop.Shutdown(0);
        Dispose();
    }

    public void UpdateTrayStatus()
    {
        if (_tray is null) return;
        try
        {
            var show = _services.Settings.GetBool("tray_show_status");
            _tray.ToolTipText = show ? Localization.FormatCurrent("i18n.service.window.tray_status", AppVersion.Value, _activeSessionCount) : "Attoy";
        }
        catch (Exception) { }
    }

    private TrayIcon? CreateTray()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://attoy/Assets/attoy.png"));
            var tray = new TrayIcon
            {
                Icon = new WindowIcon(stream),
                ToolTipText = "Attoy",
                IsVisible = ReadBool("tray_enabled", true),
            };
            var menu = new NativeMenu();
            var show = new NativeMenuItem(Localization.TCurrent("i18n.service.window.tray_show"));
            show.Click += (_, _) => Dispatcher.UIThread.Post(ShowLastWindow);
            menu.Add(show);
            var newTab = new NativeMenuItem(Localization.TCurrent("i18n.service.window.tray_new_tab"));
            newTab.Click += (_, _) =>
            {
                Dispatcher.UIThread.Post(ShowLastWindow);
                Dispatcher.UIThread.Post(() => _ = LastViewModel?.ShowNewTabPickerAsync());
            };
            menu.Add(newTab);
            var newWindow = new NativeMenuItem(Localization.TCurrent("i18n.service.window.tray_new_window"));
            newWindow.Click += (_, _) => Dispatcher.UIThread.Post(() => OpenWindow(new AppLaunchOptions(), ownsSessionState: false));
            menu.Add(newWindow);
            var settings = new NativeMenuItem(Localization.TCurrent("i18n.service.window.tray_settings"));
            settings.Click += (_, _) =>
            {
                Dispatcher.UIThread.Post(ShowLastWindow);
                Dispatcher.UIThread.Post(() => LastViewModel?.SelectCommand.Execute("settings"));
            };
            menu.Add(settings);
            var lockApp = new NativeMenuItem(Localization.TCurrent("i18n.service.window.tray_lock"));
            lockApp.Click += (_, _) =>
            {
                Dispatcher.UIThread.Post(ShowLastWindow);
                Dispatcher.UIThread.Post(() => LastViewModel?.LockAppShortcut());
            };
            menu.Add(lockApp);
            menu.Add(new NativeMenuItemSeparator());
            var exit = new NativeMenuItem(Localization.TCurrent("i18n.service.window.tray_exit"));
            exit.Click += (_, _) => Dispatcher.UIThread.Post(ExitApplication);
            menu.Add(exit);
            tray.Menu = menu;
            UpdateTrayStatus();
            tray.Clicked += (_, _) => Dispatcher.UIThread.Post(ShowLastWindow);
            LogWindowEvent("tray created");
            var app = Application.Current;
            if (app is not null)
            {
                var icons = TrayIcon.GetIcons(app) ?? new TrayIcons();
                icons.Add(tray);
                TrayIcon.SetIcons(app, icons);
            }
            return tray;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void RefreshIntegrationSettings()
    {
        if (_disposed) return;
        if (_tray is not null)
        {
            try { _tray.IsVisible = ReadBool("tray_enabled", true); } catch (Exception) { }
        }
        if (_hotkeyRefreshQueued) return;
        _hotkeyRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _hotkeyRefreshQueued = false;
            if (_disposed) return;
            var gesture = ReadString("global_hotkey_show");
            if (gesture == _hotkeys.RegisteredGesture) return;
            if (string.IsNullOrWhiteSpace(gesture)) _hotkeys.Unregister();
            else
            {
                var ok = _hotkeys.Register(gesture, () => Dispatcher.UIThread.Post(ShowLastWindow));
                LogWindowEvent($"global hotkey {gesture} registered={ok}");
            }
        });
    }

    private int ReadInt(string key, int fallback)
    {
        try { return _services.Settings.GetInt(key); }
        catch (Exception) { return fallback; }
    }

    private bool ReadBool(string key, bool fallback)
    {
        try { return _services.Settings.GetBool(key); }
        catch (Exception) { return fallback; }
    }

    private string ReadString(string key)
    {
        try { return _services.Settings.GetString(key); }
        catch (Exception) { return string.Empty; }
    }

    public void Dispose()
    {
        try { _sessionEventSubscription?.Dispose(); } catch (Exception) { }
        _sessionEventSubscription = null;
        if (_disposed) return;
        _disposed = true;
        _shuttingDown = true;
        foreach (var entry in _windows.ToList())
        {
            try { SaveWindowState(entry.Window); } catch (Exception) { }
            try { entry.ViewModel.Dispose(); } catch (Exception) { }
        }
        _windows.Clear();
        try { _hotkeys.Dispose(); } catch (Exception) { }
        if (_tray is not null)
        {
            try
            {
                var app = Application.Current;
                if (app is not null)
                {
                    var icons = TrayIcon.GetIcons(app);
                    icons?.Remove(_tray);
                    if (icons is not null) TrayIcon.SetIcons(app, icons);
                }
                _tray.Dispose();
            }
            catch (Exception) { }
            _tray = null;
        }
        try { SingleInstanceRuntime.Stop(); } catch (Exception) { }
        try { _services.Dispose(); } catch (Exception) { }
    }
}
