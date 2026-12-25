using System.Text;

namespace Attoy.App.Services;

public sealed record DetectedTextFile(Encoding Encoding, int BomLength, string EncodingName, string NewLine, bool HasBom, bool IsBinary);

/// <summary>Detects common text encodings/BOM/newline style for the built-in editor and re-encodes on save.</summary>
public static class TextFileCodec
{
    static TextFileCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool LooksBinary(byte[] bytes)
    {
        if (bytes.Length == 0) return false;
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF))) return false;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return false;
        var probe = Math.Min(bytes.Length, 8192);
        for (var i = 0; i < probe; i++) if (bytes[i] == 0) return true;
        return false;
    }

    public static DetectedTextFile Detect(byte[] bytes)
    {
        if (LooksBinary(bytes))
            return new DetectedTextFile(new UTF8Encoding(false), 0, "二进制", "\n", false, true);
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
            return Build(new UTF32Encoding(false, false), 4, "UTF-32 LE", bytes);
        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return Build(new UTF32Encoding(true, false), 4, "UTF-32 BE", bytes);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Build(new UTF8Encoding(false), 3, "UTF-8 (BOM)", bytes);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Build(new UnicodeEncoding(false, false), 2, "UTF-16 LE", bytes);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Build(new UnicodeEncoding(true, false), 2, "UTF-16 BE", bytes);
        try
        {
            var strict = new UTF8Encoding(false, true);
            var text = strict.GetString(bytes);
            return new DetectedTextFile(strict, 0, "UTF-8", DetectNewLine(text), false, false);
        }
        catch (DecoderFallbackException) { }
        try
        {
            var gb = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var text = gb.GetString(bytes);
            return new DetectedTextFile(Encoding.GetEncoding("GB18030"), 0, "GB18030", DetectNewLine(text), false, false);
        }
        catch (Exception) { }
        var win = Encoding.GetEncoding("Windows-1252");
        var decoded = win.GetString(bytes);
        return new DetectedTextFile(win, 0, "Windows-1252", DetectNewLine(decoded), false, false);
    }

    private static DetectedTextFile Build(Encoding encoding, int bomLength, string name, byte[] bytes)
    {
        var text = encoding.GetString(bytes, bomLength, bytes.Length - bomLength);
        return new DetectedTextFile(encoding, bomLength, name, DetectNewLine(text), true, false);
    }

    public static string DetectNewLine(string text)
    {
        if (text.Contains("\r\n", StringComparison.Ordinal)) return "\r\n";
        if (text.Contains('\r')) return "\r";
        return "\n";
    }

    public static string DecodeText(byte[] bytes, DetectedTextFile detected) =>
        detected.BomLength > 0
            ? detected.Encoding.GetString(bytes, detected.BomLength, bytes.Length - detected.BomLength)
            : detected.Encoding.GetString(bytes);

    public static byte[] EncodeText(string text, DetectedTextFile detected, string newLine)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (newLine != "\n") normalized = normalized.Replace("\n", newLine);
        var body = detected.Encoding.GetBytes(normalized);
        if (!detected.HasBom && detected.BomLength == 0) return body;
        var preamble = detected.Encoding.GetPreamble();
        if (preamble.Length == 0)
        {
            preamble = detected.EncodingName switch
            {
                "UTF-8 (BOM)" => [0xEF, 0xBB, 0xBF],
                "UTF-16 LE" => [0xFF, 0xFE],
                "UTF-16 BE" => [0xFE, 0xFF],
                "UTF-32 LE" => [0xFF, 0xFE, 0x00, 0x00],
                "UTF-32 BE" => [0x00, 0x00, 0xFE, 0xFF],
                _ => [],
            };
        }
        if (preamble.Length == 0) return body;
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }
}
