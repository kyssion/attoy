using Attoy.App.Services;
using Attoy.Terminal;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void ApplyToastPosition()
    {
        var position = "top-right";
        try { position = _services.Settings.GetString("toast_position"); } catch (Exception) { }
        (ToastHorizontalAlignment, ToastVerticalAlignment, ToastMargin) = position switch
        {
            "top-left" => (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top, new Avalonia.Thickness(24, 92, 0, 0)),
            "top-center" => (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Top, new Avalonia.Thickness(0, 92, 0, 0)),
            "bottom-left" => (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Bottom, new Avalonia.Thickness(24, 0, 0, 32)),
            "bottom-center" => (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Bottom, new Avalonia.Thickness(0, 0, 0, 32)),
            "bottom-right" => (Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Bottom, new Avalonia.Thickness(0, 0, 24, 32)),
            _ => (Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Top, new Avalonia.Thickness(0, 92, 24, 0)),
        };
    }

    public void ShowToast(string title, string message)
    {
        ToastTitle = title;
        ToastText = message;
        IsToastVisible = true;
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess() == false) return;
        _toastTimer?.Stop();
        _toastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick -= OnToastTimerTick;
        _toastTimer.Tick += OnToastTimerTick;
        _toastTimer.Start();
    }

    private void OnToastTimerTick(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        IsToastVisible = false;
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer?.Stop();
        IsToastVisible = false;
    }

    private string ReadLanguage()
    {
        try { return Localization.Normalize(_services.Settings.GetString("language")); }
        catch (Exception) { return "zh-CN"; }
    }

    public void ApplyLanguage()
    {
        var language = ReadLanguage();
        foreach (var item in NavItems)
            item.Title = Localization.NavTitle(language, item.Id);
        _settingsPage.ApplyLanguage(language);
        var selectedId = NavItems.FirstOrDefault(item => item.IsSelected)?.Id;
        if (selectedId is not null)
            CurrentPageTitle = Localization.PageTitle(language, selectedId, CurrentPage.Title);
    }

    private void ApplyUserFontSize(double size)
    {
        var clamped = (int)Math.Clamp(Math.Round(size), 9, 28);
        try
        {
            _services.Settings.Set("terminal_font_size", clamped);
            _terminalWorkspace.Preferences = TerminalPreferences.FromSettings(_services.Settings);
            _settingsPage.RefreshFromSettings();
        }
        catch (Exception) { }
    }

    private void ApplyTerminalPreferences()
    {
        _terminalWorkspace.Preferences = TerminalPreferences.FromSettings(_services.Settings);
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = IsDarkTheme ? "light" : "dark";
        try
        {
            _services.Settings.Set("theme", next);
            ApplyTheme(next);
            _settingsPage.SyncTheme();
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            // Leave the current theme in place if the setting cannot be saved.
        }
    }

    private void ApplySavedTheme()
    {
        string stored;
        try { stored = _services.Settings.GetString("theme"); }
        catch (Exception) { stored = "system"; }
        ApplyTheme(stored);
    }

    private void ApplyTheme(string value)
    {
        var variant = value switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        IsDarkTheme = value == "dark";
        if (Application.Current is { } app)
            app.RequestedThemeVariant = variant;
        ApplyTerminalScheme();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => ApplyTerminalScheme();

    private bool IsDarkLook()
    {
        string stored;
        try { stored = _services.Settings.GetString("theme"); }
        catch (Exception) { stored = "system"; }
        return stored switch
        {
            "dark" => true,
            "light" => false,
            _ => Application.Current?.ActualThemeVariant != ThemeVariant.Light,
        };
    }

    private string ReadSettingOrEmpty(string key)
    {
        try { return _services.Settings.GetString(key); }
        catch (Exception) { return string.Empty; }
    }

    /// <summary>Resolves the terminal scheme from the current look and shared scheme settings.</summary>
    private void ApplyTerminalScheme()
    {
        if (_terminalWorkspace is null) return;
        var darkLook = IsDarkLook();
        var schemeId = darkLook
            ? ReadSettingOrEmpty("terminal_scheme_dark")
            : ReadSettingOrEmpty("terminal_scheme_light");
        _terminalWorkspace.ColorScheme = TerminalSchemes.Resolve(schemeId, darkLook);
    }
}
