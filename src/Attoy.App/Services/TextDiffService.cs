using System.Text;

namespace Attoy.App.Services;

public enum DiffLineKind
{
    Equal,
    Added,
    Removed,
}

public sealed record DiffLine(DiffLineKind Kind, string Text, int? OldLineNumber, int? NewLineNumber)
{
    public bool IsAdded => Kind == DiffLineKind.Added;
    public bool IsRemoved => Kind == DiffLineKind.Removed;
    public string Prefix => Kind == DiffLineKind.Added ? "+" : Kind == DiffLineKind.Removed ? "-" : " ";
    public string OldLineText => OldLineNumber?.ToString() ?? string.Empty;
    public string NewLineText => NewLineNumber?.ToString() ?? string.Empty;
}

public sealed record DiffResult(
    IReadOnlyList<DiffLine> Lines,
    int Added,
    int Removed,
    bool Truncated = false,
    string? Error = null);

/// <summary>Line-based Myers diff with bounded input sizes for remote/local text comparison.</summary>
public static class TextDiffService
{
    public const int MaxBytes = 512 * 1024;
    public const int MaxLines = 20_000;

    public static DiffResult Compute(string? oldText, string? newText)
    {
        oldText ??= string.Empty;
        newText ??= string.Empty;
        if (Math.Max(Encoding.UTF8.GetByteCount(oldText), Encoding.UTF8.GetByteCount(newText)) > MaxBytes)
            return new DiffResult([], 0, 0, true, Localization.FormatCurrent("i18n.service.text_diff.bytes_limit", MaxBytes / 1024));
        var oldLines = SplitLines(oldText);
        var newLines = SplitLines(newText);
        if (Math.Max(oldLines.Length, newLines.Length) > MaxLines)
            return new DiffResult([], 0, 0, true, Localization.FormatCurrent("i18n.service.text_diff.lines_limit", MaxLines));
        var edits = Myers(oldLines, newLines);
        var result = new List<DiffLine>(edits.Count);
        var added = 0;
        var removed = 0;
        var oldLine = 1;
        var newLine = 1;
        foreach (var (kind, oldIndex, newIndex) in edits)
        {
            switch (kind)
            {
                case DiffLineKind.Equal:
                    result.Add(new DiffLine(kind, oldLines[oldIndex], oldLine++, newLine++));
                    break;
                case DiffLineKind.Removed:
                    result.Add(new DiffLine(kind, oldLines[oldIndex], oldLine++, null));
                    removed++;
                    break;
                case DiffLineKind.Added:
                    result.Add(new DiffLine(kind, newLines[newIndex], null, newLine++));
                    added++;
                    break;
            }
        }
        return new DiffResult(result, added, removed);
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length == 0) return [];
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) Array.Resize(ref lines, lines.Length - 1);
        return lines;
    }

    private static List<(DiffLineKind Kind, int OldIndex, int NewIndex)> Myers(string[] a, string[] b)
    {
        var n = a.Length;
        var m = b.Length;
        if (n == 0) return Enumerable.Range(0, m).Select(i => (DiffLineKind.Added, -1, i)).ToList();
        if (m == 0) return Enumerable.Range(0, n).Select(i => (DiffLineKind.Removed, i, -1)).ToList();
        var max = n + m;
        var v = new Dictionary<int, int> { [1] = 0 };
        var trace = new List<Dictionary<int, int>>();
        for (var d = 0; d <= max; d++)
        {
            trace.Add(new Dictionary<int, int>(v));
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && Get(v, k - 1) < Get(v, k + 1)))
                    x = Get(v, k + 1);
                else
                    x = Get(v, k - 1) + 1;
                var y = x - k;
                while (x < n && y < m && string.Equals(a[x], b[y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }
                v[k] = x;
                if (x >= n && y >= m) return Backtrack(trace, a, b);
            }
        }
        // Fallback: treat as full replace.
        return Enumerable.Range(0, n).Select(i => (DiffLineKind.Removed, i, -1))
            .Concat(Enumerable.Range(0, m).Select(i => (DiffLineKind.Added, -1, i)))
            .ToList();
    }

    private static int Get(Dictionary<int, int> v, int key) => v.TryGetValue(key, out var value) ? value : 0;

    private static List<(DiffLineKind Kind, int OldIndex, int NewIndex)> Backtrack(
        List<Dictionary<int, int>> trace, string[] a, string[] b)
    {
        var edits = new List<(DiffLineKind, int, int)>();
        var x = a.Length;
        var y = b.Length;
        for (var d = trace.Count - 1; d > 0; d--)
        {
            var v = trace[d];
            var k = x - y;
            int prevK;
            if (k == -d || (k != d && Get(v, k - 1) < Get(v, k + 1)))
                prevK = k + 1;
            else
                prevK = k - 1;
            var prevX = Get(v, prevK);
            var prevY = prevX - prevK;
            while (x > prevX && y > prevY)
            {
                edits.Add((DiffLineKind.Equal, x - 1, y - 1));
                x--;
                y--;
            }
            if (x == prevX)
            {
                edits.Add((DiffLineKind.Added, -1, y - 1));
                y--;
            }
            else
            {
                edits.Add((DiffLineKind.Removed, x - 1, -1));
                x--;
            }
        }
        while (x > 0 && y > 0)
        {
            edits.Add((DiffLineKind.Equal, x - 1, y - 1));
            x--;
            y--;
        }
        while (x > 0)
        {
            edits.Add((DiffLineKind.Removed, x - 1, -1));
            x--;
        }
        while (y > 0)
        {
            edits.Add((DiffLineKind.Added, -1, y - 1));
            y--;
        }
        edits.Reverse();
        return edits;
    }
}
