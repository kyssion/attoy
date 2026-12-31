namespace Attoy.App.Services;

/// <summary>One non-sensitive terminal that can be referenced with `@title` in AI prompts.</summary>
public sealed record AiMentionTarget(string Id, string Title, string Kind);

/// <summary>Resolves bounded `@title` / `@[title]` / `@id` references without fuzzy matching.</summary>
public static class AiMentionParser
{
    public const int MaxMentions = 4;

    public static IReadOnlyList<AiMentionTarget> FindMentions(string? input, IReadOnlyList<AiMentionTarget>? targets, int maxMentions = MaxMentions)
    {
        if (string.IsNullOrWhiteSpace(input) || targets is null || targets.Count == 0) return [];
        var matches = new List<(int Index, AiMentionTarget Target)>();
        foreach (var target in targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Id) || string.IsNullOrWhiteSpace(target.Title)) continue;
            var index = FindMatchIndex(input, target);
            if (index >= 0) matches.Add((index, target));
        }
        return matches
            .OrderBy(match => match.Index)
            .GroupBy(match => match.Target.Id, StringComparer.Ordinal)
            .Select(group => group.First().Target)
            .Take(Math.Clamp(maxMentions, 1, 64))
            .ToList();
    }

    private static int FindMatchIndex(string input, AiMentionTarget target)
    {
        var candidates = new[]
        {
            "@" + target.Title,
            "@[" + target.Title + "]",
            "@" + target.Id,
        };
        foreach (var candidate in candidates)
        {
            var start = 0;
            while (start < input.Length)
            {
                var index = input.IndexOf(candidate, start, StringComparison.OrdinalIgnoreCase);
                if (index < 0) break;
                var end = index + candidate.Length;
                if (end >= input.Length || !IsAsciiWordChar(input[end])) return index;
                start = index + 1;
            }
        }
        return -1;
    }

    private static bool IsAsciiWordChar(char value) =>
        char.IsAsciiLetterOrDigit(value) || value is '_' or '-';

    public static string FormatHint(IReadOnlyList<AiMentionTarget>? targets, int maxMentions = MaxMentions)
    {
        if (targets is null || targets.Count == 0)
            return Localization.TCurrent("i18n.service.ai_mention.none");
        var shown = targets.Take(6).Select(target => "@" + target.Title);
        var suffix = targets.Count > 6 ? " …" : string.Empty;
        return Localization.FormatCurrent("i18n.service.ai_mention.available", string.Join(" · ", shown), suffix, Math.Clamp(maxMentions, 1, 64));
    }
}
