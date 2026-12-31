using System.Text;

namespace Attoy.App.Services;

public sealed record DetectedTextFile(Encoding Encoding, int BomLength, string EncodingName, string NewLine, bool HasBom, bool IsBinary);

public sealed record TextEncodingChoice(string Name, int CodePage, bool EmitBom);

/// <summary>Detects common text encodings/BOM/newline style for the built-in editor and re-encodes on save.</summary>
public static class TextFileCodec
{
    static TextFileCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Selectable editor encodings (15 entries including UTF BOM variants and CJK/Latin code pages).</summary>
    public static IReadOnlyList<TextEncodingChoice> EncodingChoices { get; } =
    [
        new("UTF-8", 65001, false),
        new("UTF-8 (BOM)", 65001, true),
        new("UTF-16 LE", 1200, true),
        new("UTF-16 BE", 1201, true),
        new("UTF-32 LE", 12000, true),
        new("UTF-32 BE", 12001, true),
        new("GB18030", 54936, false),
        new("GBK", 936, false),
        new("Big5", 950, false),
        new("Shift_JIS", 932, false),
        new("EUC-JP", 51932, false),
        new("EUC-KR", 949, false),
        new("ISO-8859-1", 28591, false),
        new("Windows-1252", 1252, false),
        new("KOI8-R", 20866, false),
    ];

    public static IReadOnlyList<string> EncodingNames { get; } = EncodingChoices.Select(choice => choice.Name).ToList();

    public static TextEncodingChoice FindChoice(string? name) =>
        EncodingChoices.FirstOrDefault(choice => string.Equals(choice.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? EncodingChoices[0];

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
            return new DetectedTextFile(new UTF8Encoding(false, true), 0, Localization.TCurrent("i18n.service.text_codec.binary"), "\n", false, true);
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
            return Build(CreateEncoding(FindChoice("UTF-32 LE")), 4, "UTF-32 LE", bytes);
        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return Build(CreateEncoding(FindChoice("UTF-32 BE")), 4, "UTF-32 BE", bytes);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Build(new UTF8Encoding(false, true), 3, "UTF-8 (BOM)", bytes);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Build(CreateEncoding(FindChoice("UTF-16 LE")), 2, "UTF-16 LE", bytes);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Build(CreateEncoding(FindChoice("UTF-16 BE")), 2, "UTF-16 BE", bytes);
        try
        {
            var strict = new UTF8Encoding(false, true);
            var text = strict.GetString(bytes);
            return new DetectedTextFile(strict, 0, "UTF-8", DetectNewLine(text), false, false);
        }
        catch (DecoderFallbackException) { }
        foreach (var candidate in new[] { "GB18030", "Big5", "Shift_JIS", "EUC-JP", "EUC-KR" })
        {
            try
            {
                var encoding = CreateEncoding(FindChoice(candidate));
                var text = encoding.GetString(bytes);
                return new DetectedTextFile(encoding, 0, candidate, DetectNewLine(text), false, false);
            }
            catch (DecoderFallbackException) { }
        }
        try
        {
            var win = CreateEncoding(FindChoice("Windows-1252"));
            var decoded = win.GetString(bytes);
            return new DetectedTextFile(win, 0, "Windows-1252", DetectNewLine(decoded), false, false);
        }
        catch (DecoderFallbackException)
        {
            var latin = CreateEncoding(FindChoice("ISO-8859-1"));
            var decoded = latin.GetString(bytes);
            return new DetectedTextFile(latin, 0, "ISO-8859-1", DetectNewLine(decoded), false, false);
        }
    }

    private static DetectedTextFile Build(Encoding encoding, int bomLength, string name, byte[] bytes)
    {
        var text = encoding.GetString(bytes, bomLength, bytes.Length - bomLength);
        return new DetectedTextFile(encoding, bomLength, name, DetectNewLine(text), true, false);
    }

    public static (DetectedTextFile Detected, string Text) DecodeAs(byte[] bytes, string encodingName)
    {
        var choice = FindChoice(encodingName);
        var encoding = CreateEncoding(choice);
        var familyBom = choice.CodePage switch
        {
            65001 => new byte[] { 0xEF, 0xBB, 0xBF },
            1200 => new byte[] { 0xFF, 0xFE },
            1201 => new byte[] { 0xFE, 0xFF },
            12000 => new byte[] { 0xFF, 0xFE, 0x00, 0x00 },
            12001 => new byte[] { 0x00, 0x00, 0xFE, 0xFF },
            _ => [],
        };
        var skip = familyBom.Length > 0 && bytes.AsSpan().StartsWith(familyBom) ? familyBom.Length : 0;
        var text = encoding.GetString(bytes, skip, bytes.Length - skip);
        var detected = new DetectedTextFile(
            encoding,
            choice.EmitBom ? familyBom.Length : 0,
            choice.Name,
            DetectNewLine(text),
            choice.EmitBom,
            false);
        return (detected, text);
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

    public static byte[] EncodeAs(string text, string encodingName)
    {
        var choice = FindChoice(encodingName);
        var encoding = CreateEncoding(choice);
        var detected = new DetectedTextFile(
            encoding,
            choice.EmitBom ? FamilyBomLength(choice) : 0,
            choice.Name,
            DetectNewLine(text),
            choice.EmitBom,
            false);
        return EncodeText(text, detected, detected.NewLine);
    }

    private static int FamilyBomLength(TextEncodingChoice choice) => choice.CodePage switch
    {
        65001 => 3,
        1200 or 1201 => 2,
        12000 or 12001 => 4,
        _ => 0,
    };

    public static byte[] EncodeText(string text, DetectedTextFile detected, string newLine)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (newLine != "\n") normalized = normalized.Replace("\n", newLine);
        byte[] body;
        try
        {
            body = detected.Encoding.GetBytes(normalized);
        }
        catch (EncoderFallbackException ex)
        {
            throw new EncoderFallbackException(Localization.FormatCurrent("i18n.service.text_codec.encode_unrepresentable", detected.EncodingName, ex.Message), ex);
        }
        var roundtrip = detected.Encoding.GetString(body);
        if (!string.Equals(roundtrip, normalized, StringComparison.Ordinal))
            throw new EncoderFallbackException(Localization.FormatCurrent("i18n.service.text_codec.encode_roundtrip", detected.EncodingName));
        if (!detected.HasBom && detected.BomLength == 0) return body;
        var preamble = detected.Encoding.GetPreamble();
        if (preamble.Length == 0) preamble = BomForName(detected.EncodingName);
        if (preamble.Length == 0) return body;
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }

    private static Encoding CreateEncoding(TextEncodingChoice choice) => choice.CodePage switch
    {
        65001 => new UTF8Encoding(false, true),
        1200 => new UnicodeEncoding(false, true, true),
        1201 => new UnicodeEncoding(true, true, true),
        12000 => new UTF32Encoding(false, true, true),
        12001 => new UTF32Encoding(true, true, true),
        _ => Encoding.GetEncoding(choice.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
    };

    private static byte[] BomForName(string name) => name switch
    {
        "UTF-8 (BOM)" => [0xEF, 0xBB, 0xBF],
        "UTF-16 LE" => [0xFF, 0xFE],
        "UTF-16 BE" => [0xFE, 0xFF],
        "UTF-32 LE" => [0xFF, 0xFE, 0x00, 0x00],
        "UTF-32 BE" => [0x00, 0x00, 0xFE, 0xFF],
        _ => [],
    };
    public static string? DetectUnsupportedKind(byte[] bytes)
    {
        if (bytes.Length >= 16 && bytes.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8))
            return Localization.TCurrent("i18n.service.text_codec.kind_sqlite");
        if (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K' && bytes[2] == 3 && bytes[3] == 4)
            return Localization.TCurrent("i18n.service.text_codec.kind_zip_office");
        if (bytes.Length >= 4 && bytes[0] == 0x7F && bytes[1] == 'E' && bytes[2] == 'L' && bytes[3] == 'F')
            return Localization.TCurrent("i18n.service.text_codec.kind_elf");
        if (bytes.Length >= 2 && ((bytes[0] == 0x1F && bytes[1] == 0x8B) || (bytes[0] == 'B' && bytes[1] == 'Z')))
            return Localization.TCurrent("i18n.service.text_codec.kind_compressed");
        if (bytes.Length >= 4 && bytes[0] == '%' && bytes[1] == 'P' && bytes[2] == 'D' && bytes[3] == 'F')
            return Localization.TCurrent("i18n.service.text_codec.kind_pdf");
        return null;
    }

}
