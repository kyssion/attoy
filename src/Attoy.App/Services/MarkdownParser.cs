using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.App.Services;

public abstract record MarkdownBlock;

public sealed record MarkdownHeading(int Level, string Text) : MarkdownBlock;

public sealed record MarkdownParagraph(string Text) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Language, string Code) : MarkdownBlock;

public sealed record MarkdownListItem(
    bool Ordered, int Number, int Indent, string Text, bool IsTask = false, bool IsChecked = false) : MarkdownBlock;

public sealed record MarkdownQuote(string Text) : MarkdownBlock;

public sealed record MarkdownFootnote(string Id, string Text);

public sealed record MarkdownFootnotes(IReadOnlyList<MarkdownFootnote> Items) : MarkdownBlock;

public sealed record MarkdownRule : MarkdownBlock;

public enum MarkdownTableAlignment
{
    Left,
    Center,
    Right,
}

public sealed record MarkdownTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<MarkdownTableAlignment> Alignments,
    IReadOnlyList<IReadOnlyList<string>> Rows) : MarkdownBlock;

public sealed record MarkdownImage(string Alt, string Url, string? Title = null) : MarkdownBlock;

public sealed record MarkdownInline(
    string Text, bool Bold, bool Italic, bool Code, string? LinkUrl = null, string? ImageUrl = null,
    string? FootnoteId = null);

public sealed record MarkdownHtmlSection(string Tag, int HeadingLevel, IReadOnlyList<MarkdownInline> Inlines, bool Ordered = false);

public sealed record MarkdownHtmlBlock(IReadOnlyList<MarkdownInline> Inlines, IReadOnlyList<MarkdownHtmlSection>? Sections = null) : MarkdownBlock
{
    public string Text => string.Concat(Inlines.Select(run => run.ImageUrl is null ? run.Text : run.Text));
}

/// <summary>Small bounded Markdown parser for the editor preview window (headings, lists, code, quotes, rules, tables, images, safe HTML blocks/inlines, inline emphasis/code/links).</summary>
public static class MarkdownParser
{
    private static readonly Regex ListItemPattern = new(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex TaskItemPattern = new(@"^\[([ xX])\]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex FootnoteDefinitionPattern = new(@"^\[\^([^\s\]]+)\]:\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex ImageBlockPattern = new(
        @"^!\[([^\]]*)\]\((\S+?)(?:\s+""([^""]*)""|\s+'([^']*)')?\)$", RegexOptions.Compiled);
    private static readonly Regex TableSeparatorPattern = new(@"^:?-{3,}:?$", RegexOptions.Compiled);

    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown, List<int>? sourceLines = null)
    {
        var blocks = new List<MarkdownBlock>();
        if (string.IsNullOrEmpty(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var footnotes = new List<MarkdownFootnote>();
        var i = 0;
        var blockStartLine = 0;
        void AddBlock(MarkdownBlock block)
        {
            blocks.Add(block);
            sourceLines?.Add(blockStartLine);
        }
        while (i < lines.Length)
        {
            blockStartLine = i;
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }
            var footnoteMatch = FootnoteDefinitionPattern.Match(trimmed);
            if (footnoteMatch.Success)
            {
                var footnoteId = footnoteMatch.Groups[1].Value;
                var footnoteText = new StringBuilder(footnoteMatch.Groups[2].Value.Trim());
                i++;
                while (i < lines.Length && (lines[i].StartsWith("    ", StringComparison.Ordinal) || lines[i].StartsWith('\t')))
                {
                    if (footnoteText.Length > 0) footnoteText.Append(' ');
                    footnoteText.Append(lines[i].Trim());
                    i++;
                }
                var existing = footnotes.FindIndex(item => string.Equals(item.Id, footnoteId, StringComparison.Ordinal));
                if (existing >= 0)
                    footnotes[existing] = footnotes[existing] with { Text = footnotes[existing].Text + " " + footnoteText };
                else
                    footnotes.Add(new MarkdownFootnote(footnoteId, footnoteText.ToString()));
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var language = trimmed[3..].Trim();
                var code = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    if (code.Length > 0) code.Append('\n');
                    code.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                AddBlock(new MarkdownCodeBlock(language, code.ToString()));
                continue;
            }
            if (IsHtmlBlockStart(trimmed))
            {
                var htmlLines = new List<string>();
                while (i < lines.Length && lines[i].Trim().Length > 0)
                {
                    htmlLines.Add(lines[i]);
                    i++;
                }
                var htmlText = string.Join("\n", htmlLines);
                var htmlInlines = MarkdownHtmlSanitizer.Parse(htmlText);
                var sections = MarkdownHtmlSanitizer.ParseSections(htmlText);
                if (htmlInlines.Count > 0 || sections.Count > 0) AddBlock(new MarkdownHtmlBlock(htmlInlines, sections));
                continue;
            }
            var headingLevel = 0;
            while (headingLevel < line.Length && headingLevel < 6 && line[headingLevel] == '#') headingLevel++;
            if (headingLevel > 0 && headingLevel < line.Length && char.IsWhiteSpace(line[headingLevel]))
            {
                AddBlock(new MarkdownHeading(headingLevel, line[(headingLevel + 1)..].Trim()));
                i++;
                continue;
            }
            if (IsRule(trimmed))
            {
                AddBlock(new MarkdownRule());
                i++;
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                var quote = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var text = lines[i].TrimStart()[1..];
                    quote.Add(text.StartsWith(' ') ? text[1..] : text);
                    i++;
                }
                AddBlock(new MarkdownQuote(string.Join("\n", quote)));
                continue;
            }
            var listMatch = ListItemPattern.Match(line);
            if (listMatch.Success)
            {
                var indent = listMatch.Groups[1].Value.Length / 2;
                var marker = listMatch.Groups[2].Value;
                var ordered = char.IsDigit(marker[0]);
                var number = ordered ? int.TryParse(marker[..^1], out var parsed) ? parsed : 1 : 0;
                var itemText = listMatch.Groups[3].Value.Trim();
                var isTask = false;
                var isChecked = false;
                var taskMatch = TaskItemPattern.Match(itemText);
                if (taskMatch.Success)
                {
                    isTask = true;
                    isChecked = taskMatch.Groups[1].Value is "x" or "X";
                    itemText = taskMatch.Groups[2].Value.Trim();
                }
                AddBlock(new MarkdownListItem(ordered, number, indent, itemText, isTask, isChecked));
                i++;
                continue;
            }
            var imageMatch = ImageBlockPattern.Match(trimmed);
            if (imageMatch.Success)
            {
                var title = imageMatch.Groups[3].Success
                    ? imageMatch.Groups[3].Value
                    : imageMatch.Groups[4].Success ? imageMatch.Groups[4].Value : null;
                AddBlock(new MarkdownImage(imageMatch.Groups[1].Value.Trim(), imageMatch.Groups[2].Value, title));
                i++;
                continue;
            }
            if (TryParseTable(lines, ref i, out var table))
            {
                AddBlock(table!);
                continue;
            }
            var paragraph = new List<string> { trimmed };
            i++;
            while (i < lines.Length)
            {
                var next = lines[i];
                var nextTrimmed = next.Trim();
                if (nextTrimmed.Length == 0 || nextTrimmed.StartsWith("```", StringComparison.Ordinal) ||
                    nextTrimmed.StartsWith('>') || IsRule(nextTrimmed) || ListItemPattern.IsMatch(next) ||
                    IsStandaloneImage(nextTrimmed) || IsTableStart(lines, i) ||
                    IsHtmlBlockStart(nextTrimmed) || FootnoteDefinitionPattern.IsMatch(nextTrimmed))
                    break;
                var nextHeading = 0;
                while (nextHeading < next.Length && nextHeading < 6 && next[nextHeading] == '#') nextHeading++;
                if (nextHeading > 0 && nextHeading < next.Length && char.IsWhiteSpace(next[nextHeading])) break;
                paragraph.Add(nextTrimmed);
                i++;
            }
            AddBlock(new MarkdownParagraph(string.Join(" ", paragraph)));
        }
        if (footnotes.Count > 0) AddBlock(new MarkdownFootnotes(footnotes));
        return blocks;
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        var runs = new List<MarkdownInline>();
        if (string.IsNullOrEmpty(text)) return runs;
        var plain = new StringBuilder();
        var htmlStack = new List<(string Tag, bool Bold, bool Italic, bool Code, string? Link)>();
        var htmlBold = false;
        var htmlItalic = false;
        var htmlCode = false;
        string? htmlLink = null;
        void Emit(string value, bool bold, bool italic, bool code, string? link = null, string? image = null, string? footnote = null)
        {
            if (value.Length == 0 && image is null && footnote is null) return;
            runs.Add(new MarkdownInline(value, bold || htmlBold, italic || htmlItalic, code || htmlCode,
                image is null && footnote is null ? link ?? htmlLink : null, image, footnote));
        }
        void Flush()
        {
            if (plain.Length == 0) return;
            var decoded = WebUtility.HtmlDecode(plain.ToString());
            plain.Clear();
            Emit(decoded, false, false, false);
        }
        void OpenHtml(string tag, string? link)
        {
            Flush();
            htmlStack.Add((tag, htmlBold, htmlItalic, htmlCode, htmlLink));
            switch (tag)
            {
                case "b" or "strong": htmlBold = true; break;
                case "i" or "em": htmlItalic = true; break;
                case "code": htmlCode = true; break;
                case "a": htmlLink = link; break;
            }
        }
        void CloseHtml(string tag)
        {
            if (tag is not ("b" or "strong" or "i" or "em" or "code" or "a")) return;
            Flush();
            var index = htmlStack.FindLastIndex(entry => string.Equals(entry.Tag, tag, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;
            var previous = htmlStack[index];
            htmlStack.RemoveRange(index, htmlStack.Count - index);
            htmlBold = previous.Bold;
            htmlItalic = previous.Italic;
            htmlCode = previous.Code;
            htmlLink = previous.Link;
        }
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '<')
            {
                if (text.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
                {
                    Flush();
                    var commentEnd = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    i = commentEnd < 0 ? text.Length : commentEnd + 3;
                    continue;
                }
                if (text.AsSpan(i).StartsWith("<!", StringComparison.Ordinal))
                {
                    Flush();
                    var declarationEnd = text.IndexOf('>', i + 2);
                    i = declarationEnd < 0 ? text.Length : declarationEnd + 1;
                    continue;
                }
                if (MarkdownHtmlSanitizer.TryReadTag(text, i, out var tag, out var tagEnd))
                {
                    var name = tag!.Name;
                    if (MarkdownHtmlSanitizer.IsDangerousTag(name))
                    {
                        Flush();
                        i = !tag.IsClosing && !tag.IsSelfClosing
                            ? MarkdownHtmlSanitizer.SkipDangerousElement(text, tagEnd, name)
                            : tagEnd;
                        continue;
                    }
                    if (name == "br")
                    {
                        Flush();
                        Emit("\n", false, false, false);
                        i = tagEnd;
                        continue;
                    }
                    if (name == "img")
                    {
                        Flush();
                        var src = tag.Attributes.TryGetValue("src", out var rawSrc) ? MarkdownHtmlSanitizer.SanitizeImageUrl(rawSrc) : null;
                        if (src is not null)
                        {
                            var alt = tag.Attributes.TryGetValue("alt", out var altValue) ? altValue : string.Empty;
                            Emit(alt, false, false, false, image: src);
                        }
                        i = tagEnd;
                        continue;
                    }
                    if (tag.IsClosing)
                    {
                        CloseHtml(name);
                        i = tagEnd;
                        continue;
                    }
                    if (name is "b" or "strong" or "i" or "em" or "code" or "a")
                    {
                        string? link = null;
                        if (name == "a" && tag.Attributes.TryGetValue("href", out var href))
                            link = MarkdownHtmlSanitizer.SanitizeLinkUrl(href);
                        OpenHtml(name, link);
                        i = tagEnd;
                        continue;
                    }
                    // Unknown or block tags in inline context are ignored; their text content remains.
                    i = tagEnd;
                    continue;
                }
            }
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i)
                {
                    Flush();
                    Emit(text[(i + 1)..end], false, false, true);
                    i = end + 1;
                    continue;
                }
            }
            if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    Emit(text[(i + 2)..end], true, false, false);
                    i = end + 2;
                    continue;
                }
            }
            if (text[i] == '*')
            {
                var end = text.IndexOf('*', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    Emit(text[(i + 1)..end], false, true, false);
                    i = end + 1;
                    continue;
                }
            }
            if (text[i] == '!' && i + 1 < text.Length && text[i + 1] == '[')
            {
                var close = text.IndexOf(']', i + 2);
                if (close > i + 1 && close + 1 < text.Length && text[close + 1] == '(')
                {
                    var end = text.IndexOf(')', close + 2);
                    if (end > close + 2)
                    {
                        Flush();
                        var imageUrl = text[(close + 2)..end].Trim();
                        Emit(text[(i + 2)..close], false, false, false, image: imageUrl);
                        i = end + 1;
                        continue;
                    }
                }
            }
            if (text[i] == '[' && i + 1 < text.Length && text[i + 1] == '^')
            {
                var close = text.IndexOf(']', i + 2);
                if (close > i + 2)
                {
                    var footnoteId = text[(i + 2)..close];
                    if (!footnoteId.Any(char.IsWhiteSpace))
                    {
                        Flush();
                        Emit(text[i..(close + 1)], false, false, false, footnote: footnoteId);
                        i = close + 1;
                        continue;
                    }
                }
            }
            if (text[i] == '[')
            {
                var close = text.IndexOf(']', i + 1);
                if (close > i && close + 1 < text.Length && text[close + 1] == '(')
                {
                    var end = text.IndexOf(')', close + 2);
                    if (end > close + 2)
                    {
                        Flush();
                        Emit(text[(i + 1)..close], false, false, false, link: text[(close + 2)..end]);
                        i = end + 1;
                        continue;
                    }
                }
            }
            plain.Append(text[i++]);
        }
        Flush();
        return runs;
    }

    private static bool IsHtmlBlockStart(string trimmed)
    {
        if (trimmed.StartsWith("<!--", StringComparison.Ordinal) || trimmed.StartsWith("<!", StringComparison.Ordinal)) return true;
        if (trimmed.Length < 2 || trimmed[0] != '<') return false;
        if (!MarkdownHtmlSanitizer.TryReadTag(trimmed, 0, out var tag, out _)) return false;
        return MarkdownHtmlSanitizer.IsBlockTag(tag!.Name) || MarkdownHtmlSanitizer.IsDangerousTag(tag.Name);
    }

    private static bool TryParseTable(string[] lines, ref int index, out MarkdownTable? table)
    {
        table = null;
        if (!IsTableStart(lines, index)) return false;
        var headers = SplitTableCells(lines[index]);
        var separators = SplitTableCells(lines[index + 1]);
        var alignments = new List<MarkdownTableAlignment>(separators.Count);
        foreach (var separator in separators)
        {
            var value = separator.Trim();
            var left = value.StartsWith(':');
            var right = value.EndsWith(':');
            alignments.Add(left && right
                ? MarkdownTableAlignment.Center
                : right
                    ? MarkdownTableAlignment.Right
                    : MarkdownTableAlignment.Left);
        }
        var rows = new List<IReadOnlyList<string>>();
        var cursor = index + 2;
        while (cursor < lines.Length)
        {
            var rowLine = lines[cursor];
            if (rowLine.Trim().Length == 0 || !rowLine.Contains('|')) break;
            var cells = SplitTableCells(rowLine);
            if (cells.Count == 0) break;
            while (cells.Count < headers.Count) cells.Add(string.Empty);
            if (cells.Count > headers.Count) cells.RemoveRange(headers.Count, cells.Count - headers.Count);
            rows.Add(cells);
            cursor++;
        }
        table = new MarkdownTable(headers, alignments, rows);
        index = cursor;
        return true;
    }

    private static bool IsTableStart(string[] lines, int index)
    {
        if (index + 1 >= lines.Length) return false;
        if (!lines[index].Contains('|') || !lines[index + 1].Contains('|')) return false;
        var headers = SplitTableCells(lines[index]);
        var separators = SplitTableCells(lines[index + 1]);
        if (headers.Count == 0 || separators.Count != headers.Count) return false;
        foreach (var separator in separators)
            if (!TableSeparatorPattern.IsMatch(separator.Trim())) return false;
        return true;
    }

    private static List<string> SplitTableCells(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
            trimmed = trimmed[..^1];
        var cells = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (ch == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }
            if (ch == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        cells.Add(current.ToString().Trim());
        if (cells.Count == 1 && cells[0].Length == 0 && !trimmed.Contains('|')) return [];
        return cells;
    }

    private static bool IsStandaloneImage(string trimmed) => ImageBlockPattern.IsMatch(trimmed);

    private static bool IsRule(string trimmed)
    {
        if (trimmed.Length < 3) return false;
        var first = trimmed[0];
        if (first is not ('-' or '*' or '_')) return false;
        var count = 0;
        foreach (var ch in trimmed)
        {
            if (ch == first) count++;
            else if (!char.IsWhiteSpace(ch)) return false;
        }
        return count >= 3;
    }
}
