using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.Terminal;

public readonly record struct TerminalMatch(int Row, int StartColumn, int EndColumn, int EndRow = -1)
{
    public int EffectiveEndRow => EndRow < 0 ? Row : EndRow;
}

/// <summary>Text search and HTTP link detection over terminal logical lines.</summary>
public static class TerminalSearch
{
    public static IReadOnlyList<TerminalMatch> FindMatches(
        TerminalEmulator term, string query, bool caseSensitive = false, bool regex = false, bool wholeWord = false,
        Func<int, bool>? rowHidden = null)
    {
        var result = new List<TerminalMatch>();
        if (string.IsNullOrEmpty(query)) return result;
        Regex? pattern = null;
        if (regex)
        {
            try
            {
                pattern = new Regex(query, RegexOptions.CultureInvariant |
                    (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase), TimeSpan.FromMilliseconds(250));
            }
            catch (ArgumentException) { return result; }
        }
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var paragraph in BuildParagraphs(term, rowHidden))
        {
            var text = paragraph.Text;
            if (text.Length == 0 || paragraph.CharRows.Count == 0) continue;
            if (pattern is not null)
            {
                try
                {
                    foreach (Match match in pattern.Matches(text))
                    {
                        if (match.Length <= 0) continue;
                        var found = match.Index;
                        var endChar = found + match.Length - 1;
                        if (wholeWord && !IsWholeWord(text, found, endChar)) continue;
                        AddParagraphMatch(result, paragraph, found, endChar);
                    }
                }
                catch (RegexMatchTimeoutException) { }
                continue;
            }
            var index = 0;
            while (index <= text.Length - query.Length)
            {
                var found = text.IndexOf(query, index, comparison);
                if (found < 0) break;
                var endChar = found + query.Length - 1;
                if (wholeWord && !IsWholeWord(text, found, endChar))
                {
                    index = found + 1;
                    continue;
                }
                AddParagraphMatch(result, paragraph, found, endChar);
                index = found + Math.Max(1, query.Length);
            }
        }
        return result;
    }

    private static void AddParagraphMatch(List<TerminalMatch> result, TextParagraph paragraph, int startChar, int endChar)
    {
        startChar = Math.Clamp(startChar, 0, paragraph.CharRows.Count - 1);
        endChar = Math.Clamp(endChar, 0, paragraph.CharRows.Count - 1);
        result.Add(new TerminalMatch(
            paragraph.CharRows[startChar],
            paragraph.CharColumns[startChar],
            paragraph.CharColumns[endChar],
            paragraph.CharRows[endChar]));
    }

    private static bool IsWholeWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static bool IsWholeWord(string text, int start, int end) =>
        (start == 0 || !IsWholeWordChar(text[start - 1])) &&
        (end + 1 >= text.Length || !IsWholeWordChar(text[end + 1]));

    private sealed record TextParagraph(string Text, List<int> CharRows, List<int> CharColumns);

    private static List<TextParagraph> BuildParagraphs(TerminalEmulator term, Func<int, bool>? rowHidden)
    {
        var paragraphs = new List<TextParagraph>();
        var text = new StringBuilder();
        var rows = new List<int>();
        var columns = new List<int>();
        void FlushParagraph()
        {
            if (text.Length > 0) paragraphs.Add(new TextParagraph(text.ToString().TrimEnd(' '), rows.ToList(), columns.ToList()));
            text.Clear(); rows.Clear(); columns.Clear();
        }
        for (var row = 0; row < term.TotalLines; row++)
        {
            if (rowHidden?.Invoke(row) == true) { FlushParagraph(); continue; }
            var line = term.GetLogicalLine(row);
            for (var col = 0; col < line.Count; col++)
            {
                var cell = line[col];
                if (cell.IsContinuation) continue;
                var cellText = string.IsNullOrEmpty(cell.Text) ? " " : cell.Text;
                foreach (var ch in cellText)
                {
                    text.Append(ch);
                    rows.Add(row);
                    columns.Add(col);
                }
            }
            if (!term.IsRowWrapped(row))
            {
                FlushParagraph();
            }
        }
        FlushParagraph();
        return paragraphs;
    }

    public static string? FindUrlAt(TerminalEmulator term, int logicalRow, int column, bool autoDetectLinks = true) =>
        FindLinkAt(term, logicalRow, column, autoDetectLinks);

    /// <summary>Finds an OSC 8 link, URI (http/https/file/vscode) or absolute file path under the cell.</summary>
    public static string? FindLinkAt(TerminalEmulator term, int logicalRow, int column, bool autoDetectLinks = true)
    {
        if (logicalRow < 0 || logicalRow >= term.TotalLines) return null;
        var line = term.GetLogicalLine(logicalRow);
        var linkCell = -1;
        for (var i = 0; i < line.Count; i++)
        {
            var cell = line[i];
            if (cell.IsContinuation) continue;
            var width = Math.Max(1, cell.Width);
            if (column >= i && column < i + width) { linkCell = i; break; }
        }
        if (linkCell >= 0)
        {
            var link = line[linkCell].Link;
            if (!string.IsNullOrEmpty(link)) return link;
        }
        if (!autoDetectLinks) return null;
        var paragraphs = BuildParagraphs(term, null);
        foreach (var paragraph in paragraphs)
        {
            var charIndex = -1;
            for (var i = 0; i < paragraph.CharRows.Count; i++)
            {
                if (paragraph.CharRows[i] != logicalRow) continue;
                var cellCol = paragraph.CharColumns[i];
                var width = cellCol < line.Count ? Math.Max(1, line[cellCol].Width) : 1;
                if (column >= cellCol && column < cellCol + width)
                {
                    charIndex = i;
                    break;
                }
            }
            if (charIndex < 0) continue;
            foreach (Match match in LinkUriRegex().Matches(paragraph.Text))
            {
                var trimmed = TrimUrl(match.Value);
                if (charIndex >= match.Index && charIndex < match.Index + trimmed.Length)
                    return trimmed;
            }
            foreach (var regex in new[] { PosixPathRegex(), WindowsPathRegex() })
            {
                foreach (Match match in regex.Matches(paragraph.Text))
                {
                    var trimmed = TrimPath(match.Value);
                    if (charIndex >= match.Index && charIndex < match.Index + trimmed.Length)
                        return trimmed;
                }
            }
            if (!string.IsNullOrEmpty(term.CurrentDirectory))
            {
                foreach (Match match in RelativeFileRegex().Matches(paragraph.Text))
                {
                    var token = TrimPath(match.Value);
                    if (charIndex < match.Index || charIndex >= match.Index + token.Length) continue;
                    var pathOnly = StripLineSuffix(token);
                    try
                    {
                        var candidate = Path.GetFullPath(Path.Combine(term.CurrentDirectory, pathOnly));
                        if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
                    }
                    catch (Exception) { }
                }
            }
        }
        return null;
    }

    public static string StripLineSuffix(string token)
    {
        var match = Regex.Match(token, @"^(.+?)(?::\d+){1,2}$");
        return match.Success ? match.Groups[1].Value : token;
    }

    public static IReadOnlyList<string> FindUrls(TerminalEmulator term)
    {
        var urls = new List<string>();
        foreach (var paragraph in BuildParagraphs(term, null))
        {
            foreach (Match match in HttpUrlRegex().Matches(paragraph.Text)) urls.Add(TrimUrl(match.Value));
        }
        return urls;
    }

    public static IReadOnlyList<string> FindOsc8Links(TerminalEmulator term)
    {
        var links = new List<string>();
        for (var row = 0; row < term.TotalLines; row++)
        {
            foreach (var cell in term.GetLogicalLine(row))
            {
                if (!string.IsNullOrEmpty(cell.Link) && !links.Contains(cell.Link!)) links.Add(cell.Link!);
            }
        }
        return links;
    }

    public static IReadOnlyList<string> FindUrlsInText(string text)
    {
        var urls = new List<string>();
        foreach (Match match in HttpUrlRegex().Matches(text)) urls.Add(TrimUrl(match.Value));
        return urls;
    }

    private static Regex HttpUrlRegex() => new(@"https?://[^\s<>""']+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static Regex LinkUriRegex() => new(@"(?:https?|file|vscode)://[^\s<>""']+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static Regex PosixPathRegex() => new(@"(?<![\w:/])/(?:[A-Za-z0-9._@%+\-]+/)*[A-Za-z0-9._@%+\-]+(?::\d+(?::\d+)?)?", RegexOptions.Compiled);
    private static Regex WindowsPathRegex() => new(@"[A-Za-z]:\\[^\s<>""']+", RegexOptions.Compiled);
    private static Regex RelativeFileRegex() => new(@"(?<![\w:/.\\-])(?:[A-Za-z0-9._@%+\-]+/)*[A-Za-z0-9._@%+\-]+\.[A-Za-z0-9._@%+\-]+(?::\d+(?::\d+)?)?", RegexOptions.Compiled);

    public static string TrimPath(string value)
    {
        var path = value;
        while (path.Length > 0 && ".,;!?)]}>".Contains(path[^1])) path = path[..^1];
        return path;
    }

    public static string TrimUrl(string value)
    {
        var url = value;
        while (url.Length > 0 && ".,;:!?)]}>".Contains(url[^1])) url = url[..^1];
        return url;
    }

    private static (string Text, List<int> Columns) BuildLineText(IReadOnlyList<TerminalCell> line)
    {
        var text = new StringBuilder();
        var columns = new List<int>();
        for (var col = 0; col < line.Count; col++)
        {
            var cell = line[col];
            if (cell.IsContinuation) continue;
            var cellText = cell.Text;
            if (string.IsNullOrEmpty(cellText)) cellText = " ";
            foreach (var ch in cellText)
            {
                text.Append(ch);
                columns.Add(col);
            }
        }
        // Trim trailing spaces without dropping mapping beyond actual text.
        var trimmed = text.ToString().TrimEnd(' ');
        return (trimmed, columns);
    }
}
