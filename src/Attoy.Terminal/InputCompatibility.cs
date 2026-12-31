using Attoy.Core.I18n;

namespace Attoy.Terminal;

public enum InputCompatibilityChoice
{
    UseAscii,
    KeepOriginal,
    Cancel,
}

public sealed record InputCompatibilityIssue(char Character, int CodePoint, string Name, string Replacement);

/// <summary>Detects common CJK IME punctuation that breaks shell commands and offers ASCII replacements.</summary>
public static class InputCompatibility
{
    public static InputCompatibilityIssue? Classify(char ch) => ch switch
    {
        '\u3000' => new InputCompatibilityIssue(ch, ch, Localization.TCurrent("i18n.terminal_core.input_compat.fullwidth_space"), " "),
        '\uFF0D' => new InputCompatibilityIssue(ch, ch, Localization.TCurrent("i18n.terminal_core.input_compat.fullwidth_minus"), "-"),
        '\u2018' or '\u2019' => new InputCompatibilityIssue(ch, ch, Localization.TCurrent("i18n.terminal_core.input_compat.smart_single_quote"), "'"),
        '\u201C' or '\u201D' => new InputCompatibilityIssue(ch, ch, Localization.TCurrent("i18n.terminal_core.input_compat.smart_double_quote"), "\""),
        _ => null,
    };

    public static IReadOnlyList<InputCompatibilityIssue> Analyze(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var result = new List<InputCompatibilityIssue>();
        var seen = new HashSet<char>();
        foreach (var ch in text)
        {
            if (!seen.Add(ch)) continue;
            if (Classify(ch) is { } issue) result.Add(issue);
        }
        return result;
    }

    public static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Classify(chars[i]) is { } issue) chars[i] = issue.Replacement[0];
        }
        return new string(chars);
    }
}
