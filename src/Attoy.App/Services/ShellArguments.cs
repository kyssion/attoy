using System.Text;

namespace Attoy.App.Services;

/// <summary>Splits a shell argument string honoring simple single/double quotes and backslash escapes.</summary>
public static class ShellArguments
{
    public static IReadOnlyList<string> Split(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var current = new StringBuilder();
        var quote = '\0';
        var hasToken = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                    continue;
                }
                if (ch == '\\' && quote == '"' && i + 1 < text.Length)
                {
                    current.Append(text[++i]);
                    continue;
                }
                current.Append(ch);
                continue;
            }
            if (ch is '\'' or '"')
            {
                quote = ch;
                hasToken = true;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            if (ch == '\\' && i + 1 < text.Length)
            {
                current.Append(text[++i]);
                hasToken = true;
                continue;
            }
            current.Append(ch);
            hasToken = true;
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }
}
