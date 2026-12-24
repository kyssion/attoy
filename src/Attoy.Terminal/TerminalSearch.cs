using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.Terminal;

public readonly record struct TerminalMatch(int Row, int StartColumn, int EndColumn);

/// <summary>Text search and HTTP link detection over terminal logical lines.</summary>
public static class TerminalSearch
{
    public static IReadOnlyList<TerminalMatch> FindMatches(TerminalEmulator term, string query, bool caseSensitive = false)
    {
        var result = new List<TerminalMatch>();
        if (string.IsNullOrEmpty(query)) return result;
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var row = 0; row < term.TotalLines; row++)
        {
            var line = term.GetLogicalLine(row);
            var (text, columns) = BuildLineText(line);
            var index = 0;
            while (index <= text.Length - query.Length)
            {
                var found = text.IndexOf(query, index, comparison);
                if (found < 0) break;
                var endChar = found + query.Length - 1;
                if (found < columns.Count && endChar < columns.Count)
                    result.Add(new TerminalMatch(row, columns[found], columns[endChar]));
                index = found + Math.Max(1, query.Length);
            }
        }
        return result;
    }

    public static string? FindUrlAt(TerminalEmulator term, int logicalRow, int column)
    {
        if (logicalRow < 0 || logicalRow >= term.TotalLines) return null;
        var line = term.GetLogicalLine(logicalRow);
        var (text, columns) = BuildLineText(line);
        var charIndex = -1;
        var linkCell = -1;
        for (var i = 0; i < columns.Count; i++)
        {
            var cell = line[columns[i]];
            var width = Math.Max(1, cell.Width);
            if (column >= columns[i] && column < columns[i] + width) { charIndex = i; linkCell = columns[i]; break; }
        }
        if (charIndex < 0) return null;
        if (linkCell >= 0)
        {
            if (line[linkCell].IsContinuation && linkCell > 0) linkCell--;
            var link = line[linkCell].Link;
            if (!string.IsNullOrEmpty(link)) return link;
        }
        foreach (Match match in HttpUrlRegex().Matches(text))
        {
            var trimmed = TrimUrl(match.Value);
            if (charIndex >= match.Index && charIndex < match.Index + trimmed.Length)
                return trimmed;
        }
        return null;
    }

    public static IReadOnlyList<string> FindUrls(TerminalEmulator term)
    {
        var urls = new List<string>();
        for (var row = 0; row < term.TotalLines; row++)
        {
            var (text, _) = BuildLineText(term.GetLogicalLine(row));
            foreach (Match match in HttpUrlRegex().Matches(text)) urls.Add(TrimUrl(match.Value));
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
