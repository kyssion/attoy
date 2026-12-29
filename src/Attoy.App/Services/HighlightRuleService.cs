using Attoy.Core.Highlights;
using Attoy.Terminal;

namespace Attoy.App.Services;

/// <summary>Converts stored/built-in highlight rules into the terminal renderer's compiled matcher.</summary>
public static class HighlightRuleService
{
    public static TerminalHighlighter Create(IEnumerable<HighlightRule> customRules, IEnumerable<string>? disabledBuiltIns = null)
    {
        var disabled = disabledBuiltIns?.ToHashSet(StringComparer.Ordinal) ?? [];
        var list = new List<TerminalHighlightRule>();
        foreach (var rule in customRules.Where(r => r.Enabled).OrderByDescending(r => r.Priority))
        {
            var color = HighlightColor.Parse(rule.Color);
            list.Add(new TerminalHighlightRule(rule.Pattern, rule.IsRegex, rule.CaseSensitive,
                new TerminalRgb(color.R, color.G, color.B), rule.Priority + 1000));
        }
        foreach (var rule in BuiltInHighlightRules.All.Where(r => r.Enabled && !disabled.Contains(r.Id)))
        {
            var color = HighlightColor.Parse(rule.Color);
            list.Add(new TerminalHighlightRule(rule.Pattern, rule.IsRegex, rule.CaseSensitive,
                new TerminalRgb(color.R, color.G, color.B), rule.Priority));
        }
        return list.Count == 0 ? TerminalHighlighter.Empty : new TerminalHighlighter(list);
    }
}
