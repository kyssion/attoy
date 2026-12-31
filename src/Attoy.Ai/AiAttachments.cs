using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Attoy.Core.I18n;

namespace Attoy.Ai;

/// <summary>One bounded local file attached to an AI user message.</summary>
public sealed record AiAttachment(
    string Name,
    string MediaType,
    bool IsImage,
    long SizeBytes,
    string? Text = null,
    string? Base64Data = null);

public sealed class AiAttachmentException : Exception
{
    public AiAttachmentException(string message) : base(message) { }
}

public static class AiAttachmentLimits
{
    public const int MaxPerMessage = 8;
    public const int MaxTextFileBytes = 256 * 1024;
    public const int MaxTextChars = 12000;
    public const int MaxImageBytes = 5 * 1024 * 1024;
    public const int MaxOfficeBytes = 8 * 1024 * 1024;
    public const long MaxOfficeEntryBytes = 16L * 1024 * 1024;
    public const long MaxOfficeTotalUncompressedBytes = 32L * 1024 * 1024;
    public const int MaxOfficeZipEntries = 2000;
}

/// <summary>Loads user-selected local text/image/Office Open XML files with strict type, size and zip/XML bounds.</summary>
public static class AiAttachmentLoader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static AiAttachment Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.attachment_invalid_path"));
        string fullPath;
        try { fullPath = Path.GetFullPath(path.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.attachment_invalid_path"));
        }
        FileInfo info;
        try
        {
            info = new FileInfo(fullPath);
            if (!info.Exists) throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.attachment_not_found"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.attachment_info_read_failed"));
        }
        var extension = info.Extension.ToLowerInvariant();
        if (TryImageMediaType(extension, out var mediaType))
        {
            if (info.Length > AiAttachmentLimits.MaxImageBytes)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.image_attachment_too_large"));
            byte[] bytes;
            try { bytes = File.ReadAllBytes(fullPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.image_attachment_read_failed"));
            }
            if (!MatchesImageSignature(extension, bytes))
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.image_attachment_signature_mismatch"));
            return new AiAttachment(info.Name, mediaType, true, info.Length, null, Convert.ToBase64String(bytes));
        }
        if (TryOfficeMediaType(extension, out var officeMediaType))
        {
            if (info.Length > AiAttachmentLimits.MaxOfficeBytes)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_too_large"));
            var extracted = ExtractOfficeText(fullPath, extension);
            return new AiAttachment(info.Name, officeMediaType, false, info.Length, TruncateExtractedText(extracted), null);
        }
        if (extension is ".doc" or ".xls" or ".ppt")
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.legacy_office_binary_unsupported"));
        if (info.Length > AiAttachmentLimits.MaxTextFileBytes)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.text_attachment_too_large"));
        byte[] raw;
        try { raw = File.ReadAllBytes(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.text_attachment_read_failed"));
        }
        if (raw.Length == 0)
            return new AiAttachment(info.Name, "text/plain", false, 0, string.Empty);
        string text;
        try { text = StrictUtf8.GetString(raw); }
        catch (DecoderFallbackException)
        {
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.unsupported_file_type"));
        }
        if (text.Contains('\0'))
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.binary_attachment_unsupported"));
        return new AiAttachment(info.Name, "text/plain", false, info.Length, TruncateExtractedText(text), null);
    }

    private static string TruncateExtractedText(string text)
    {
        text ??= string.Empty;
        return text.Length > AiAttachmentLimits.MaxTextChars
            ? text[..AiAttachmentLimits.MaxTextChars] + Localization.TCurrent("i18n.ai_core.attachment_truncated_suffix")
            : text;
    }

    private static bool TryOfficeMediaType(string extension, out string mediaType)
    {
        switch (extension)
        {
            case ".docx":
                mediaType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                return true;
            case ".xlsx":
                mediaType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                return true;
            case ".pptx":
                mediaType = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
                return true;
            default:
                mediaType = string.Empty;
                return false;
        }
    }

    private static string ExtractOfficeText(string path, string extension)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count > AiAttachmentLimits.MaxOfficeZipEntries)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_too_many_entries"));
            return extension switch
            {
                ".docx" => ExtractDocxText(archive),
                ".xlsx" => ExtractXlsxText(archive),
                ".pptx" => ExtractPptxText(archive),
                _ => string.Empty,
            };
        }
        catch (AiAttachmentException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or XmlException or NotSupportedException)
        {
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_parse_failed"));
        }
    }

    private static XDocument LoadXmlEntry(ZipArchive archive, string entryName, long totalBytes, out long updatedTotal)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new AiAttachmentException(Localization.FormatCurrent("i18n.ai_core.office_attachment_missing_content", entryName));
        if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_entry_too_large"));
        updatedTotal = totalBytes + entry.Length;
        if (updatedTotal > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_total_too_large"));
        using var stream = entry.Open();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CheckCharacters = true,
        };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static bool TryLoadOptionalXmlEntry(ZipArchive archive, string entryName, ref long totalBytes, out XDocument? document)
    {
        document = null;
        var entry = archive.GetEntry(entryName);
        if (entry is null) return false;
        if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_entry_too_large"));
        totalBytes += entry.Length;
        if (totalBytes > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_total_too_large"));
        using var stream = entry.Open();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CheckCharacters = true,
        };
        using var reader = XmlReader.Create(stream, settings);
        document = XDocument.Load(reader, LoadOptions.None);
        return true;
    }

    private static string ExtractDocxText(ZipArchive archive)
    {
        var document = LoadXmlEntry(archive, "word/document.xml", 0, out _);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var builder = new StringBuilder();
        foreach (var paragraph in document.Descendants(w + "p"))
        {
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == w + "t") builder.Append(node.Value);
                else if (node.Name == w + "tab") builder.Append('\t');
                else if (node.Name == w + "br" || node.Name == w + "cr") builder.Append('\n');
            }
            builder.Append('\n');
        }
        return builder.ToString().Trim();
    }

    private static string ExtractXlsxText(ZipArchive archive)
    {
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var totalBytes = 0L;
        var sharedStrings = new List<string>();
        if (TryLoadOptionalXmlEntry(archive, "xl/sharedStrings.xml", ref totalBytes, out var sharedDoc) && sharedDoc is not null)
        {
            foreach (var si in sharedDoc.Descendants(x + "si"))
                sharedStrings.Add(string.Concat(si.Descendants(x + "t").Select(t => t.Value)));
        }
        var sheets = archive.Entries
            .Select(entry => (Entry: entry, Number: SheetNumber(entry.FullName)))
            .Where(item => item.Number > 0 && item.Entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) &&
                           item.Entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Number)
            .ToList();
        if (sheets.Count == 0)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.excel_attachment_no_worksheets"));
        var builder = new StringBuilder();
        foreach (var (entry, number) in sheets)
        {
            if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_entry_too_large"));
            totalBytes += entry.Length;
            if (totalBytes > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_total_too_large"));
            XDocument sheetDoc;
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true }))
                sheetDoc = XDocument.Load(reader, LoadOptions.None);
            if (sheets.Count > 1) builder.Append("[Sheet ").Append(number).Append("]\n");
            foreach (var row in sheetDoc.Descendants(x + "row"))
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements(x + "c"))
                {
                    var type = cell.Attribute("t")?.Value;
                    var value = type switch
                    {
                        "s" => int.TryParse(cell.Element(x + "v")?.Value, out var index) && index >= 0 && index < sharedStrings.Count
                            ? sharedStrings[index] : string.Empty,
                        "inlineStr" => string.Concat(cell.Descendants(x + "t").Select(t => t.Value)),
                        "b" => cell.Element(x + "v")?.Value == "1" ? "TRUE" : "FALSE",
                        _ => cell.Element(x + "v")?.Value ?? string.Empty,
                    };
                    cells.Add(value);
                }
                while (cells.Count > 0 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
                if (cells.Count > 0) builder.Append(string.Join('\t', cells)).Append('\n');
            }
        }
        return builder.ToString().Trim();
    }

    private static int SheetNumber(string name)
    {
        var match = Regex.Match(name, @"sheet(\d+)\.xml$", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var number) ? number : 0;
    }

    private static string ExtractPptxText(ZipArchive archive)
    {
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var slides = archive.Entries
            .Select(entry => (Entry: entry, Number: SlideNumber(entry.FullName)))
            .Where(item => item.Number > 0)
            .OrderBy(item => item.Number)
            .ToList();
        if (slides.Count == 0)
            throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.powerpoint_attachment_no_slides"));
        var builder = new StringBuilder();
        var totalBytes = 0L;
        foreach (var (entry, number) in slides)
        {
            if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_entry_too_large"));
            totalBytes += entry.Length;
            if (totalBytes > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
                throw new AiAttachmentException(Localization.TCurrent("i18n.ai_core.office_attachment_total_too_large"));
            XDocument slideDoc;
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true }))
                slideDoc = XDocument.Load(reader, LoadOptions.None);
            if (slides.Count > 1) builder.Append("[Slide ").Append(number).Append("]\n");
            foreach (var paragraph in slideDoc.Descendants(a + "p"))
            {
                var text = string.Concat(paragraph.Descendants(a + "t").Select(t => t.Value));
                if (text.Length > 0) builder.Append(text).Append('\n');
            }
        }
        return builder.ToString().Trim();
    }

    private static int SlideNumber(string name)
    {
        var match = Regex.Match(name, @"^ppt/slides/slide(\d+)\.xml$", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var number) ? number : 0;
    }

    private static bool TryImageMediaType(string extension, out string mediaType)
    {
        switch (extension)
        {
            case ".png": mediaType = "image/png"; return true;
            case ".jpg":
            case ".jpeg": mediaType = "image/jpeg"; return true;
            case ".gif": mediaType = "image/gif"; return true;
            case ".webp": mediaType = "image/webp"; return true;
            default: mediaType = string.Empty; return false;
        }
    }

    private static bool MatchesImageSignature(string extension, byte[] bytes) => extension switch
    {
        ".png" => bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                  bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A,
        ".jpg" or ".jpeg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
        ".gif" => bytes.Length >= 6 && (Encoding.ASCII.GetString(bytes, 0, 6) is "GIF87a" or "GIF89a"),
        ".webp" => bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" &&
                   Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP",
        _ => false,
    };
}
