using System.Text.RegularExpressions;

namespace Attoy.App.Services;

/// <summary>Detects post-login password prompts (su/sudo/login-after-command) for stored login credentials.</summary>
public static class LoginPromptHelper
{
    private static readonly Regex AnsiRegex = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);
    private static readonly Regex PromptRegex = new(@"(?:^|[\r\n])\s*(?:\[[^\]]*\]\s*)?(?:password|passphrase|口令|密码|sudo password|su password)(?:\s+for\s+[^:\r\n]+)?\s*[:：]\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ChinesePromptRegex = new(@"(?:^|[\r\n])\s*(?:请输入)?(?:密码|口令)\s*[:：]\s*$", RegexOptions.Compiled);

    public static string StripAnsi(string? text) => string.IsNullOrEmpty(text) ? string.Empty : AnsiRegex.Replace(text, string.Empty);

    public static bool IsLoginPrompt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = StripAnsi(text).Replace("\r\n", "\n").Replace('\r', '\n');
        var tail = clean.Length > 400 ? clean[^400..] : clean;
        return PromptRegex.IsMatch(tail) || ChinesePromptRegex.IsMatch(tail);
    }
}
