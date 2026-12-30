using Attoy.Core.Settings;

namespace Attoy.App.Services;

/// <summary>Runtime terminal preferences resolved from the registered settings.</summary>
public sealed record TerminalPreferences(
    double FontSize,
    string FontFamily,
    int ScrollbackLines,
    bool CopyOnSelect,
    bool RightClickPaste,
    string ClipboardPolicy,
    double Padding = 4,
    double LineHeightFactor = 1.0,
    string CursorShape = "block",
    bool CursorBlink = false,
    bool IntenseBold = true,
    string LocalShellPath = "",
    string LocalShellArgs = "",
    string LocalShellEnv = "",
    double BackgroundOpacity = 1.0,
    string BackgroundImagePath = "",
    bool ShellIntegrationEnabled = true,
    bool InputCompatibilityEnabled = true,
    bool AutoDetectLinks = true,
    double BackgroundBlur = 0,
    string WordDelimiters = " ()[]{},;|",
    bool Ligatures = true,
    string CursorTrail = "off",
    double ScrollBarWidth = 12,
    bool PredictiveEcho = false,
    bool SixelAdvertise = true,
    bool ForceCursorStyle = false)
{
    public const int UnlimitedScrollback = int.MaxValue;

    public static TerminalPreferences Default { get; } = new(13, string.Empty, 5000, false, false, "ask");

    public static TerminalPreferences FromSettings(SettingsService settings)
    {
        try
        {
            var fontFamily = settings.GetString("terminal_font_family");
            var unlimited = settings.GetBool("terminal_scrollback_unlimited");
            var scrollback = unlimited
                ? UnlimitedScrollback
                : Math.Clamp(settings.GetInt("terminal_scrollback"), 1000, 100000);
            var policy = settings.GetString("terminal_clipboard");
            if (policy is not ("block" or "ask" or "allow")) policy = "ask";
            double lineHeight, backgroundOpacity;
            try { lineHeight = settings.Get<double>("terminal_line_height"); }
            catch (Exception) { lineHeight = 1.0; }
            try { backgroundOpacity = settings.Get<double>("terminal_background_opacity"); }
            catch (Exception) { backgroundOpacity = 1.0; }
            var backgroundImage = settings.GetString("terminal_background_image")?.Trim() ?? string.Empty;
            var cursorShape = settings.GetString("terminal_cursor_shape");
            if (cursorShape is not ("block" or "bar" or "underline")) cursorShape = "block";
            return new TerminalPreferences(
                Math.Clamp(settings.GetInt("terminal_font_size"), 9, 28),
                string.IsNullOrWhiteSpace(fontFamily) ? string.Empty : fontFamily.Trim(),
                scrollback,
                settings.GetBool("terminal_copy_on_select"),
                settings.GetBool("terminal_right_click_paste"),
                policy,
                Math.Clamp(settings.GetInt("terminal_padding"), 0, 32),
                Math.Clamp(lineHeight, 0.8, 2.0),
                cursorShape,
                settings.GetBool("terminal_cursor_blink"),
                settings.GetBool("terminal_intense_bold"),
                settings.GetString("local_shell_path")?.Trim() ?? string.Empty,
                settings.GetString("local_shell_args")?.Trim() ?? string.Empty,
                settings.GetString("local_shell_env")?.Trim() ?? string.Empty,
                Math.Clamp(backgroundOpacity, 0.2, 1.0),
                backgroundImage,
                settings.GetBool("shell_integration"),
                settings.GetBool("input_compatibility"),
                settings.GetBool("terminal_auto_links"),
                Math.Clamp(settings.GetInt("terminal_background_blur"), 0, 30),
                settings.GetString("terminal_word_delimiters") ?? " ()[]{},;|",
                settings.GetBool("terminal_ligatures"),
                settings.GetString("terminal_cursor_trail") ?? "off",
                Math.Clamp(settings.GetInt("terminal_scrollbar_width"), 4, 24),
                settings.GetBool("terminal_predictive_echo"),
                settings.GetBool("terminal_sixel_advertise"),
                settings.GetBool("terminal_force_cursor_style"));
        }
        catch (SettingException)
        {
            return Default;
        }
    }
}
