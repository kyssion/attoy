using System.Text.RegularExpressions;
using Attoy.Core.I18n;

namespace Attoy.Ai;

/// <summary>
/// Redacts secrets from terminal/AI context and applies a bounded character budget.
/// Used before context or messages are sent to an AI provider.
/// </summary>
public static class AiContextSanitizer
{
    public const int DefaultContextChars = 12000;

    private static readonly Regex PrivateKeyBlock = new(
        @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----",
        RegexOptions.Compiled);
    private static readonly Regex BearerToken = new(
        @"(?i)(Bearer\s+)[A-Za-z0-9._~+/=-]+", RegexOptions.Compiled);
    private static readonly Regex UrlCredentials = new(
        @"(?i)\b([a-z][a-z0-9+.-]*://)([^/\s@]+)@", RegexOptions.Compiled);
    private static readonly Regex JwtToken = new(
        @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b", RegexOptions.Compiled);
    private static readonly Regex KnownToken = new(
        @"\b(?:AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{20,}|sk-[A-Za-z0-9_-]{12,})\b", RegexOptions.Compiled);
    private static readonly Regex Assignment = new(
        @"(?i)((?:password|passwd|pwd|token|secret|passphrase|api[_-]?key|access[_-]?key)\s*[:=]\s*)(\""[^\""]*\""|'[^']*'|[^\s,;]+)",
        RegexOptions.Compiled);

    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var value = PrivateKeyBlock.Replace(text, Localization.TCurrent("i18n.ai_core.sanitizer_redacted_private_key"));
        value = BearerToken.Replace(value, "$1***");
        value = UrlCredentials.Replace(value, "$1***@");
        value = JwtToken.Replace(value, Localization.TCurrent("i18n.ai_core.sanitizer_redacted_token"));
        value = KnownToken.Replace(value, Localization.TCurrent("i18n.ai_core.sanitizer_redacted_token"));
        value = Assignment.Replace(value, "$1***");
        return value;
    }

    public static string BuildTerminalContext(string? context, int maxChars = DefaultContextChars)
    {
        var sanitized = Sanitize(context);
        if (sanitized.Length == 0) return string.Empty;
        maxChars = Math.Max(1, maxChars);
        if (sanitized.Length <= maxChars) return sanitized;
        var marker = Localization.TCurrent("i18n.ai_core.sanitizer_context_truncated_marker");
        var tailLength = Math.Max(1, maxChars - marker.Length);
        return marker + sanitized[^tailLength..];
    }
}
