using Attoy.App.Services;
using Attoy.Terminal;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _uiFontFamily = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private double _uiFontSize = 13;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _logoColor = "#2563EB";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private double _logoSize = 30;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private double _uiCornerRadius = 8;
    public FontFamily? UiFontFamilyValue => string.IsNullOrWhiteSpace(UiFontFamily) ? null : new FontFamily(UiFontFamily);
    public IBrush LogoBrush => new SolidColorBrush(Color.TryParse(LogoColor, out var color) ? color : Color.Parse("#2563EB"));
    public CornerRadius UiCornerRadiusValue => new(Math.Clamp(UiCornerRadius, 0, 20));

    partial void OnUiFontFamilyChanged(string value) => OnPropertyChanged(nameof(UiFontFamilyValue));
    partial void OnLogoColorChanged(string value) => OnPropertyChanged(nameof(LogoBrush));
    partial void OnUiCornerRadiusChanged(double value) => OnPropertyChanged(nameof(UiCornerRadiusValue));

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
        LocalizationManager.Instance.SetLanguage(language);
        foreach (var item in NavItems)
            item.Title = Localization.NavTitle(language, item.Id);
        _settingsPage.ApplyLanguage(language);
        var selectedId = NavItems.FirstOrDefault(item => item.IsSelected)?.Id;
        if (selectedId is not null)
            CurrentPageTitle = Localization.PageTitle(language, selectedId, CurrentPage.Title);
        ActiveSidePanelSideLabel = Localization.FormatCurrent("main.side_panel.dock_format", "停靠：{0}", ActiveSidePanelSide);
        TaskCenter?.NotifyLocalizationChanged();
        UpdateWindowTitle();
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
        try { _terminalWorkspace.ShowLatency = _services.Settings.GetBool("show_terminal_rtt"); }
        catch (Exception) { }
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
        ApplyUiAppearance();
    }

    public void ApplyAppearanceSettings()
    {
        ApplySavedTheme();
        ApplyTerminalPreferences();
    }

    private void ApplyUiAppearance()
    {
        try
        {
            UiFontFamily = _services.Settings.GetString("ui_font_family")?.Trim() ?? string.Empty;
            UiFontSize = Math.Clamp(_services.Settings.GetInt("ui_font_size"), 10, 20);
            UiCornerRadius = Math.Clamp(_services.Settings.GetInt("theme_corner_radius"), 0, 20);
            LogoColor = _services.Settings.GetString("logo_color");
            LogoSize = Math.Clamp(_services.Settings.GetInt("logo_size"), 18, 48);
            var custom = ThemeCatalog.LoadCustomThemes(_services.Settings);
            var customActive = _services.Settings.GetString("custom_theme_active");
            AppTheme? active = string.IsNullOrEmpty(customActive) ? null : custom.FirstOrDefault(theme => theme.Id == customActive);
            if (active is null && _services.Settings.GetBool("follow_terminal_scheme"))
            {
                var scheme = ResolveTerminalScheme(IsDarkLook(), custom);
                active = ThemeCatalog.FromTerminalScheme(scheme, scheme.Name, scheme.Id);
            }
            if (Application.Current is { } app)
            {
                app.Resources["ControlCornerRadius"] = new CornerRadius(UiCornerRadius);
                app.Resources["OverlayCornerRadius"] = new CornerRadius(UiCornerRadius);
            }
            ApplyUiPalette(active?.Ui);
        }
        catch (Exception)
        {
            ApplyUiPalette(null);
        }
    }

    internal static readonly IReadOnlyDictionary<string, string> UiResourceKeyMap = new Dictionary<string, string>
    {
        ["SystemControlBackgroundBaseLowBrush"] = "Background",
        ["SystemControlBackgroundAltHighBrush"] = "Background",
        ["SystemControlBackgroundChromeMediumLowBrush"] = "Panel",
        ["SystemControlBackgroundChromeMediumBrush"] = "Panel",
        ["SystemControlForegroundBaseHighBrush"] = "Foreground",
        ["SystemControlForegroundBaseMediumBrush"] = "Secondary",
        ["SystemControlForegroundBaseLowBrush"] = "Border",
        ["SystemControlHighlightAccentBrush"] = "Accent",
        ["SystemControlHighlightListLowBrush"] = "Hover",
        ["SystemControlHighlightListMediumBrush"] = "Pressed",
        ["SystemControlBackgroundListLowBrush"] = "TabInactive",
        ["SystemControlBackgroundListMediumBrush"] = "TabActive",
    };

    internal static void ApplyUiPalette(UiThemePalette? palette)
    {
        var app = Application.Current;
        if (app is null) return;
        if (palette is null)
        {
            foreach (var key in UiResourceKeyMap.Keys) app.Resources.Remove(key);
            return;
        }
        string Field(string name) => name switch
        {
            "Background" => palette.Background,
            "Panel" => palette.Panel,
            "Foreground" => palette.Foreground,
            "Secondary" => palette.Secondary,
            "Accent" => palette.Accent,
            "Border" => palette.Border,
            "Hover" => palette.Hover,
            "Pressed" => palette.Pressed,
            "TabActive" => palette.TabActive,
            "TabInactive" => palette.TabInactive,
            _ => palette.Background,
        };
        foreach (var (key, field) in UiResourceKeyMap)
        {
            if (Color.TryParse(Field(field), out var color))
                app.Resources[key] = new SolidColorBrush(color);
        }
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
        var custom = ThemeCatalog.LoadCustomThemes(_services.Settings);
        _terminalWorkspace.ColorScheme = ResolveTerminalScheme(darkLook, custom);
    }

    private TerminalColorScheme ResolveTerminalScheme(bool darkLook, IReadOnlyList<AppTheme> custom)
    {
        var schemeId = darkLook
            ? ReadSettingOrEmpty("terminal_scheme_dark")
            : ReadSettingOrEmpty("terminal_scheme_light");
        return ThemeCatalog.ResolveScheme(schemeId, darkLook, custom);
    }
}
