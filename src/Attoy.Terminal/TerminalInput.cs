using System.Text;

namespace Attoy.Terminal;

[Flags]
public enum TerminalModifiers
{
    None = 0,
    Shift = 1,
    Alt = 2,
    Control = 4,
}

public enum TerminalKey
{
    Unknown,
    Up,
    Down,
    Left,
    Right,
    Home,
    End,
    PageUp,
    PageDown,
    Insert,
    Delete,
    Backspace,
    Enter,
    Tab,
    Escape,
    F1,
    F2,
    F3,
    F4,
    F5,
    F6,
    F7,
    F8,
    F9,
    F10,
    F11,
    F12,
}

/// <summary>Encodes keyboard and paste input into the byte sequences a terminal program expects.</summary>
public static class TerminalInput
{
    public static byte[] EncodeKey(TerminalKey key, TerminalModifiers modifiers = TerminalModifiers.None, bool applicationCursorKeys = false)
    {
        var mods = modifiers == TerminalModifiers.None ? 0 : 1 + ((int)modifiers & 7);
        string sequence = key switch
        {
            TerminalKey.Up => Cursor("A", mods, applicationCursorKeys),
            TerminalKey.Down => Cursor("B", mods, applicationCursorKeys),
            TerminalKey.Right => Cursor("C", mods, applicationCursorKeys),
            TerminalKey.Left => Cursor("D", mods, applicationCursorKeys),
            TerminalKey.Home => Cursor("H", mods, applicationCursorKeys),
            TerminalKey.End => Cursor("F", mods, applicationCursorKeys),
            TerminalKey.Insert => Tilde(2, mods),
            TerminalKey.Delete => Tilde(3, mods),
            TerminalKey.PageUp => Tilde(5, mods),
            TerminalKey.PageDown => Tilde(6, mods),
            TerminalKey.F1 => Function("P", 11, mods),
            TerminalKey.F2 => Function("Q", 12, mods),
            TerminalKey.F3 => Function("R", 13, mods),
            TerminalKey.F4 => Function("S", 14, mods),
            TerminalKey.F5 => Tilde(15, mods),
            TerminalKey.F6 => Tilde(17, mods),
            TerminalKey.F7 => Tilde(18, mods),
            TerminalKey.F8 => Tilde(19, mods),
            TerminalKey.F9 => Tilde(20, mods),
            TerminalKey.F10 => Tilde(21, mods),
            TerminalKey.F11 => Tilde(23, mods),
            TerminalKey.F12 => Tilde(24, mods),
            TerminalKey.Enter => "\r",
            TerminalKey.Tab => modifiers.HasFlag(TerminalModifiers.Shift) ? "\x1b[Z" : "\t",
            TerminalKey.Backspace => modifiers.HasFlag(TerminalModifiers.Alt) ? "\x1b\x7f" : "\x7f",
            TerminalKey.Escape => modifiers.HasFlag(TerminalModifiers.Alt) ? "\x1b\x1b" : "\x1b",
            _ => string.Empty,
        };
        if (key is TerminalKey.Enter or TerminalKey.Tab && modifiers.HasFlag(TerminalModifiers.Alt))
            sequence = "\x1b" + sequence;
        return Encoding.UTF8.GetBytes(sequence);
    }

    private static string Cursor(string final, int mods, bool application)
    {
        if (mods == 0)
            return application ? "\x1bO" + final : "\x1b[" + final;
        return $"\x1b[1;{mods}{final}";
    }

    private static string Tilde(int code, int mods) =>
        mods == 0 ? $"\x1b[{code}~" : $"\x1b[{code};{mods}~";

    private static string Function(string letter, int tildeCode, int mods)
    {
        if (mods == 0) return "\x1bO" + letter;
        if (tildeCode is >= 11 and <= 14) return $"\x1b[1;{mods}{letter}";
        return $"\x1b[{tildeCode};{mods}~";
    }

    /// <summary>Encodes a win32-input-mode key report: CSI Vk;Sc;Uc;Kd;Cs;Rc _.</summary>
    public static byte[] EncodeWin32Key(int virtualKey, int scanCode, int unicode, int keyDown, int controlState, int repeat = 1) =>
        Encoding.ASCII.GetBytes($"\x1b[{Math.Clamp(virtualKey, 0, 255)};{Math.Clamp(scanCode, 0, 255)};{Math.Clamp(unicode, 0, 65535)};{(keyDown != 0 ? 1 : 0)};{Math.Clamp(controlState, 0, 255)};{Math.Clamp(repeat, 1, 255)}_");

    /// <summary>Encodes a Kitty keyboard protocol CSI-u key event.</summary>
    public static byte[] EncodeKittyKey(int keyCode, TerminalModifiers modifiers = TerminalModifiers.None, int eventType = 1)
    {
        var mods = modifiers == TerminalModifiers.None ? 0 : 1 + ((int)modifiers & 7);
        var text = mods == 0 && eventType == 1
            ? $"\x1b[{keyCode}u"
            : eventType == 1
                ? $"\x1b[{keyCode};{mods}u"
                : $"\x1b[{keyCode};{(mods == 0 ? 1 : mods)}:{eventType}u";
        return Encoding.ASCII.GetBytes(text);
    }

    /// <summary>Encodes a control character (Ctrl+letter), with optional Alt prefix.</summary>
    public static byte[] EncodeControl(char letter, bool alt = false)
    {
        var upper = char.ToUpperInvariant(letter);
        if (upper is < 'A' or > 'Z' && letter is not (' ' or '@' or '[' or '\\' or ']' or '^' or '_'))
            return [];
        byte code = upper switch
        {
            >= 'A' and <= 'Z' => (byte)(upper - 'A' + 1),
            ' ' => 0,
            '@' => 0,
            '[' => 27,
            '\\' => 28,
            ']' => 29,
            '^' => 30,
            '_' => 31,
            _ => 0,
        };
        return alt ? [0x1b, code] : [code];
    }

    /// <summary>Encodes pasted text; wraps in bracketed-paste markers when the program enabled it.</summary>
    public static byte[] EncodePaste(string text, bool bracketedPaste)
    {
        var normalized = text.Replace("\r\n", "\r").Replace('\n', '\r');
        var body = Encoding.UTF8.GetBytes(normalized);
        if (!bracketedPaste) return body;
        var start = Encoding.ASCII.GetBytes("\x1b[200~");
        var end = Encoding.ASCII.GetBytes("\x1b[201~");
        var result = new byte[start.Length + body.Length + end.Length];
        Buffer.BlockCopy(start, 0, result, 0, start.Length);
        Buffer.BlockCopy(body, 0, result, start.Length, body.Length);
        Buffer.BlockCopy(end, 0, result, start.Length + body.Length, end.Length);
        return result;
    }

    /// <summary>
    /// Encodes a mouse report. Column/row are zero-based terminal cells. Button: 0 left, 1 middle,
    /// 2 right, 64 wheel up, 65 wheel down. SGR mode uses CSI &lt; b ; x ; y M/m.
    /// </summary>
    public static byte[] EncodeMouse(
        int button, int column, int row, bool release = false, bool sgr = false,
        TerminalModifiers modifiers = TerminalModifiers.None, bool motion = false)
    {
        var mods = ((int)modifiers & 7) << 2;
        var code = button + (motion ? 32 : 0) + mods;
        if (sgr)
        {
            var suffix = release ? 'm' : 'M';
            return Encoding.ASCII.GetBytes($"\x1b[<{code};{column + 1};{row + 1}{suffix}");
        }
        var x10Button = release ? 3 : button;
        var cb = 32 + x10Button + (motion ? 32 : 0) + mods;
        var cx = Math.Clamp(column + 1 + 32, 32, 255);
        var cy = Math.Clamp(row + 1 + 32, 32, 255);
        return [(byte)0x1b, (byte)'[', (byte)'M', (byte)Math.Clamp(cb, 0, 255), (byte)cx, (byte)cy];
    }

    /// <summary>urxvt (1015) mouse encoding: ESC [ M + UTF-8 codepoints (32+code, 33+col, 33+row).</summary>
    public static byte[] EncodeMouseUrxvt(
        int button, int column, int row, bool release = false,
        TerminalModifiers modifiers = TerminalModifiers.None, bool motion = false)
    {
        var mods = ((int)modifiers & 7) << 2;
        var x10Button = release ? 3 : button;
        var cb = 32 + x10Button + (motion ? 32 : 0) + mods;
        var x = 33 + column;
        var y = 33 + row;
        var sb = new StringBuilder();
        sb.Append("\x1b[M");
        sb.Append(char.ConvertFromUtf32(cb));
        sb.Append(char.ConvertFromUtf32(x));
        sb.Append(char.ConvertFromUtf32(y));
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>Plain typed text: newlines become CR and Alt prefixes ESC.</summary>
    public static byte[] EncodeText(string text, bool alt = false)
    {
        if (text.Length == 0) return [];
        var normalized = text.Replace("\r\n", "\r").Replace('\n', '\r');
        var bytes = Encoding.UTF8.GetBytes(normalized);
        if (!alt) return bytes;
        var prefixed = new byte[bytes.Length + 1];
        prefixed[0] = 0x1b;
        Buffer.BlockCopy(bytes, 0, prefixed, 1, bytes.Length);
        return prefixed;
    }
}
