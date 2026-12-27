namespace Attoy.App.Services;

/// <summary>Resolves Markdown image references against the document's local or remote backend.</summary>
public static class MarkdownDocumentResources
{
    public static string ResolveImagePath(IFileBackend backend, string documentPath, string url)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (string.IsNullOrWhiteSpace(documentPath)) throw new ArgumentException("文档路径不能为空。", nameof(documentPath));
        var cleaned = (url ?? string.Empty).Trim();
        if (cleaned.Length == 0) throw new ArgumentException("图片地址为空。", nameof(url));
        if (cleaned.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("//", StringComparison.Ordinal))
            throw new NotSupportedException("Markdown 预览仅支持加载当前文件所在本地/远程后端的相对或绝对路径图片。");
        var queryOrFragment = cleaned.IndexOfAny(['?', '#']);
        if (queryOrFragment >= 0) cleaned = cleaned[..queryOrFragment];
        if (cleaned.Length == 0) throw new ArgumentException("图片地址为空。", nameof(url));
        var decoded = DecodePath(cleaned.Replace('\\', '/'));
        if (decoded.Length == 0) throw new ArgumentException("图片地址为空。", nameof(url));
        var resolved = decoded.StartsWith('/')
            ? backend.Combine("/", decoded.TrimStart('/'))
            : backend.Combine(backend.Parent(backend.Normalize(documentPath)), decoded);
        return backend.Normalize(resolved);
    }

    private static string DecodePath(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return value; }
    }
}

/// <summary>Maps a scroll offset between source and preview panes by scrollable-range ratio.</summary>
public static class MarkdownScrollSync
{
    public static double MapOffset(
        double sourceOffset, double sourceExtent, double sourceViewport,
        double targetExtent, double targetViewport)
    {
        var sourceRange = Math.Max(0, sourceExtent - sourceViewport);
        var targetRange = Math.Max(0, targetExtent - targetViewport);
        if (sourceRange <= 0 || targetRange <= 0) return 0;
        var ratio = Math.Clamp(sourceOffset / sourceRange, 0, 1);
        return ratio * targetRange;
    }
}
