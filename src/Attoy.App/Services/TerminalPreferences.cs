using Attoy.Core.Settings;

namespace Attoy.App.Services;

/// <summary>Runtime terminal preferences resolved from the registered settings.</summary>
public sealed record TerminalPreferences(
    double FontSize,
    string FontFamily,
    int ScrollbackLines,
    bool CopyOnSelect,
    bool RightClickPaste,
    string ClipboardPolicy)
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
            return new TerminalPreferences(
                Math.Clamp(settings.GetInt("terminal_font_size"), 9, 28),
                string.IsNullOrWhiteSpace(fontFamily) ? string.Empty : fontFamily.Trim(),
                scrollback,
                settings.GetBool("terminal_copy_on_select"),
                settings.GetBool("terminal_right_click_paste"),
                policy);
        }
        catch (SettingException)
        {
            return Default;
        }
    }
}
