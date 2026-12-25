using System.Text.RegularExpressions;

namespace Attoy.Terminal;

public sealed record TerminalHighlightRule(
    string Pattern,
    bool IsRegex,
    bool CaseSensitive,
    TerminalRgb Color,
    int Priority = 0);

public readonly record struct TerminalHighlightRange(int Start, int Length, TerminalRgb Color)
{
    public int End => Start + Length - 1;
}

/// <summary>Matches highlight rules against a rendered row of text (regex with timeout; later matches do not overlap).</summary>
public sealed class TerminalHighlighter
{
    private sealed record Compiled(TerminalHighlightRule Rule, Regex? Regex);

    private readonly List<Compiled> _rules;

    public TerminalHighlighter(IEnumerable<TerminalHighlightRule> rules)
    {
        _rules = [];
        foreach (var rule in rules.OrderByDescending(r => r.Priority))
        {
            if (string.IsNullOrEmpty(rule.Pattern)) continue;
            Regex? regex = null;
            if (rule.IsRegex)
            {
                try
                {
                    var options = RegexOptions.CultureInvariant | (rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                    regex = new Regex(rule.Pattern, options, TimeSpan.FromMilliseconds(50));
                }
                catch (ArgumentException) { continue; }
            }
            _rules.Add(new Compiled(rule, regex));
        }
    }

    public static TerminalHighlighter Empty { get; } = new([]);
    public bool HasRules => _rules.Count > 0;

    public IReadOnlyList<TerminalHighlightRange> FindMatches(string line)
    {
        if (_rules.Count == 0 || string.IsNullOrEmpty(line)) return [];
        var result = new List<TerminalHighlightRange>();
        var occupied = new bool[line.Length];
        foreach (var compiled in _rules)
        {
            var rule = compiled.Rule;
            if (compiled.Regex is not null)
            {
                try
                {
                    foreach (Match match in compiled.Regex.Matches(line))
                    {
                        if (!match.Success || match.Length <= 0) continue;
                        if (TryAdd(line.Length, occupied, result, match.Index, match.Length, rule.Color)) { }
                    }
                }
                catch (RegexMatchTimeoutException) { }
                catch (ArgumentException) { }
            }
            else
            {
                var comparison = rule.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var start = 0;
                while (start <= line.Length - rule.Pattern.Length)
                {
                    var index = line.IndexOf(rule.Pattern, start, comparison);
                    if (index < 0) break;
                    if (line.Length - index >= rule.Pattern.Length)
                        TryAdd(line.Length, occupied, result, index, rule.Pattern.Length, rule.Color);
                    start = index + Math.Max(1, rule.Pattern.Length);
                }
            }
        }
        result.Sort((a, b) => a.Start.CompareTo(b.Start));
        return result;
    }

    private static bool TryAdd(int lineLength, bool[] occupied, List<TerminalHighlightRange> result, int start, int length, TerminalRgb color)
    {
        if (start < 0 || start >= lineLength) return false;
        var end = Math.Min(lineLength, start + length);
        for (var i = start; i < end; i++)
            if (occupied[i]) return false;
        for (var i = start; i < end; i++) occupied[i] = true;
        result.Add(new TerminalHighlightRange(start, end - start, color));
        return true;
    }
}
