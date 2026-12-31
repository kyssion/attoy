using System.Collections.ObjectModel;
using System.Text;
using Attoy.App.Services;
using Attoy.Terminal;

namespace Attoy.App.ViewModels;

public sealed record ThemeEditorItem(AppTheme Theme, bool IsCustom)
{
    public string Id => Theme.Id;
    public string Name => Theme.Name;
    public string Summary => $"{Theme.Terminal.Name} · {(Theme.IsDark ? Localization.TCurrent("i18n.settings_vm.theme_summary_dark") : Localization.TCurrent("i18n.settings_vm.theme_summary_light"))} · {(IsCustom ? Localization.TCurrent("i18n.settings_vm.theme_summary_custom") : Localization.TCurrent("i18n.settings_vm.theme_summary_builtin"))}";
}

/// <summary>Dedicated settings category view-model for appearance, theme editor and terminal color schemes.</summary>
public sealed partial class ThemeSettingsViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private readonly Attoy.Core.Settings.SettingsService _settings;
    private readonly Action<string, object> _setSetting;
    private readonly Action<string> _applyTheme;
    private readonly Action _syncTheme;
    private readonly Action<string> _setStatus;
    private bool _loading;

    public ThemeSettingsViewModel(
        Attoy.Core.Settings.SettingsService settings,
        Action<string, object> setSetting,
        Action<string> applyTheme,
        Action syncTheme,
        Action<string> setStatus)
    {
        _settings = settings;
        _setSetting = setSetting;
        _applyTheme = applyTheme;
        _syncTheme = syncTheme;
        _setStatus = setStatus;
        Initialize();
    }

    public ObservableCollection<TerminalSchemeOption> TerminalSchemeOptions { get; } = [];
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private TerminalSchemeOption _selectedDarkScheme = null!;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private TerminalSchemeOption _selectedLightScheme = null!;
    public event Action? ThemeChanged;
    public event Action? TerminalSchemeChanged;
    partial void OnSelectedDarkSchemeChanged(TerminalSchemeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalScheme("terminal_scheme_dark", value);
    }
    partial void OnSelectedLightSchemeChanged(TerminalSchemeOption value)
    {
        if (_loading || value is null) return;
        SaveTerminalScheme("terminal_scheme_light", value);
    }
    public ObservableCollection<ThemeEditorItem> ThemeEditorItems { get; } = [];
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private ThemeEditorItem? _selectedThemeEditorItem;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorName = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _themeEditorIsDark = true;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorBackground = "#0C0C0C";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorForeground = "#D4D4D4";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorCursor = "#E5E5E5";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorSelection = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorAnsiText = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorUiText = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeEditorStatus = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _uiFontFamily = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _uiFontSizeText = "13";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _themeCornerRadiusText = "8";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _terminalBackgroundBlurText = "0";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _themeEditorMaximized;
    public double ThemePreviewHeight => ThemeEditorMaximized ? 280 : 150;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewBackground = Avalonia.Media.Brushes.Black;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewPanel = Avalonia.Media.Brushes.Black;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewForeground = Avalonia.Media.Brushes.White;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewAccent = Avalonia.Media.Brushes.DodgerBlue;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewBorder = Avalonia.Media.Brushes.Gray;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewHover = Avalonia.Media.Brushes.DimGray;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewPressed = Avalonia.Media.Brushes.DarkGray;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewTabActive = Avalonia.Media.Brushes.SteelBlue;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private Avalonia.Media.IBrush _themePreviewTabInactive = Avalonia.Media.Brushes.DarkSlateGray;
    partial void OnThemeEditorBackgroundChanged(string value) => RecomputeThemePreview();
    partial void OnThemeEditorForegroundChanged(string value) => RecomputeThemePreview();
    partial void OnThemeEditorUiTextChanged(string value) => RecomputeThemePreview();
    partial void OnThemeEditorMaximizedChanged(bool value) => OnPropertyChanged(nameof(ThemePreviewHeight));
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _logoColor = "#2563EB";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _logoSizeText = "30";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _followTerminalScheme;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _terminalLigatures = true;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _predictiveEcho;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _scrollBarWidthText = "12";
    public IReadOnlyList<ThemeOption> CursorTrailOptions { get; private set; } =
    [
        new("off", Localization.TCurrent("i18n.settings_vm.theme_cursor_trail_off")), new("fast", Localization.TCurrent("i18n.settings_vm.theme_cursor_trail_fast")), new("smooth", Localization.TCurrent("i18n.settings_vm.theme_cursor_trail_smooth")),
    ];

    public void NotifyLocalizationChanged()
    {
        var trail = SelectedCursorTrail?.Value;
        var dark = SelectedDarkScheme?.Value;
        var light = SelectedLightScheme?.Value;
        _loading = true;
        try
        {
            CursorTrailOptions =
            [
                new("off", Localization.TCurrent("i18n.settings_vm.theme_cursor_trail_off")),
                new("fast", Localization.TCurrent("i18n.settings_vm.theme_cursor_trail_fast")),
                new("smooth", Localization.TCurrent("i18n.settings_vm.theme_cursor_trail_smooth")),
            ];
            OnPropertyChanged(nameof(CursorTrailOptions));
            SelectedCursorTrail = CursorTrailOptions.FirstOrDefault(o => o.Value == trail) ?? CursorTrailOptions[0];
            RefreshThemeEditorItems();
            RebuildTerminalSchemeOptions();
            SelectedDarkScheme = FindSchemeOption(dark ?? _settings.GetString("terminal_scheme_dark"));
            SelectedLightScheme = FindSchemeOption(light ?? _settings.GetString("terminal_scheme_light"));
        }
        finally { _loading = false; }
        RecomputeThemePreview();
    }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private ThemeOption _selectedCursorTrail = null!;
    partial void OnTerminalLigaturesChanged(bool value) { if (!_loading) SaveThemeSetting("terminal_ligatures", value, Localization.TCurrent("i18n.settings_vm.theme_saved_ligatures")); }
    partial void OnPredictiveEchoChanged(bool value) { if (!_loading) SaveThemeSetting("terminal_predictive_echo", value, Localization.TCurrent("i18n.settings_vm.theme_saved_predictive_echo")); }
    partial void OnScrollBarWidthTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var width) || width is < 4 or > 24) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_scrollbar_width_invalid"); return; }
        SaveThemeSetting("terminal_scrollbar_width", width, Localization.TCurrent("i18n.settings_vm.theme_saved_scrollbar_width"));
    }
    partial void OnSelectedCursorTrailChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveThemeSetting("terminal_cursor_trail", value.Value, Localization.TCurrent("i18n.settings_vm.theme_saved_cursor_trail"));
    }

    public bool HasThemeEditorStatus => !string.IsNullOrWhiteSpace(ThemeEditorStatus);
    partial void OnThemeEditorStatusChanged(string value) => OnPropertyChanged(nameof(HasThemeEditorStatus));
    partial void OnSelectedThemeEditorItemChanged(ThemeEditorItem? value)
    {
        if (_loading || value is null) return;
        LoadThemeEditor(value.Theme);
    }

    partial void OnUiFontFamilyChanged(string value)
    {
        if (_loading) return;
        SaveThemeSetting("ui_font_family", (value ?? string.Empty).Trim(), Localization.TCurrent("i18n.settings_vm.theme_saved_ui_font_family"));
    }

    partial void OnUiFontSizeTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var size) || size is < 10 or > 20) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_ui_font_size_invalid"); return; }
        SaveThemeSetting("ui_font_size", size, Localization.TCurrent("i18n.settings_vm.theme_saved_ui_font_size"));
    }

    partial void OnThemeCornerRadiusTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var radius) || radius is < 0 or > 20) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_corner_radius_invalid"); return; }
        SaveThemeSetting("theme_corner_radius", radius, Localization.TCurrent("i18n.settings_vm.theme_saved_corner_radius"));
    }

    partial void OnTerminalBackgroundBlurTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var blur) || blur is < 0 or > 30) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_terminal_blur_invalid"); return; }
        SaveThemeSetting("terminal_background_blur", blur, Localization.TCurrent("i18n.settings_vm.theme_saved_terminal_blur"));
    }

    partial void OnLogoColorChanged(string value)
    {
        if (_loading) return;
        if (!ThemeCatalog.TryParseHex(value, out _)) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_logo_color_invalid"); return; }
        SaveThemeSetting("logo_color", value.Trim(), Localization.TCurrent("i18n.settings_vm.theme_saved_logo_color"));
    }

    partial void OnLogoSizeTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var size) || size is < 18 or > 48) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_logo_size_invalid"); return; }
        SaveThemeSetting("logo_size", size, Localization.TCurrent("i18n.settings_vm.theme_saved_logo_size"));
    }

    partial void OnFollowTerminalSchemeChanged(bool value)
    {
        if (_loading) return;
        SaveThemeSetting("follow_terminal_scheme", value, Localization.TCurrent("i18n.settings_vm.theme_saved_follow_terminal_scheme"));
    }

    private void SaveThemeSetting(string key, object value, string message)
    {
        try
        {
            switch (value)
            {
                case int intValue: _setSetting(key, intValue); break;
                case bool boolValue: _setSetting(key, boolValue); break;
                default: _setSetting(key, value.ToString() ?? string.Empty); break;
            }
            ThemeEditorStatus = message;
            ThemeChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            ThemeEditorStatus = Localization.FormatCurrent("i18n.settings_vm.theme_save_settings_failed_format", ex.Message);
        }
    }

    public void Initialize()
    {
        RefreshFromSettings();
    }

    public void RefreshFromSettings()
    {
        _loading = true;
        try
        {
            UiFontFamily = _settings.GetString("ui_font_family");
            UiFontSizeText = _settings.GetInt("ui_font_size").ToString();
            ThemeCornerRadiusText = _settings.GetInt("theme_corner_radius").ToString();
            TerminalBackgroundBlurText = _settings.GetInt("terminal_background_blur").ToString();
            LogoColor = _settings.GetString("logo_color");
            LogoSizeText = _settings.GetInt("logo_size").ToString();
            FollowTerminalScheme = _settings.GetBool("follow_terminal_scheme");
            TerminalLigatures = _settings.GetBool("terminal_ligatures");
            PredictiveEcho = _settings.GetBool("terminal_predictive_echo");
            ScrollBarWidthText = _settings.GetInt("terminal_scrollbar_width").ToString();
            SelectedCursorTrail = CursorTrailOptions.FirstOrDefault(o => o.Value == _settings.GetString("terminal_cursor_trail")) ?? CursorTrailOptions[0];
            RefreshThemeEditorItems();
            ThemeEditorStatus = string.Empty;
        }
        catch (Exception)
        {
            ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_read_settings_failed");
        }
        finally
        {
            _loading = false;
            SyncSchemes();
        }
    }

    private void RefreshThemeEditorItems()
    {
        var previous = SelectedThemeEditorItem?.Id;
        ThemeEditorItems.Clear();
        var custom = ThemeCatalog.LoadCustomThemes(_settings);
        var customIds = custom.Select(theme => theme.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var theme in ThemeCatalog.All)
            ThemeEditorItems.Add(new ThemeEditorItem(theme, customIds.Contains(theme.Id)));
        foreach (var theme in custom)
            ThemeEditorItems.Add(new ThemeEditorItem(theme, true));
        SelectedThemeEditorItem = ThemeEditorItems.FirstOrDefault(item => item.Id == previous) ?? ThemeEditorItems.FirstOrDefault();
        RebuildTerminalSchemeOptions();
    }

    private void RebuildTerminalSchemeOptions()
    {
        var selectedDark = SelectedDarkScheme?.Value;
        var selectedLight = SelectedLightScheme?.Value;
        TerminalSchemeOptions.Clear();
        TerminalSchemeOptions.Add(new TerminalSchemeOption(string.Empty, Localization.TCurrent("i18n.settings_vm.theme_default_terminal_scheme")));
        foreach (var option in TerminalSchemes.BuiltIn.Select(scheme => new TerminalSchemeOption(scheme.Id, scheme.Name)))
            TerminalSchemeOptions.Add(option);
        var custom = ThemeCatalog.LoadCustomThemes(_settings);
        var customIds = custom.Select(theme => theme.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var theme in ThemeCatalog.All.Where(theme => !customIds.Contains(theme.Id) && !TerminalSchemes.BuiltIn.Any(b => b.Id == theme.Id) && theme.Id != TerminalSchemes.DefaultId))
            TerminalSchemeOptions.Add(new TerminalSchemeOption(theme.Id, theme.Name));
        foreach (var theme in custom)
            TerminalSchemeOptions.Add(new TerminalSchemeOption(theme.Id, Localization.FormatCurrent("i18n.settings_vm.theme_custom_scheme_format", theme.Name)));
        if (!_loading)
        {
            _loading = true;
            SelectedDarkScheme = FindSchemeOption(selectedDark ?? _settings.GetString("terminal_scheme_dark"));
            SelectedLightScheme = FindSchemeOption(selectedLight ?? _settings.GetString("terminal_scheme_light"));
            _loading = false;
        }
    }

    private void LoadThemeEditor(AppTheme theme)
    {
        ThemeEditorName = theme.Name;
        ThemeEditorIsDark = theme.IsDark;
        ThemeEditorBackground = ThemeCatalog.ToHex(theme.Terminal.Background);
        ThemeEditorForeground = ThemeCatalog.ToHex(theme.Terminal.Foreground);
        ThemeEditorCursor = ThemeCatalog.ToHex(theme.Terminal.Cursor);
        ThemeEditorSelection = theme.Terminal.Selection is { } selection ? ThemeCatalog.ToHex(selection) : string.Empty;
        ThemeEditorAnsiText = string.Join("\n", theme.Terminal.Ansi.Select(ThemeCatalog.ToHex));
        ThemeEditorUiText = string.Join("\n",
            $"background={theme.Ui.Background}", $"panel={theme.Ui.Panel}", $"foreground={theme.Ui.Foreground}",
            $"secondary={theme.Ui.Secondary}", $"accent={theme.Ui.Accent}", $"border={theme.Ui.Border}",
            $"hover={theme.Ui.Hover}", $"pressed={theme.Ui.Pressed}", $"tab_active={theme.Ui.TabActive}", $"tab_inactive={theme.Ui.TabInactive}");
        ThemeEditorStatus = string.Empty;
        RecomputeThemePreview();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleThemeEditorMaximized() => ThemeEditorMaximized = !ThemeEditorMaximized;

    public void RecomputeThemePreview()
    {
        Avalonia.Media.IBrush Brush(string? hex, Avalonia.Media.IBrush fallback)
        {
            if (!ThemeCatalog.TryParseHex(hex, out var rgb)) return fallback;
            return new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(rgb.R, rgb.G, rgb.B));
        }
        var ui = ParseUiText(ThemeEditorUiText, out _);
        ThemePreviewBackground = Brush(ui?.Background ?? ThemeEditorBackground, Avalonia.Media.Brushes.Black);
        ThemePreviewPanel = Brush(ui?.Panel, Avalonia.Media.Brushes.Black);
        ThemePreviewForeground = Brush(ui?.Foreground ?? ThemeEditorForeground, Avalonia.Media.Brushes.White);
        ThemePreviewAccent = Brush(ui?.Accent, Avalonia.Media.Brushes.DodgerBlue);
        ThemePreviewBorder = Brush(ui?.Border, Avalonia.Media.Brushes.Gray);
        ThemePreviewHover = Brush(ui?.Hover, Avalonia.Media.Brushes.DimGray);
        ThemePreviewPressed = Brush(ui?.Pressed, Avalonia.Media.Brushes.DarkGray);
        ThemePreviewTabActive = Brush(ui?.TabActive, Avalonia.Media.Brushes.SteelBlue);
        ThemePreviewTabInactive = Brush(ui?.TabInactive, Avalonia.Media.Brushes.DarkSlateGray);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void BeginNewTheme()
    {
        LoadThemeEditor(ThemeCatalog.FromTerminalScheme(TerminalSchemes.DefaultDark, Localization.TCurrent("i18n.settings_vm.theme_default_name"), "custom-" + Guid.NewGuid().ToString("N")[..8]));
        ThemeEditorName = Localization.TCurrent("i18n.settings_vm.theme_default_name");
        ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_draft_created");
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void DuplicateTheme()
    {
        if (SelectedThemeEditorItem is not { } item) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_duplicate_select"); return; }
        LoadThemeEditor(item.Theme);
        ThemeEditorName = Localization.FormatCurrent("i18n.settings_vm.theme_duplicate_name_format", item.Theme.Name);
        ThemeEditorIsDark = item.Theme.IsDark;
        ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_duplicated");
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ResetThemeEditor()
    {
        if (SelectedThemeEditorItem is { } item) LoadThemeEditor(item.Theme);
        else BeginNewTheme();
        ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_editor_reset");
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void SaveTheme()
    {
        var name = (ThemeEditorName ?? string.Empty).Trim();
        if (name.Length == 0) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_name_required"); return; }
        if (!TryBuildEditorTheme(name, out var theme, out var error))
        {
            ThemeEditorStatus = error;
            return;
        }
        var custom = ThemeCatalog.LoadCustomThemes(_settings).ToList();
        var existing = custom.FindIndex(item => item.Id == theme.Id);
        if (existing >= 0) custom[existing] = theme;
        else custom.Add(theme);
        if (custom.Count > 64) custom = custom.TakeLast(64).ToList();
        if (!ThemeCatalog.SaveCustomThemes(_settings, custom))
        {
            ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_save_failed");
            return;
        }
        RefreshThemeEditorItems();
        SelectedThemeEditorItem = ThemeEditorItems.FirstOrDefault(item => item.Id == theme.Id);
        ThemeEditorStatus = Localization.FormatCurrent("i18n.settings_vm.theme_saved_custom_format", theme.Name);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void DeleteTheme()
    {
        if (SelectedThemeEditorItem is not { } item || !item.IsCustom)
        {
            ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_delete_custom_only");
            return;
        }
        var custom = ThemeCatalog.LoadCustomThemes(_settings).Where(theme => theme.Id != item.Id).ToList();
        ThemeCatalog.SaveCustomThemes(_settings, custom);
        if (string.Equals(_settings.GetString("custom_theme_active"), item.Id, StringComparison.Ordinal))
            _setSetting("custom_theme_active", string.Empty);
        RefreshThemeEditorItems();
        ThemeEditorStatus = Localization.FormatCurrent("i18n.settings_vm.theme_deleted_custom_format", item.Theme.Name);
        ThemeChanged?.Invoke();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ApplyThemeEditor()
    {
        if (SelectedThemeEditorItem is not { } item) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_apply_select"); return; }
        try
        {
            if (item.IsCustom)
            {
                _setSetting("custom_theme_active", item.Id);
                _setSetting("theme", "custom");
                _setSetting(item.Theme.IsDark ? "terminal_scheme_dark" : "terminal_scheme_light", item.Id);
            }
            else
            {
                _setSetting("custom_theme_active", string.Empty);
                _setSetting("theme", item.Theme.IsDark ? "dark" : "light");
                _setSetting(item.Theme.IsDark ? "terminal_scheme_dark" : "terminal_scheme_light", item.Id);
            }
            _syncTheme();
            _loading = true;
            SelectedDarkScheme = FindSchemeOption(_settings.GetString("terminal_scheme_dark"));
            SelectedLightScheme = FindSchemeOption(_settings.GetString("terminal_scheme_light"));
            _loading = false;
            ThemeEditorStatus = Localization.FormatCurrent("i18n.settings_vm.theme_applied_format", item.Theme.Name);
            ThemeChanged?.Invoke();
            TerminalSchemeChanged?.Invoke();
            _applyTheme(_settings.GetString("theme"));
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            ThemeEditorStatus = Localization.FormatCurrent("i18n.settings_vm.theme_apply_failed_format", ex.Message);
        }
    }

    private bool ImportThemeFromXresources(string path)
    {
        try
        {
            if (!File.Exists(path)) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_import_file_not_found"); return false; }
            var content = File.ReadAllText(path);
            var scheme = XresourcesPaletteImporter.Parse(content, Path.GetFileNameWithoutExtension(path));
            if (scheme is null) { ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_import_parse_failed"); return false; }
            var theme = ThemeCatalog.FromTerminalScheme(scheme, scheme.Name, scheme.Id);
            LoadThemeEditor(theme with { Terminal = theme.Terminal });
            ThemeEditorName = scheme.Name;
            ThemeEditorStatus = Localization.TCurrent("i18n.settings_vm.theme_imported");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemeEditorStatus = Localization.FormatCurrent("i18n.settings_vm.theme_import_failed_format", ex.Message);
            return false;
        }
    }

    public bool ImportThemeFile(string path) => ImportThemeFromXresources(path);

    private bool TryBuildEditorTheme(string name, out AppTheme theme, out string error)
    {
        theme = default!;
        error = string.Empty;
        var id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        if (SelectedThemeEditorItem is { IsCustom: true } existing && string.Equals(existing.Theme.Name, name, StringComparison.Ordinal))
            id = existing.Id;
        if (!ThemeCatalog.TryParseHex(ThemeEditorBackground, out var background)) { error = Localization.TCurrent("i18n.settings_vm.theme_error_background_hex"); return false; }
        if (!ThemeCatalog.TryParseHex(ThemeEditorForeground, out var foreground)) { error = Localization.TCurrent("i18n.settings_vm.theme_error_foreground_hex"); return false; }
        if (!ThemeCatalog.TryParseHex(ThemeEditorCursor, out var cursor)) { error = Localization.TCurrent("i18n.settings_vm.theme_error_cursor_hex"); return false; }
        TerminalRgb? selection = null;
        if (!string.IsNullOrWhiteSpace(ThemeEditorSelection))
        {
            if (!ThemeCatalog.TryParseHex(ThemeEditorSelection, out var parsedSelection)) { error = Localization.TCurrent("i18n.settings_vm.theme_error_selection_hex"); return false; }
            selection = parsedSelection;
        }
        var ansiValues = ParseColorLines(ThemeEditorAnsiText, 16, out error);
        if (ansiValues is null) return false;
        var ui = ParseUiText(ThemeEditorUiText, out var uiError);
        if (ui is null) { error = uiError; return false; }
        var scheme = new TerminalColorScheme
        {
            Id = id, Name = name, IsDark = ThemeEditorIsDark, Background = background, Foreground = foreground,
            Cursor = cursor, Ansi = ansiValues, Selection = selection,
        };
        theme = new AppTheme(id, name, ThemeEditorIsDark, scheme, ui);
        return true;
    }

    private static List<TerminalRgb>? ParseColorLines(string text, int expected, out string error)
    {
        error = string.Empty;
        var tokens = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n')
            .Split(['\n', ',', ' ', '\t', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => !string.IsNullOrWhiteSpace(token) && !(token.StartsWith('!') || (token.StartsWith('#') && !ThemeCatalog.TryParseHex(token, out _))))
            .ToList();
        if (tokens.Count != expected)
        {
            error = Localization.FormatCurrent("i18n.settings_vm.theme_error_ansi_count_format", expected, tokens.Count);
            return null;
        }
        var colors = new List<TerminalRgb>(expected);
        foreach (var token in tokens)
        {
            if (!ThemeCatalog.TryParseHex(token, out var color)) { error = Localization.FormatCurrent("i18n.settings_vm.theme_error_invalid_color_format", token); return null; }
            colors.Add(color);
        }
        return colors;
    }

    private static UiThemePalette? ParseUiText(string text, out string error)
    {
        error = string.Empty;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var index = line.IndexOf('=');
            if (index <= 0) continue;
            values[line[..index].Trim()] = line[(index + 1)..].Trim();
        }
        string Get(string key, TerminalRgb fallback)
        {
            if (values.TryGetValue(key, out var value) && ThemeCatalog.TryParseHex(value, out var color)) return ThemeCatalog.ToHex(color);
            return ThemeCatalog.ToHex(fallback);
        }
        if (!values.ContainsKey("background") || !values.ContainsKey("foreground"))
        {
            error = Localization.TCurrent("i18n.settings_vm.theme_error_ui_missing_keys");
            return null;
        }
        if (!ThemeCatalog.TryParseHex(values["background"], out var bg) || !ThemeCatalog.TryParseHex(values["foreground"], out var fg))
        {
            error = Localization.TCurrent("i18n.settings_vm.theme_error_ui_invalid_colors");
            return null;
        }
        return new UiThemePalette(
            ThemeCatalog.ToHex(bg), Get("panel", bg), ThemeCatalog.ToHex(fg), Get("secondary", fg),
            Get("accent", fg), Get("border", bg), Get("hover", bg), Get("pressed", bg),
            Get("tab_active", bg), Get("tab_inactive", bg));
    }

    private void SaveTerminalScheme(string key, TerminalSchemeOption option)
    {
        try
        {
            _setSetting(key, option.Value);
            _setStatus(Localization.FormatCurrent("i18n.settings_vm.theme_terminal_scheme_saved_format", option.Label));
            TerminalSchemeChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus(Localization.FormatCurrent("i18n.settings_vm.theme_terminal_scheme_save_failed_format", ex.Message));
        }
    }

    private TerminalSchemeOption FindSchemeOption(string? value) =>
        TerminalSchemeOptions.FirstOrDefault(option =>
            string.Equals(option.Value, value ?? string.Empty, StringComparison.Ordinal)) ?? TerminalSchemeOptions[0];

    public void SyncSchemes()
    {
        _loading = true;
        SelectedDarkScheme = FindSchemeOption(_settings.GetString("terminal_scheme_dark"));
        SelectedLightScheme = FindSchemeOption(_settings.GetString("terminal_scheme_light"));
        _loading = false;
    }
}
