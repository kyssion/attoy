using System.Text;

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
}

/// <summary>Loads user-selected local text/image files with strict type and size bounds.</summary>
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
            throw new AiAttachmentException("不支持的文件类型（仅支持 UTF-8 文本与 png/jpeg/gif/webp 图片）。");
        }
        if (text.Contains('\0'))
            throw new AiAttachmentException("不支持二进制附件（仅支持 UTF-8 文本与图片）。");
        if (text.Length > AiAttachmentLimits.MaxTextChars)
            text = text[..AiAttachmentLimits.MaxTextChars] + "\n…（附件内容已截断）";
        return new AiAttachment(info.Name, "text/plain", false, info.Length, text, null);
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
