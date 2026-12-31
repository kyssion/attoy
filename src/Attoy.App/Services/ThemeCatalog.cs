using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Core.Settings;
using Attoy.Terminal;

namespace Attoy.App.Services;

public sealed record UiThemePalette(
    string Background,
    string Panel,
    string Foreground,
    string Secondary,
    string Accent,
    string Border,
    string Hover,
    string Pressed,
    string TabActive,
    string TabInactive);

public sealed record AppTheme(
    string Id,
    string Name,
    bool IsDark,
    TerminalColorScheme Terminal,
    UiThemePalette Ui);

/// <summary>Built-in/generated/custom terminal + UI themes and xresources import.</summary>
public static partial class ThemeCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static string _cachedLanguage = string.Empty;
    private static IReadOnlyList<AppTheme> _cachedThemes = [];
    public static IReadOnlyList<AppTheme> All
    {
        get
        {
            var language = Localization.CurrentLanguage;
            if (!string.Equals(_cachedLanguage, language, StringComparison.Ordinal))
            {
                _cachedThemes = BuildCatalog();
                _cachedLanguage = language;
            }
            return _cachedThemes;
        }
    }

    public static IReadOnlyList<AppTheme> BuiltInStandard => All
        .Where(theme => !System.Text.RegularExpressions.Regex.IsMatch(theme.Id, @"-v\d{2}$"))
        .ToList();

    private static IReadOnlyList<AppTheme> BuildCatalog()
    {
        var result = new List<AppTheme>();
        var bases = TerminalSchemes.BuiltIn.ToList();
        bases.Insert(0, TerminalSchemes.DefaultDark with { Id = "default-dark", Name = Localization.TCurrent("i18n.service.theme.default_dark") });
        bases.Insert(1, TerminalSchemes.DefaultLight with { Id = "default-light", Name = Localization.TCurrent("i18n.service.theme.default_light") });
        foreach (var scheme in bases)
        {
            result.Add(FromTerminalScheme(scheme, scheme.Name, scheme.Id));
            for (var variant = 1; variant <= 18; variant++)
            {
                var id = $"{scheme.Id}-v{variant:00}";
                var name = $"{scheme.Name} · {variant:00}";
                var rotated = RotateScheme(scheme with { Id = id, Name = name }, variant);
                result.Add(FromTerminalScheme(rotated, name, id));
            }
        }
        return result;
    }

    public static bool TryParseHex(string? value, out TerminalRgb color)
    {
        color = default;
        var hex = (value ?? string.Empty).Trim().TrimStart('#');
        if (hex.Length is not (3 or 6)) return false;
        if (hex.Length == 3) hex = string.Concat(hex.Select(ch => new string(ch, 2)));
        if (!uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            return false;
        color = TerminalRgb.FromHex(parsed);
        return true;
    }

    public static string ToHex(TerminalRgb color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static TerminalColorScheme ResolveScheme(
        string? id, bool darkLook, IReadOnlyList<AppTheme> customThemes)
    {
        if (string.IsNullOrWhiteSpace(id) || id == TerminalSchemes.DefaultId)
            return darkLook ? TerminalSchemes.DefaultDark : TerminalSchemes.DefaultLight;
        var builtIn = TerminalSchemes.BuiltIn.FirstOrDefault(scheme => scheme.Id == id);
        if (builtIn is not null) return builtIn;
        var generated = All.FirstOrDefault(theme => theme.Id == id);
        if (generated is not null) return generated.Terminal;
        var custom = customThemes.FirstOrDefault(theme => theme.Id == id);
        if (custom is not null) return custom.Terminal;
        return darkLook ? TerminalSchemes.DefaultDark : TerminalSchemes.DefaultLight;
    }

    public static AppTheme? FindTheme(string? id, IReadOnlyList<AppTheme> customThemes)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return All.FirstOrDefault(theme => theme.Id == id) ?? customThemes.FirstOrDefault(theme => theme.Id == id);
    }

    public static AppTheme FromTerminalScheme(TerminalColorScheme scheme, string name, string id)
    {
        var background = ToHex(scheme.Background);
        var foreground = ToHex(scheme.Foreground);
        var resting = scheme.IsDark ? scheme.Background : scheme.Foreground;
        var panel = ToHex(Mix(scheme.Background, resting, scheme.IsDark ? 0.08 : 0.04));
        var border = ToHex(Mix(scheme.Background, scheme.Foreground, scheme.IsDark ? 0.18 : 0.16));
        var hover = ToHex(Mix(scheme.Background, scheme.Foreground, 0.10));
        var pressed = ToHex(Mix(scheme.Background, scheme.Foreground, 0.16));
        var accent = scheme.Ansi.Count > 4 ? scheme.Ansi[4] : scheme.Cursor;
        var ui = new UiThemePalette(
            background, panel, foreground, ToHex(Mix(scheme.Foreground, scheme.Background, 0.35)),
            ToHex(accent), border, hover, pressed,
            ToHex(Mix(scheme.Background, accent, 0.22)), ToHex(Mix(scheme.Background, scheme.Foreground, 0.05)));
        return new AppTheme(id, name, scheme.IsDark, scheme with { Id = id, Name = name }, ui);
    }

    public static TerminalColorScheme RotateScheme(TerminalColorScheme scheme, int degrees)
    {
        TerminalRgb Shift(TerminalRgb color)
        {
            if (color.R == color.G && color.G == color.B) return color;
            RgbToHsl(color, out var h, out var s, out var l);
            h = (h + degrees * 20.0) % 360.0;
            return HslToRgb(h, s, l);
        }
        return scheme with
        {
            Background = Shift(scheme.Background),
            Foreground = Shift(scheme.Foreground),
            Cursor = Shift(scheme.Cursor),
            Selection = scheme.Selection is { } selection ? Shift(selection) : null,
            Ansi = scheme.Ansi.Select(Shift).ToArray(),
        };
    }

    public static IReadOnlyList<AppTheme> LoadCustomThemes(SettingsService settings)
    {
        try
        {
            var raw = settings.GetString("custom_themes");
            if (string.IsNullOrWhiteSpace(raw)) return [];
            var dtos = JsonSerializer.Deserialize<List<ThemeDto>>(raw, JsonOptions) ?? [];
            return dtos.Select(dto => dto.ToTheme()).Where(theme => theme is not null).Select(theme => theme!).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public static bool SaveCustomThemes(SettingsService settings, IReadOnlyList<AppTheme> themes)
    {
        try
        {
            var dtos = themes.Select(ThemeDto.From).ToList();
            settings.Set("custom_themes", JsonSerializer.Serialize(dtos, JsonOptions));
            return true;
        }
        catch (Exception) { return false; }
    }

    public static string SaveCustomThemesJson(IReadOnlyList<AppTheme> themes) =>
        JsonSerializer.Serialize(themes.Select(ThemeDto.From).ToList(), JsonOptions);

    public static IReadOnlyList<AppTheme> ParseCustomThemes(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return [];
            var dtos = JsonSerializer.Deserialize<List<ThemeDto>>(json, JsonOptions) ?? [];
            return dtos.Select(dto => dto.ToTheme()).Where(theme => theme is not null).Select(theme => theme!).ToList();
        }
        catch (Exception) { return []; }
    }

    private static TerminalRgb Mix(TerminalRgb first, TerminalRgb second, double amount)
    {
        byte MixChannel(byte a, byte b) => (byte)Math.Clamp(Math.Round(a + (b - a) * amount), 0, 255);
        return new TerminalRgb(MixChannel(first.R, second.R), MixChannel(first.G, second.G), MixChannel(first.B, second.B));
    }

    private static void RgbToHsl(TerminalRgb color, out double h, out double s, out double l)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        l = (max + min) / 2.0;
        if (delta <= 1e-9) { h = 0; s = 0; return; }
        s = l < 0.5 ? delta / (max + min) : delta / (2.0 - max - min);
        h = max == r ? ((g - b) / delta + (g < b ? 6 : 0))
            : max == g ? ((b - r) / delta + 2)
            : ((r - g) / delta + 4);
        h *= 60.0;
    }

    private static TerminalRgb HslToRgb(double h, double s, double l)
    {
        h = (h % 360.0 + 360.0) % 360.0 / 360.0;
        if (s <= 1e-9) { var gray = (byte)Math.Round(l * 255); return new TerminalRgb(gray, gray, gray); }
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1; if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        byte Channel(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
        return new TerminalRgb(Channel(Hue(p, q, h + 1.0 / 3)), Channel(Hue(p, q, h)), Channel(Hue(p, q, h - 1.0 / 3)));
    }

    private sealed class ThemeDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool IsDark { get; set; } = true;
        public string Background { get; set; } = "#000000";
        public string Foreground { get; set; } = "#FFFFFF";
        public string Cursor { get; set; } = "#FFFFFF";
        public string Selection { get; set; } = string.Empty;
        public List<string> Ansi { get; set; } = [];
        public UiThemePalette Ui { get; set; } = new("#000000", "#111111", "#FFFFFF", "#AAAAAA", "#3B82F6", "#333333", "#222222", "#333333", "#1E3A5F", "#101010");

        public static ThemeDto From(AppTheme theme) => new()
        {
            Id = theme.Id,
            Name = theme.Name,
            IsDark = theme.IsDark,
            Background = ToHex(theme.Terminal.Background),
            Foreground = ToHex(theme.Terminal.Foreground),
            Cursor = ToHex(theme.Terminal.Cursor),
            Selection = theme.Terminal.Selection is { } sel ? ToHex(sel) : string.Empty,
            Ansi = theme.Terminal.Ansi.Select(ToHex).ToList(),
            Ui = theme.Ui,
        };

        public AppTheme? ToTheme()
        {
            if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Name) || Ansi.Count != 16) return null;
            if (!TryParseHex(Background, out var bg) || !TryParseHex(Foreground, out var fg) || !TryParseHex(Cursor, out var cursor))
                return null;
            var ansi = new List<TerminalRgb>(16);
            foreach (var value in Ansi)
            {
                if (!TryParseHex(value, out var color)) return null;
                ansi.Add(color);
            }
            TerminalRgb? selection = null;
            if (!string.IsNullOrWhiteSpace(Selection))
            {
                if (!TryParseHex(Selection, out var selected)) return null;
                selection = selected;
            }
            var scheme = new TerminalColorScheme
            {
                Id = Id, Name = Name, IsDark = IsDark, Background = bg, Foreground = fg, Cursor = cursor, Ansi = ansi, Selection = selection,
            };
            var fallback = FromTerminalScheme(scheme, Name, Id);
            var ui = Ui is { } palette && new[]
            {
                palette.Background, palette.Panel, palette.Foreground, palette.Secondary, palette.Accent,
                palette.Border, palette.Hover, palette.Pressed, palette.TabActive, palette.TabInactive,
            }.All(value => TryParseHex(value, out _))
                ? palette
                : fallback.Ui;
            return new AppTheme(Id, Name, IsDark, scheme, ui);
        }
    }
}

/// <summary>Parses common-terminal style Xresources palettes into terminal color schemes.</summary>
public static partial class XresourcesPaletteImporter
{
    [GeneratedRegex(@"^(?:[^:]*\.)?(background|foreground|cursorColor|color(\d{1,2}))\s*:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex EntryRegex();

    public static TerminalColorScheme? Parse(string text, string? name = null, string? id = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var background = default(TerminalRgb?);
        var foreground = default(TerminalRgb?);
        var cursor = default(TerminalRgb?);
        var ansi = new TerminalRgb?[16];
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('!') || line.StartsWith('#')) continue;
            var match = EntryRegex().Match(line);
            if (!match.Success) continue;
            if (!ThemeCatalog.TryParseHex(match.Groups[3].Value.Trim(), out var color)) continue;
            var key = match.Groups[1].Value.ToLowerInvariant();
            if (key == "background") background = color;
            else if (key == "foreground") foreground = color;
            else if (key == "cursorcolor") cursor = color;
            else if (int.TryParse(match.Groups[2].Value, out var index) && index is >= 0 and < 16) ansi[index] = color;
        }
        if (background is null || foreground is null || ansi.Any(color => color is null)) return null;
        var resolvedAnsi = ansi.Select(color => color!.Value).ToArray();
        var schemeName = string.IsNullOrWhiteSpace(name) ? "Imported" : name.Trim();
        var schemeId = string.IsNullOrWhiteSpace(id) ? "xresources-" + Guid.NewGuid().ToString("N")[..8] : id.Trim();
        return new TerminalColorScheme
        {
            Id = schemeId,
            Name = schemeName,
            IsDark = RelativeLuminance(background.Value) < 0.5,
            Background = background.Value,
            Foreground = foreground.Value,
            Cursor = cursor ?? foreground.Value,
            Ansi = resolvedAnsi,
        };
    }

    private static double RelativeLuminance(TerminalRgb color)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255.0;
            return normalized <= 0.03928 ? normalized / 12.92 : Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }
}
