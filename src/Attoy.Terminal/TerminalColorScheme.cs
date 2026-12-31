using Attoy.Core.I18n;

namespace Attoy.Terminal;

public readonly record struct TerminalRgb(byte R, byte G, byte B)
{
    public static TerminalRgb FromHex(uint value) =>
        new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
}

/// <summary>
/// One terminal color scheme: background, foreground, cursor and the sixteen ANSI
/// colors. Mirrors Motty's built-in colorScheme set; selection defaults follow the
/// scheme being dark (foreground tint) or light (ANSI blue tint).
/// </summary>
public sealed record TerminalColorScheme
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required bool IsDark { get; init; }
    public required TerminalRgb Background { get; init; }
    public required TerminalRgb Foreground { get; init; }
    public required TerminalRgb Cursor { get; init; }
    public required IReadOnlyList<TerminalRgb> Ansi { get; init; }
    public TerminalRgb? Selection { get; init; }

    public TerminalRgb SelectionColor => Selection ?? (IsDark ? Foreground : Ansi[4]);
    public double SelectionOpacity => Selection is null ? (IsDark ? 0.50 : 0.25) : 1.0;
}

/// <summary>Built-in terminal color schemes ported from Motty (ids and palettes match).</summary>
public static class TerminalSchemes
{
    public const string DefaultId = "default";

    public static TerminalColorScheme DefaultDark { get; } = Scheme(
        DefaultId, Localization.TCurrent("i18n.terminal_core.color_scheme.default"), true,
        0x0C0C0C, 0xD4D4D4, 0xE5E5E5,
        [
            0x000000, 0xCD3131, 0x0DBC79, 0xE5E510,
            0x2472C8, 0xBC3FBC, 0x11A8CD, 0xE5E5E5,
            0x666666, 0xF14C4C, 0x23D18B, 0xF5F543,
            0x3B8EEA, 0xD670D6, 0x29B8DB, 0xFFFFFF,
        ]);

    public static TerminalColorScheme DefaultLight { get; } = Scheme(
        DefaultId, Localization.TCurrent("i18n.terminal_core.color_scheme.default"), false,
        0xFFFFFF, 0x24292F, 0x0969DA,
        [
            0x24292F, 0xCF222E, 0x116329, 0x4D2D00,
            0x0969DA, 0x8250DF, 0x1B7C83, 0x6E7781,
            0x57606A, 0xA40E26, 0x1A7F37, 0x633C01,
            0x218BFF, 0xA475F9, 0x3192AA, 0x8C959F,
        ]);

    /// <summary>Named choices shown after "Default", in the same order as Motty.</summary>
    public static IReadOnlyList<TerminalColorScheme> BuiltIn { get; } =
    [
        Scheme("windows-terminal", "Windows Terminal", true,
            0x0C0C0C, 0xCCCCCC, 0xFFFFFF,
            [
                0x0C0C0C, 0xC50F1F, 0x13A10E, 0xC19C00,
                0x0037DA, 0x881798, 0x3A96DD, 0xCCCCCC,
                0x767676, 0xE74856, 0x16C60C, 0xF9F1A5,
                0x3B78FF, 0xB4009E, 0x61D6D6, 0xF2F2F2,
            ]),
        Scheme("dracula", "Dracula", true,
            0x282A36, 0xF8F8F2, 0xF8F8F2,
            [
                0x3B3D4D, 0xFF5555, 0x50FA7B, 0xF1FA8C,
                0xBD93F9, 0xFF79C6, 0x8BE9FD, 0xF8F8F2,
                0x6272A4, 0xFF6E6E, 0x69FF94, 0xFFFFA5,
                0xD6ACFF, 0xFF92DF, 0xA4FFFF, 0xFFFFFF,
            ]),
        Scheme("nord", "Nord", true,
            0x2E3440, 0xD8DEE9, 0xD8DEE9,
            [
                0x3B4252, 0xBF616A, 0xA3BE8C, 0xEBCB8B,
                0x81A1C1, 0xB48EAD, 0x88C0D0, 0xE5E9F0,
                0x4C566A, 0xD07A82, 0xB1CC9A, 0xF0D8A0,
                0x92B0CE, 0xC29DBD, 0x8FBCBB, 0xECEFF4,
            ]),
        Scheme("one-dark", "One Dark", true,
            0x282C34, 0xABB2BF, 0x528BFF,
            [
                0x3F4451, 0xE06C75, 0x98C379, 0xE5C07B,
                0x61AFEF, 0xC678DD, 0x56B6C2, 0xABB2BF,
                0x5C6370, 0xF07E87, 0xA9D48A, 0xF0CF8D,
                0x74BDF5, 0xD68AEA, 0x68C5D0, 0xFFFFFF,
            ]),
        Scheme("tokyo-night", "Tokyo Night", true,
            0x1A1B26, 0xC0CAF5, 0xC0CAF5,
            [
                0x32344A, 0xF7768E, 0x9ECE6A, 0xE0AF68,
                0x7AA2F7, 0xBB9AF7, 0x7DCCFF, 0xA9B1D6,
                0x414868, 0xFF899D, 0xB0E07C, 0xF0BD7A,
                0x8DB3FF, 0xCAABFF, 0x8FDBFF, 0xC0CAF5,
            ]),
        Scheme("gruvbox-dark", "Gruvbox Dark", true,
            0x282828, 0xEBDBB2, 0xEBDBB2,
            [
                0x3C3836, 0xCC241D, 0x98971A, 0xD79921,
                0x458588, 0xB16286, 0x689D6A, 0xA89984,
                0x928374, 0xFB4934, 0xB8BB26, 0xFABD2F,
                0x83A598, 0xD3869B, 0x8EC07C, 0xEBDBB2,
            ]),
        Scheme("monokai", "Monokai", true,
            0x272822, 0xF8F8F2, 0xF8F8F0,
            [
                0x3E3D32, 0xF92672, 0xA6E22E, 0xF4BF75,
                0x66D9EF, 0xAE81FF, 0xA1EFE4, 0xF8F8F2,
                0x75715E, 0xFF4D8D, 0xB8EE4F, 0xFFD08C,
                0x80E3F5, 0xC09DFF, 0xB8F6EE, 0xFFFFFF,
            ]),
        Scheme("solarized-dark", "Solarized Dark", true,
            0x002B36, 0x839496, 0x93A1A1,
            [
                0x073642, 0xDC322F, 0x859900, 0xB58900,
                0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
                0x586E75, 0xEC5F5C, 0xA3B600, 0xD9A400,
                0x4AA3E8, 0xE0509A, 0x3CC0B5, 0xFDF6E3,
            ]),
        Scheme("solarized-light", "Solarized Light", false,
            0xFDF6E3, 0x657B83, 0x586E75,
            [
                0x073642, 0xDC322F, 0x859900, 0xB58900,
                0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
                0x586E75, 0xCB4B16, 0x6B8100, 0x9A7300,
                0x1F77B8, 0xB02A6E, 0x1F8A82, 0x93A1A1,
            ]),
        Scheme("github-light", "GitHub Light", false,
            0xFFFFFF, 0x24292F, 0x0969DA,
            [
                0x24292F, 0xCF222E, 0x116329, 0x4D2D00,
                0x0969DA, 0x8250DF, 0x1B7C83, 0x6E7781,
                0x57606A, 0xA40E26, 0x1A7F37, 0x633C01,
                0x218BFF, 0xA475F9, 0x3192AA, 0x8C959F,
            ]),
        Scheme("one-light", "One Light", false,
            0xFAFAFA, 0x383A42, 0x526FFF,
            [
                0x383A42, 0xE45649, 0x50A14F, 0xC18401,
                0x4078F2, 0xA626A4, 0x0184BC, 0xA0A1A7,
                0x696C77, 0xE45649, 0x50A14F, 0x986801,
                0x4078F2, 0xA626A4, 0x0184BC, 0x565861,
            ]),
    ];

    private static readonly Dictionary<string, TerminalColorScheme> ById =
        BuiltIn.ToDictionary(scheme => scheme.Id, StringComparer.Ordinal);

    public static bool IsKnown(string? id) =>
        string.IsNullOrWhiteSpace(id) || id == DefaultId || ById.ContainsKey(id);

    /// <summary>
    /// Resolves a saved scheme id for the current window look. Empty/unknown ids fall
    /// back to the look-specific Default; named schemes are used as-is (a light scheme
    /// may be chosen for the dark look and vice versa, matching Motty).
    /// </summary>
    public static TerminalColorScheme Resolve(string? id, bool darkLook)
    {
        if (string.IsNullOrWhiteSpace(id) || id == DefaultId)
            return darkLook ? DefaultDark : DefaultLight;
        return ById.TryGetValue(id, out var scheme) ? scheme : darkLook ? DefaultDark : DefaultLight;
    }

    private static TerminalColorScheme Scheme(
        string id, string name, bool isDark,
        uint background, uint foreground, uint cursor,
        uint[] ansi)
    {
        if (ansi.Length != 16) throw new ArgumentException("a scheme needs 16 ANSI colors", nameof(ansi));
        return new TerminalColorScheme
        {
            Id = id,
            Name = name,
            IsDark = isDark,
            Background = TerminalRgb.FromHex(background),
            Foreground = TerminalRgb.FromHex(foreground),
            Cursor = TerminalRgb.FromHex(cursor),
            Ansi = ansi.Select(TerminalRgb.FromHex).ToArray(),
        };
    }
}
