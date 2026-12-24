namespace Attoy.Terminal;

public enum TerminalColorKind : byte
{
    Default,
    Indexed,
    Rgb,
}

public readonly record struct TerminalColor(TerminalColorKind Kind, byte Index, byte R, byte G, byte B)
{
    public static TerminalColor Default => default;
    public static TerminalColor Indexed(byte index) => new(TerminalColorKind.Indexed, index, 0, 0, 0);
    public static TerminalColor Rgb(byte r, byte g, byte b) => new(TerminalColorKind.Rgb, 0, r, g, b);
    public bool IsDefault => Kind == TerminalColorKind.Default;
}

public readonly record struct TerminalStyle(
    TerminalColor Foreground,
    TerminalColor Background,
    bool Bold = false,
    bool Dim = false,
    bool Italic = false,
    bool Underline = false,
    bool Inverse = false,
    bool Strike = false)
{
    public static TerminalStyle Default => default;

    public TerminalStyle WithForeground(TerminalColor color) => this with { Foreground = color };
    public TerminalStyle WithBackground(TerminalColor color) => this with { Background = color };

    public TerminalStyle WithoutAttributes() => new(Foreground, Background);
}

public readonly record struct TerminalCell(string Text, int Width, TerminalStyle Style, string? Link = null)
{
    public static TerminalCell Blank(TerminalStyle style = default) => new(" ", 1, style);
    public static TerminalCell Continuation(TerminalStyle style = default) => new("", 0, style);
    public bool IsContinuation => Width == 0;
    public bool IsBlank => !IsContinuation && (Text.Length == 0 || Text == " ");
}

/// <summary>Character display-width helper (combining marks 0, CJK/emoji wide 2).</summary>
public static class UnicodeWidth
{
    public static int GetWidth(int codePoint)
    {
        if (codePoint == 0) return 0;
        if (codePoint < 32 || (codePoint >= 0x7F && codePoint < 0xA0)) return 0; // controls handled elsewhere
        if (IsZeroWidth(codePoint)) return 0;
        if (IsWide(codePoint)) return 2;
        return 1;
    }

    private static bool IsZeroWidth(int cp) =>
        (cp >= 0x0300 && cp <= 0x036F) ||
        (cp >= 0x0483 && cp <= 0x0489) ||
        (cp >= 0x0591 && cp <= 0x05BD) ||
        (cp >= 0x0610 && cp <= 0x061A) ||
        (cp >= 0x064B && cp <= 0x065F) ||
        (cp >= 0x1AB0 && cp <= 0x1AFF) ||
        (cp >= 0x1DC0 && cp <= 0x1DFF) ||
        (cp >= 0x200B && cp <= 0x200F) ||
        cp == 0x200D ||
        (cp >= 0x20D0 && cp <= 0x20FF) ||
        (cp >= 0xFE00 && cp <= 0xFE0F) ||
        (cp >= 0xFE20 && cp <= 0xFE2F) ||
        (cp >= 0xE0100 && cp <= 0xE01EF);

    private static bool IsWide(int cp) =>
        (cp >= 0x1100 && cp <= 0x115F) ||
        cp is 0x2329 or 0x232A ||
        (cp >= 0x2E80 && cp <= 0x303E) ||
        (cp >= 0x3041 && cp <= 0x33FF) ||
        (cp >= 0x3400 && cp <= 0x4DBF) ||
        (cp >= 0x4E00 && cp <= 0xA4CF) ||
        (cp >= 0xA960 && cp <= 0xA97F) ||
        (cp >= 0xAC00 && cp <= 0xD7A3) ||
        (cp >= 0xF900 && cp <= 0xFAFF) ||
        (cp >= 0xFE10 && cp <= 0xFE19) ||
        (cp >= 0xFE30 && cp <= 0xFE6F) ||
        (cp >= 0xFF00 && cp <= 0xFF60) ||
        (cp >= 0xFFE0 && cp <= 0xFFE6) ||
        (cp >= 0x1F300 && cp <= 0x1FAFF) ||
        (cp >= 0x20000 && cp <= 0x3FFFD);
}
