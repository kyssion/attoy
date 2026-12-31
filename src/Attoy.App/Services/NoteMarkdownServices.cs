using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Attoy.Notes;

namespace Attoy.App.Services;

public enum NoteMarkdownFormat
{
    Bold,
    Italic,
    Strikethrough,
    Heading1,
    Heading2,
    Heading3,
    InlineCode,
    CodeBlock,
    Quote,
    BulletList,
    NumberedList,
    Link,
    Table,
    HorizontalRule,
}

public sealed record NoteMarkdownEditResult(string Text, int SelectionStart, int SelectionLength);

/// <summary>Pure Markdown editor operations used by the notes toolbar.</summary>
public static class NoteMarkdownEditing
{
    public static NoteMarkdownEditResult Apply(string? text, int selectionStart, int selectionLength, NoteMarkdownFormat format)
    {
        var source = text ?? string.Empty;
        var start = Math.Clamp(selectionStart, 0, source.Length);
        var length = Math.Clamp(selectionLength, 0, source.Length - start);
        return format switch
        {
            NoteMarkdownFormat.Bold => Wrap(source, start, length, "**", "**", "bold"),
            NoteMarkdownFormat.Italic => Wrap(source, start, length, "*", "*", "italic"),
            NoteMarkdownFormat.Strikethrough => Wrap(source, start, length, "~~", "~~", "text"),
            NoteMarkdownFormat.Heading1 => PrefixLines(source, start, length, "# "),
            NoteMarkdownFormat.Heading2 => PrefixLines(source, start, length, "## "),
            NoteMarkdownFormat.Heading3 => PrefixLines(source, start, length, "### "),
            NoteMarkdownFormat.InlineCode => Wrap(source, start, length, "`", "`", "code"),
            NoteMarkdownFormat.CodeBlock => Wrap(source, start, length, "```\n", "\n```", "code"),
            NoteMarkdownFormat.Quote => PrefixLines(source, start, length, "> "),
            NoteMarkdownFormat.BulletList => PrefixLines(source, start, length, "- "),
            NoteMarkdownFormat.NumberedList => PrefixLinesNumbered(source, start, length),
            NoteMarkdownFormat.Link => Wrap(source, start, length, "[", "](https://)", "link text"),
            NoteMarkdownFormat.Table => Insert(source, start, "\n| Column 1 | Column 2 |\n| --- | --- |\n| Cell 1 | Cell 2 |\n"),
            NoteMarkdownFormat.HorizontalRule => Insert(source, start, "\n---\n"),
            _ => new NoteMarkdownEditResult(source, start, length),
        };
    }

    public static string InsertImageMarkdown(string? alt, string? url)
    {
        var safeAlt = (alt ?? string.Empty).Replace("[", "(").Replace("]", ")").Replace("\r", " ").Replace("\n", " ");
        var safeUrl = (url ?? string.Empty).Trim().Replace(")", "%29").Replace(" ", "%20");
        return $"![{safeAlt}]({safeUrl})";
    }

    public static NoteMarkdownEditResult Insert(string? text, int selectionStart, string insertion)
    {
        var source = text ?? string.Empty;
        var start = Math.Clamp(selectionStart, 0, source.Length);
        var updated = source[..start] + insertion + source[start..];
        var caret = insertion.StartsWith('\n') && start > 0 && source[start - 1] != '\n'
            ? start + 1
            : start + insertion.Length;
        return new NoteMarkdownEditResult(updated, Math.Clamp(caret, 0, updated.Length), 0);
    }

    public static NoteMarkdownEditResult Wrap(string source, int start, int length, string prefix, string suffix, string placeholder)
    {
        var selected = length > 0 ? source.Substring(start, length) : placeholder;
        var replacement = prefix + selected + suffix;
        var updated = source[..start] + replacement + source[(start + length)..];
        var selectionStart = start + prefix.Length;
        return new NoteMarkdownEditResult(updated, selectionStart, selected.Length);
    }

    public static NoteMarkdownEditResult PrefixLines(string source, int start, int length, string prefix) =>
        PrefixLinesCore(source, start, length, (_, _) => prefix);

    private static NoteMarkdownEditResult PrefixLinesNumbered(string source, int start, int length) =>
        PrefixLinesCore(source, start, length, (index, _) => $"{index + 1}. ");

    private static NoteMarkdownEditResult PrefixLinesCore(string source, int start, int length, Func<int, string, string> prefixFor)
    {
        var lineStart = source.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        if (start == 0) lineStart = 0;
        var selectionEnd = start + length;
        var lineEnd = source.IndexOf('\n', selectionEnd);
        if (lineEnd < 0) lineEnd = source.Length;
        var block = source[lineStart..lineEnd];
        var lines = block.Split('\n');
        var builder = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) builder.Append('\n');
            if (lines[i].Length > 0 || lines.Length == 1) builder.Append(prefixFor(i, lines[i]));
            builder.Append(lines[i]);
        }
        var replacement = builder.ToString();
        var updated = source[..lineStart] + replacement + source[lineEnd..];
        return new NoteMarkdownEditResult(updated, lineStart, replacement.Length);
    }
}

public static class MarkdownSyntaxHighlighter
{
    public static IReadOnlyList<IReadOnlyList<CodeToken>> HighlightLines(string? markdown) =>
        CodeSyntaxHighlighter.HighlightLines(markdown, "markdown");
}

public sealed record NoteImportData(
    string Title, string Content, IReadOnlyList<string> Tags,
    IReadOnlyList<string> HostIds, IReadOnlyList<string> HostGroups, bool IsPinned);

/// <summary>Single-note Markdown import/export with optional YAML-style front matter and 1 MiB limit.</summary>
public static class NoteMarkdownCodec
{
    public const int MaxBytes = Note.MaxContentLength;
    private const string FrontMatter = "---";

    public static string Export(Note note)
    {
        ArgumentNullException.ThrowIfNull(note);
        var builder = new StringBuilder();
        builder.Append(FrontMatter).Append('\n');
        builder.Append("title: ").Append(Quote(note.Title)).Append('\n');
        if (note.Tags.Count > 0) builder.Append("tags: ").Append(string.Join(", ", note.Tags)).Append('\n');
        if (note.HostIds.Count > 0) builder.Append("hostIds: ").Append(string.Join(", ", note.HostIds)).Append('\n');
        if (note.HostGroups.Count > 0) builder.Append("hostGroups: ").Append(string.Join(", ", note.HostGroups)).Append('\n');
        if (note.IsPinned) builder.Append("pinned: true\n");
        builder.Append(FrontMatter).Append('\n');
        builder.Append(note.Content ?? string.Empty);
        var result = builder.ToString();
        EnsureSize(result);
        return result;
    }

    public static NoteImportData Import(string? markdown, string fallbackTitle, string? fileName = null)
    {
        var text = (markdown ?? string.Empty);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        EnsureSize(text);
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var title = string.IsNullOrWhiteSpace(fallbackTitle)
            ? Path.GetFileNameWithoutExtension(fileName ?? string.Empty).Trim()
            : fallbackTitle.Trim();
        if (title.Length == 0) title = Localization.TCurrent("notes.untitled");
        var tags = new List<string>();
        var hostIds = new List<string>();
        var hostGroups = new List<string>();
        var pinned = false;
        var explicitTitle = false;
        var content = normalized;
        if (normalized.StartsWith(FrontMatter + "\n", StringComparison.Ordinal))
        {
            var end = normalized.IndexOf("\n" + FrontMatter + "\n", FrontMatter.Length + 1, StringComparison.Ordinal);
            if (end < 0 && normalized.EndsWith("\n" + FrontMatter, StringComparison.Ordinal))
                end = normalized.Length - FrontMatter.Length - 1;
            if (end > 0)
            {
                var header = normalized[(FrontMatter.Length + 1)..end];
                content = normalized[(end + FrontMatter.Length + 2)..];
                foreach (var line in header.Split('\n'))
                {
                    var colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    var key = line[..colon].Trim().ToLowerInvariant();
                    var value = line[(colon + 1)..].Trim();
                    switch (key)
                    {
                        case "title":
                            var parsed = Unquote(value);
                            if (parsed.Length > 0) { title = parsed; explicitTitle = true; }
                            break;
                        case "tags":
                            tags = SplitList(value);
                            break;
                        case "hostids":
                            hostIds = SplitList(value);
                            break;
                        case "hostgroups":
                            hostGroups = SplitList(value);
                            break;
                        case "pinned":
                            pinned = value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
                            break;
                    }
                }
            }
        }
        if (!explicitTitle)
        {
            foreach (var line in content.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                {
                    var heading = trimmed[2..].Trim();
                    if (heading.Length is > 0 and <= Note.MaxTitleLength && !heading.Any(char.IsControl)) title = heading;
                }
                break;
            }
        }
        if (title.Length > Note.MaxTitleLength) title = title[..Note.MaxTitleLength];
        return new NoteImportData(title, content, tags, hostIds, hostGroups, pinned);
    }

    public static void EnsureSize(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
            throw new NoteValidationException([Localization.TCurrent("i18n.notes.content_too_large")]);
    }

    public static void ExportToFile(Note note, string path)
    {
        var markdown = Export(note);
        NoteFileLinkService.WriteAtomic(path, new UTF8Encoding(false).GetBytes(markdown));
    }

    public static NoteImportData ImportFromFile(string path, string fallbackTitle = "")
    {
        if (!File.Exists(path)) throw new FileNotFoundException(Localization.TCurrent("notes.import.file_missing"), path);
        var info = new FileInfo(path);
        if (info.Length > MaxBytes + 4096)
            throw new NoteValidationException([Localization.TCurrent("i18n.notes.content_too_large")]);
        var bytes = File.ReadAllBytes(path);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new NoteValidationException([Localization.TCurrent("notes.import.invalid_utf8")]); }
        return Import(text, fallbackTitle, Path.GetFileName(path));
    }

    private static string Quote(string? value)
    {
        var text = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            var inner = trimmed[1..^1];
            return inner.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
        }
        return trimmed;
    }

    private static List<string> SplitList(string value) =>
        value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.Length is > 0 and <= 128 && !item.Any(char.IsControl))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Bounded image loader for notes: data URIs, explicit http(s) URLs and local paths under allowed roots.</summary>
public sealed class NoteImageService
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public const int MaxInlineBytes = 512 * 1024;
    private readonly string? _dataDirectory;
    private readonly HttpClient _http;

    public NoteImageService(string? dataDirectory = null, HttpClient? httpClient = null)
    {
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? null : dataDirectory;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<ImagePreviewData> LoadAsync(string url, string? linkedFilePath, CancellationToken cancellationToken = default)
    {
        var value = (url ?? string.Empty).Trim();
        if (value.Length == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.markdown.image_url_empty"), nameof(url));
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return LoadDataUri(value);
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return await LoadRemoteAsync(value, cancellationToken).ConfigureAwait(false);
        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("//", StringComparison.Ordinal))
            throw new NotSupportedException(Localization.TCurrent("i18n.service.markdown.unsupported_image_source"));
        var path = ResolveLocalPath(value, linkedFilePath);
        return LoadLocalPath(path);
    }

    public ImagePreviewData LoadLocalPath(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException(Localization.TCurrent("notes.image.missing"), path);
        if (info.Length > MaxBytes) throw new IOException(Localization.TCurrent("notes.image.too_large"));
        var bytes = File.ReadAllBytes(path);
        if (!ImagePreviewService.Probe(bytes, out var imageInfo, out var error)) throw new InvalidDataException(error);
        return new ImagePreviewData(bytes, imageInfo!);
    }

    public string CreateDataUri(byte[] imageBytes)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0) throw new InvalidDataException(Localization.TCurrent("i18n.service.image_preview.empty"));
        if (imageBytes.Length > MaxInlineBytes) throw new IOException(Localization.TCurrent("notes.image.inline_too_large"));
        if (!ImagePreviewService.Probe(imageBytes, out var info, out var error)) throw new InvalidDataException(error);
        var mime = info!.Format.ToUpperInvariant() switch
        {
            "PNG" => "image/png",
            "JPEG" => "image/jpeg",
            "GIF" => "image/gif",
            "BMP" => "image/bmp",
            _ => "application/octet-stream",
        };
        return $"data:{mime};base64,{Convert.ToBase64String(imageBytes)}";
    }

    private string ResolveLocalPath(string relativeOrAbsolute, string? linkedFilePath)
    {
        var roots = new List<string>();
        string? linkedDirectory = null;
        if (!string.IsNullOrWhiteSpace(linkedFilePath))
        {
            linkedDirectory = Path.GetDirectoryName(Path.GetFullPath(linkedFilePath));
            if (!string.IsNullOrEmpty(linkedDirectory)) roots.Add(linkedDirectory);
        }
        string? imagesRoot = null;
        if (_dataDirectory is not null)
        {
            imagesRoot = Path.Combine(_dataDirectory, "note-images");
            roots.Add(imagesRoot);
        }
        else if (roots.Count == 0)
        {
            imagesRoot = Path.Combine(Path.GetTempPath(), "attoy-note-images");
            roots.Add(imagesRoot);
        }
        string candidate;
        if (Path.IsPathRooted(relativeOrAbsolute))
            candidate = Path.GetFullPath(relativeOrAbsolute);
        else if (linkedDirectory is not null)
            candidate = Path.GetFullPath(Path.Combine(linkedDirectory, relativeOrAbsolute.Replace('/', Path.DirectorySeparatorChar)));
        else
            candidate = Path.GetFullPath(Path.Combine(imagesRoot!, relativeOrAbsolute.Replace('/', Path.DirectorySeparatorChar)));
        if (!roots.Any(root => IsUnderRoot(candidate, root)))
            throw new NotSupportedException(Localization.TCurrent("i18n.service.markdown.unsupported_image_source"));
        return candidate;
    }

    private static bool IsUnderRoot(string path, string root)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullPath = Path.GetFullPath(path);
        return string.Equals(fullPath, fullRoot, comparison) ||
               fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }

    private ImagePreviewData LoadDataUri(string value)
    {
        var comma = value.IndexOf(',');
        if (comma < 0) throw new InvalidDataException(Localization.TCurrent("notes.image.invalid_data_uri"));
        var header = value[..comma];
        if (!header.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ||
            !header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Localization.TCurrent("notes.image.invalid_data_uri"));
        var payload = value[(comma + 1)..];
        if (payload.Length > MaxBytes / 3 * 4 + 16) throw new IOException(Localization.TCurrent("notes.image.too_large"));
        byte[] bytes;
        try { bytes = Convert.FromBase64String(payload); }
        catch (FormatException) { throw new InvalidDataException(Localization.TCurrent("notes.image.invalid_data_uri")); }
        if (bytes.Length > MaxBytes) throw new IOException(Localization.TCurrent("notes.image.too_large"));
        if (!ImagePreviewService.Probe(bytes, out var info, out var error)) throw new InvalidDataException(error);
        return new ImagePreviewData(bytes, info!);
    }

    private async Task<ImagePreviewData> LoadRemoteAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length > MaxBytes)
            throw new IOException(Localization.TCurrent("notes.image.too_large"));
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBytes) throw new IOException(Localization.TCurrent("notes.image.too_large"));
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        if (!ImagePreviewService.Probe(bytes, out var info, out var error)) throw new InvalidDataException(error);
        return new ImagePreviewData(bytes, info!);
    }
}
