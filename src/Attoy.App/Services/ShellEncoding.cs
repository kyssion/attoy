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

    public string Name => _encoding.WebName;
    public bool IsUtf8 => _encoding.CodePage == Encoding.UTF8.CodePage;

    public static ShellEncoding ForName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return new ShellEncoding(Encoding.UTF8);
        try
        {
            var normalized = name.Trim();
            if (normalized.Equals("utf8", StringComparison.OrdinalIgnoreCase)) normalized = "utf-8";
            var encoding = Encoding.GetEncoding(normalized, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
            return new ShellEncoding(encoding);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return new ShellEncoding(Encoding.UTF8);
        }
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
