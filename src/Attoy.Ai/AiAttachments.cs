using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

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
            throw new AiAttachmentException("附件路径无效。");
        string fullPath;
        try { fullPath = Path.GetFullPath(path.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AiAttachmentException("附件路径无效。");
        }
        FileInfo info;
        try
        {
            info = new FileInfo(fullPath);
            if (!info.Exists) throw new AiAttachmentException("附件不存在。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new AiAttachmentException("无法读取附件信息。");
        }
        var extension = info.Extension.ToLowerInvariant();
        if (TryImageMediaType(extension, out var mediaType))
        {
            if (info.Length > AiAttachmentLimits.MaxImageBytes)
                throw new AiAttachmentException("图片附件超过 5 MiB 上限。");
            byte[] bytes;
            try { bytes = File.ReadAllBytes(fullPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AiAttachmentException("读取图片附件失败。");
            }
            if (!MatchesImageSignature(extension, bytes))
                throw new AiAttachmentException("图片附件内容与扩展名不匹配。");
            return new AiAttachment(info.Name, mediaType, true, info.Length, null, Convert.ToBase64String(bytes));
        }
        if (TryOfficeMediaType(extension, out var officeMediaType))
        {
            if (info.Length > AiAttachmentLimits.MaxOfficeBytes)
                throw new AiAttachmentException("Office 附件超过 8 MiB 上限。");
            var extracted = ExtractOfficeText(fullPath, extension);
            return new AiAttachment(info.Name, officeMediaType, false, info.Length, TruncateExtractedText(extracted), null);
        }
        if (extension is ".doc" or ".xls" or ".ppt")
            throw new AiAttachmentException("不支持旧版 Office 二进制格式（仅支持 docx/xlsx/pptx Office Open XML 文档）。");
        if (info.Length > AiAttachmentLimits.MaxTextFileBytes)
            throw new AiAttachmentException("文本附件超过 256 KiB 上限。");
        byte[] raw;
        try { raw = File.ReadAllBytes(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AiAttachmentException("读取文本附件失败。");
        }
        if (raw.Length == 0)
            return new AiAttachment(info.Name, "text/plain", false, 0, string.Empty);
        string text;
        try { text = StrictUtf8.GetString(raw); }
        catch (DecoderFallbackException)
        {
            throw new AiAttachmentException("不支持的文件类型（仅支持 UTF-8 文本、Office 文档 docx/xlsx/pptx 与 png/jpeg/gif/webp 图片）。");
        }
        if (text.Contains('\0'))
            throw new AiAttachmentException("不支持二进制附件（仅支持 UTF-8 文本、Office 文档与图片）。");
        return new AiAttachment(info.Name, "text/plain", false, info.Length, TruncateExtractedText(text), null);
    }

    private static string TruncateExtractedText(string text)
    {
        text ??= string.Empty;
        return text.Length > AiAttachmentLimits.MaxTextChars
            ? text[..AiAttachmentLimits.MaxTextChars] + "\n…（附件内容已截断）"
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
                throw new AiAttachmentException("Office 附件内部文件数量超过上限。");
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
            throw new AiAttachmentException("无法解析 Office 附件（请确认是有效的 docx/xlsx/pptx 文档）。");
        }
    }

    private static XDocument LoadXmlEntry(ZipArchive archive, string entryName, long totalBytes, out long updatedTotal)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new AiAttachmentException("Office 附件缺少必要内容：" + entryName);
        if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
            throw new AiAttachmentException("Office 附件内部文件过大。");
        updatedTotal = totalBytes + entry.Length;
        if (updatedTotal > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
            throw new AiAttachmentException("Office 附件解压后体积超过上限。");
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
            throw new AiAttachmentException("Office 附件内部文件过大。");
        totalBytes += entry.Length;
        if (totalBytes > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
            throw new AiAttachmentException("Office 附件解压后体积超过上限。");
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
            throw new AiAttachmentException("Excel 附件中未找到工作表。");
        var builder = new StringBuilder();
        foreach (var (entry, number) in sheets)
        {
            if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
                throw new AiAttachmentException("Office 附件内部文件过大。");
            totalBytes += entry.Length;
            if (totalBytes > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
                throw new AiAttachmentException("Office 附件解压后体积超过上限。");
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
            throw new AiAttachmentException("PowerPoint 附件中未找到幻灯片。");
        var builder = new StringBuilder();
        var totalBytes = 0L;
        foreach (var (entry, number) in slides)
        {
            if (entry.Length > AiAttachmentLimits.MaxOfficeEntryBytes)
                throw new AiAttachmentException("Office 附件内部文件过大。");
            totalBytes += entry.Length;
            if (totalBytes > AiAttachmentLimits.MaxOfficeTotalUncompressedBytes)
                throw new AiAttachmentException("Office 附件解压后体积超过上限。");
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
