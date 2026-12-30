using System.Text;

namespace Attoy.App.Services;

/// <summary>
/// Converts between the UTF-8 byte stream used by Attoy.Terminal and a legacy
/// connection encoding configured on a host (for example GBK or Shift_JIS).
/// </summary>
public sealed class ShellEncoding
{
    static ShellEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private readonly Encoding _encoding;

    private ShellEncoding(Encoding encoding) => _encoding = encoding;

    public static IReadOnlyList<string> SupportedNames { get; } =
    [
        "utf-8", "utf-16", "gbk", "gb18030", "big5", "shift_jis", "euc-jp", "euc-kr",
        "windows-1252", "iso-8859-1", "koi8-r", "ibm866",
    ];

    public string Name => _encoding.CodePage switch
    {
        936 => "gbk",
        _ => _encoding.WebName,
    };
    public bool IsUtf8 => _encoding.CodePage == Encoding.UTF8.CodePage;

    public static bool TryForName(string? name, out ShellEncoding encoding)
    {
        encoding = new ShellEncoding(Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(name)) return true;
        try
        {
            var normalized = name.Trim().ToLowerInvariant();
            if (normalized is "utf8" or "utf-8") normalized = "utf-8";
            var candidate = Encoding.GetEncoding(normalized, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
            encoding = new ShellEncoding(candidate);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static ShellEncoding ForName(string? name)
    {
        TryForName(name, out var encoding);
        return encoding;
    }

    /// <summary>Converts bytes received from the shell into UTF-8 bytes for the terminal emulator.</summary>
    public byte[] ToEmulator(ReadOnlySpan<byte> raw)
    {
        if (IsUtf8) return raw.ToArray();
        return Encoding.UTF8.GetBytes(_encoding.GetString(raw));
    }

    /// <summary>Converts UTF-8 bytes produced by terminal input into the shell's encoding.</summary>
    public byte[] FromEmulator(ReadOnlySpan<byte> utf8)
    {
        if (IsUtf8) return utf8.ToArray();
        return _encoding.GetBytes(Encoding.UTF8.GetString(utf8));
    }

    public byte[] EncodeText(string text) => _encoding.GetBytes(text);
}
