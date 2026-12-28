using System.Text;

namespace Attoy.App.Services;

/// <summary>Text projections and search segmentation derived from parsed Markdown blocks.</summary>
public static class MarkdownBlockText
{
    public static int CountImages(IReadOnlyList<MarkdownBlock> blocks)
    {
        var count = 0;
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MarkdownImage: count++; break;
                case MarkdownParagraph paragraph: count += CountInlineImages(MarkdownParser.ParseInlines(paragraph.Text)); break;
                case MarkdownHeading heading: count += CountInlineImages(MarkdownParser.ParseInlines(heading.Text)); break;
                case MarkdownListItem item: count += CountInlineImages(MarkdownParser.ParseInlines(item.Text)); break;
                case MarkdownQuote quote: count += CountInlineImages(MarkdownParser.ParseInlines(quote.Text)); break;
                case MarkdownHtmlBlock html: count += CountInlineImages(html.Inlines); break;
                case MarkdownTable table:
                    foreach (var cell in table.Headers) count += CountInlineImages(MarkdownParser.ParseInlines(cell));
                    foreach (var row in table.Rows)
                        foreach (var cell in row) count += CountInlineImages(MarkdownParser.ParseInlines(cell));
                    break;
                case MarkdownFootnotes footnotes:
                    foreach (var footnote in footnotes.Items) count += CountInlineImages(MarkdownParser.ParseInlines(footnote.Text));
                    break;
            }
        }
        return count;
    }

    private static int CountInlineImages(IReadOnlyList<MarkdownInline> inlines) =>
        inlines.Count(inline => !string.IsNullOrEmpty(inline.ImageUrl));

    public static string ImageCaption(MarkdownImage image)
    {
        var caption = string.IsNullOrWhiteSpace(image.Alt) ? image.Url : image.Alt;
        if (!string.IsNullOrWhiteSpace(image.Title)) caption += " — " + image.Title;
        return caption;
    }

    /// <summary>Returns visible text segments in the exact order the preview renders searchable text.</summary>
    public static IReadOnlyList<string> GetSearchSegments(IReadOnlyList<MarkdownBlock> blocks)
    {
        var segments = new List<string>();
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MarkdownHeading heading:
                    AddInlineSegments(segments, MarkdownParser.ParseInlines(heading.Text));
                    break;
                case MarkdownParagraph paragraph:
                    AddInlineSegments(segments, MarkdownParser.ParseInlines(paragraph.Text));
                    break;
                case MarkdownCodeBlock code:
                    foreach (var line in CodeSyntaxHighlighter.HighlightLines(code.Code, code.Language))
                        foreach (var token in line)
                            if (token.Text.Length > 0) segments.Add(token.Text);
                    break;
                case MarkdownImage image:
                    segments.Add(ImageCaption(image));
                    break;
                case MarkdownTable table:
                    foreach (var cell in table.Headers) AddInlineSegments(segments, MarkdownParser.ParseInlines(cell));
                    foreach (var row in table.Rows)
                        foreach (var cell in row) AddInlineSegments(segments, MarkdownParser.ParseInlines(cell));
                    break;
                case MarkdownListItem item:
                    AddInlineSegments(segments, MarkdownParser.ParseInlines(item.Text));
                    break;
                case MarkdownQuote quote:
                    AddInlineSegments(segments, MarkdownParser.ParseInlines(quote.Text));
                    break;
                case MarkdownHtmlBlock html:
                    AddInlineSegments(segments, html.Inlines);
                    break;
                case MarkdownFootnotes footnotes:
                    foreach (var footnote in footnotes.Items)
                        AddInlineSegments(segments, MarkdownParser.ParseInlines(footnote.Text));
                    break;
            }
        }
        return segments;
    }

    private static void AddInlineSegments(List<string> segments, IReadOnlyList<MarkdownInline> inlines)
    {
        foreach (var inline in inlines)
        {
            if (!string.IsNullOrEmpty(inline.ImageUrl)) continue;
            if (!string.IsNullOrEmpty(inline.Text)) segments.Add(inline.Text);
        }
    }

    public static string BuildPlainText(IReadOnlyList<MarkdownBlock> blocks)
    {
        var builder = new StringBuilder();
        foreach (var block in blocks)
        {
            var text = block switch
            {
                MarkdownHeading heading => InlinePlainText(MarkdownParser.ParseInlines(heading.Text)),
                MarkdownParagraph paragraph => InlinePlainText(MarkdownParser.ParseInlines(paragraph.Text)),
                MarkdownCodeBlock code => code.Code,
                MarkdownImage image => ImageCaption(image),
                MarkdownListItem item => (item.IsTask ? (item.IsChecked ? "[x] " : "[ ] ") : item.Ordered ? $"{item.Number}. " : "- ") + InlinePlainText(MarkdownParser.ParseInlines(item.Text)),
                MarkdownQuote quote => "> " + InlinePlainText(MarkdownParser.ParseInlines(quote.Text)),
                MarkdownHtmlBlock html => InlinePlainText(html.Inlines),
                MarkdownFootnotes footnotes => string.Join("\n", footnotes.Items.Select(footnote => $"[^{footnote.Id}] {InlinePlainText(MarkdownParser.ParseInlines(footnote.Text))}")),
                MarkdownRule => "---",
                MarkdownTable table => TablePlainText(table),
                _ => string.Empty,
            };
            if (text.Length == 0) continue;
            if (builder.Length > 0) builder.Append("\n\n");
            builder.Append(text);
        }
        return builder.ToString();
    }

    private static string InlinePlainText(IReadOnlyList<MarkdownInline> inlines)
    {
        var builder = new StringBuilder();
        foreach (var inline in inlines)
        {
            if (!string.IsNullOrEmpty(inline.ImageUrl))
            {
                if (!string.IsNullOrEmpty(inline.Text)) builder.Append(inline.Text);
                continue;
            }
            builder.Append(inline.Text);
        }
        return builder.ToString();
    }

    private static string TablePlainText(MarkdownTable table)
    {
        var lines = new List<string>();
        lines.Add(string.Join(" | ", table.Headers.Select(cell => InlinePlainText(MarkdownParser.ParseInlines(cell)))));
        foreach (var row in table.Rows)
            lines.Add(string.Join(" | ", row.Select(cell => InlinePlainText(MarkdownParser.ParseInlines(cell)))));
        return string.Join("\n", lines);
    }
}

/// <summary>Case-aware literal search helpers shared by the preview viewmodel and renderer.</summary>
public static class MarkdownSearch
{
    public static StringComparison Comparison(bool caseSensitive) =>
        caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static IEnumerable<int> FindMatches(string text, string query, bool caseSensitive)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) yield break;
        var index = 0;
        while (index <= text.Length - query.Length)
        {
            var found = text.IndexOf(query, index, Comparison(caseSensitive));
            if (found < 0) yield break;
            yield return found;
            index = found + Math.Max(1, query.Length);
        }
    }

    public static int CountMatches(string text, string query, bool caseSensitive) =>
        FindMatches(text, query, caseSensitive).Count();

    public static int CountMatches(IReadOnlyList<MarkdownBlock> blocks, string? query, bool caseSensitive)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0) return 0;
        var count = 0;
        foreach (var segment in MarkdownBlockText.GetSearchSegments(blocks))
            count += CountMatches(segment, trimmed, caseSensitive);
        return count;
    }
}
