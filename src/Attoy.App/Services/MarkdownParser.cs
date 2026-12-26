using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.App.Services;

public abstract record MarkdownBlock;

public sealed record MarkdownHeading(int Level, string Text) : MarkdownBlock;

public sealed record MarkdownParagraph(string Text) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Language, string Code) : MarkdownBlock;

public sealed record MarkdownListItem(bool Ordered, int Number, int Indent, string Text) : MarkdownBlock;

public sealed record MarkdownQuote(string Text) : MarkdownBlock;

public sealed record MarkdownRule : MarkdownBlock;

public sealed record MarkdownInline(string Text, bool Bold, bool Italic, bool Code, string? LinkUrl = null);

/// <summary>Small bounded Markdown parser for the editor preview window (headings, lists, code, quotes, rules, inline emphasis/code/links).</summary>
public static class MarkdownParser
{
    private static readonly Regex ListItemPattern = new(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);

    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        var blocks = new List<MarkdownBlock>();
        if (string.IsNullOrEmpty(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                i++;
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
                blocks.Add(new MarkdownCodeBlock(language, code.ToString()));
                continue;
            }
            var headingLevel = 0;
            while (headingLevel < line.Length && headingLevel < 6 && line[headingLevel] == '#') headingLevel++;
            if (headingLevel > 0 && headingLevel < line.Length && char.IsWhiteSpace(line[headingLevel]))
            {
                blocks.Add(new MarkdownHeading(headingLevel, line[(headingLevel + 1)..].Trim()));
                i++;
                continue;
            }
            if (IsRule(trimmed))
            {
                blocks.Add(new MarkdownRule());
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
                blocks.Add(new MarkdownQuote(string.Join("\n", quote)));
                continue;
            }
            var listMatch = ListItemPattern.Match(line);
            if (listMatch.Success)
            {
                var indent = listMatch.Groups[1].Value.Length / 2;
                var marker = listMatch.Groups[2].Value;
                var ordered = char.IsDigit(marker[0]);
                var number = ordered ? int.TryParse(marker[..^1], out var parsed) ? parsed : 1 : 0;
                blocks.Add(new MarkdownListItem(ordered, number, indent, listMatch.Groups[3].Value.Trim()));
                i++;
                continue;
            }
            var paragraph = new List<string> { trimmed };
            i++;
            while (i < lines.Length)
            {
                var next = lines[i];
                var nextTrimmed = next.Trim();
                if (nextTrimmed.Length == 0 || nextTrimmed.StartsWith("```", StringComparison.Ordinal) ||
                    nextTrimmed.StartsWith('>') || IsRule(nextTrimmed) || ListItemPattern.IsMatch(next))
                    break;
                var nextHeading = 0;
                while (nextHeading < next.Length && nextHeading < 6 && next[nextHeading] == '#') nextHeading++;
                if (nextHeading > 0 && nextHeading < next.Length && char.IsWhiteSpace(next[nextHeading])) break;
                paragraph.Add(nextTrimmed);
                i++;
            }
            blocks.Add(new MarkdownParagraph(string.Join(" ", paragraph)));
        }
        return blocks;
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        var runs = new List<MarkdownInline>();
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length == 0) return;
            runs.Add(new MarkdownInline(plain.ToString(), false, false, false));
            plain.Clear();
        }
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i)
                {
                    Flush();
                    runs.Add(new MarkdownInline(text[(i + 1)..end], false, false, true));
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
                    runs.Add(new MarkdownInline(text[(i + 2)..end], true, false, false));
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
                    runs.Add(new MarkdownInline(text[(i + 1)..end], false, true, false));
                    i = end + 1;
                    continue;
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
                        runs.Add(new MarkdownInline(text[(i + 1)..close], false, false, false, text[(close + 2)..end]));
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
