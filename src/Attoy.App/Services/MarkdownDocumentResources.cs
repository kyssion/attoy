namespace Attoy.App.Services;

/// <summary>Resolves Markdown image references against the document's local or remote backend.</summary>
public static class MarkdownDocumentResources
{
    public static string ResolveImagePath(IFileBackend backend, string documentPath, string url)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (string.IsNullOrWhiteSpace(documentPath)) throw new ArgumentException(Localization.TCurrent("i18n.service.markdown.doc_path_empty"), nameof(documentPath));
        var cleaned = (url ?? string.Empty).Trim();
        if (cleaned.Length == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.markdown.image_url_empty"), nameof(url));
        if (cleaned.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            cleaned.StartsWith("//", StringComparison.Ordinal))
            throw new NotSupportedException(Localization.TCurrent("i18n.service.markdown.unsupported_image_source"));
        var queryOrFragment = cleaned.IndexOfAny(['?', '#']);
        if (queryOrFragment >= 0) cleaned = cleaned[..queryOrFragment];
        if (cleaned.Length == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.markdown.image_url_empty"), nameof(url));
        var decoded = DecodePath(cleaned.Replace('\\', '/'));
        if (decoded.Length == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.markdown.image_url_empty"), nameof(url));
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

    /// <summary>Piecewise-linear mapping between source and preview content anchors; falls back to ratio when empty.</summary>
    public static double MapByAnchors(
        double sourceOffset,
        IReadOnlyList<(double Source, double Target)> anchors,
        double sourceRange,
        double targetRange)
    {
        if (sourceRange <= 0 || targetRange <= 0) return 0;
        var source = Math.Clamp(sourceOffset, 0, sourceRange);
        if (anchors.Count == 0) return source / sourceRange * targetRange;
        var ordered = anchors
            .Where(a => a.Source >= 0 && a.Target >= 0)
            .OrderBy(a => a.Source)
            .ToList();
        (double Source, double Target) previous = (0, 0);
        foreach (var anchor in ordered)
        {
            if (anchor.Source <= 0) { previous = (0, Math.Clamp(anchor.Target, 0, targetRange)); continue; }
            if (anchor.Source >= sourceRange)
            {
                var endTarget = Math.Clamp(anchor.Target, 0, targetRange);
                if (source <= previous.Source) return previous.Target;
                var endRatio = (Math.Clamp(anchor.Target, 0, targetRange) - previous.Target) / (anchor.Source - previous.Source);
                return Math.Clamp(previous.Target + (source - previous.Source) * endRatio, 0, targetRange);
            }
            if (source <= anchor.Source)
            {
                if (anchor.Source <= previous.Source) return Math.Clamp(anchor.Target, 0, targetRange);
                var ratio = (ClampTarget(anchor.Target, targetRange) - previous.Target) / (anchor.Source - previous.Source);
                return Math.Clamp(previous.Target + (source - previous.Source) * ratio, 0, targetRange);
            }
            previous = (anchor.Source, ClampTarget(anchor.Target, targetRange));
        }
        if (previous.Source >= sourceRange) return previous.Target;
        var tailRatio = (targetRange - previous.Target) / (sourceRange - previous.Source);
        return Math.Clamp(previous.Target + (source - previous.Source) * tailRatio, 0, targetRange);
    }

    private static double ClampTarget(double target, double targetRange) =>
        double.IsNaN(target) || double.IsInfinity(target) ? 0 : Math.Clamp(target, 0, targetRange);
}
