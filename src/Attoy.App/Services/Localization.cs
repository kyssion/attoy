using System.Reflection;
using System.Text.Json;

namespace Attoy.App.Services;

/// <summary>
/// Runtime localization layer. Navigation/category/page titles are resolved by id;
/// general UI strings come from embedded JSON resources (en / zh-CN / zh-TW) with
/// a caller-provided fallback so partially migrated screens keep working.
/// </summary>
public static class Localization
{
    private static readonly IReadOnlyDictionary<string, string> EnglishStrings = Load("en");
    private static readonly IReadOnlyDictionary<string, string> SimplifiedChineseStrings = Load("zh-CN");
    private static readonly IReadOnlyDictionary<string, string> TraditionalChineseStrings = Load("zh-TW");

    public static string Normalize(string? language) => language switch
    {
        "en" => "en",
        "zh-TW" => "zh-TW",
        _ => "zh-CN",
    };

    public static string NavTitle(string? language, string id) => Normalize(language) switch
    {
        "en" => id switch
        {
            "hosts" => "Hosts", "terminal" => "Terminal", "workspaces" => "Workspaces", "monitor" => "Monitor",
            "session-logs" => "Session Logs", "keychain" => "Keychain", "proxies" => "Jump Routes",
            "proxy-profiles" => "Proxy Profiles", "forwards" => "Forwards", "known-hosts" => "Known Hosts",
            "snippets" => "Snippets", "notes" => "Notes", "settings" => "Settings", _ => id,
        },
        "zh-TW" => id switch
        {
            "hosts" => "主機", "terminal" => "終端", "workspaces" => "工作區", "monitor" => "監控台",
            "session-logs" => "工作階段日誌", "keychain" => "金鑰鏈", "proxies" => "跳板路由",
            "proxy-profiles" => "代理設定", "forwards" => "連接埠轉送", "known-hosts" => "已知主機",
            "snippets" => "快速指令", "notes" => "筆記", "settings" => "設定", _ => id,
        },
        _ => id switch
        {
            "hosts" => "主机", "terminal" => "终端", "workspaces" => "工作区", "monitor" => "监控台",
            "session-logs" => "会话日志", "keychain" => "密钥链", "proxies" => "跳板路由",
            "proxy-profiles" => "代理配置", "forwards" => "端口转发", "known-hosts" => "已知主机",
            "snippets" => "快捷命令", "notes" => "笔记", "settings" => "设置", _ => id,
        },
    };

    public static string CategoryTitle(string? language, string id, string fallback) => Normalize(language) switch
    {
        "en" => id switch
        {
            "general" => "General", "appearance" => "Appearance", "terminal" => "Terminal",
            "connection" => "Connection", "files" => "Files", "security" => "Security",
            "backup-sync" => "Backup & Sync", "ai" => "AI Assistant", "mcp" => "MCP",
            "management" => "Management", "shortcuts" => "Shortcuts", "updates" => "Updates", "about" => "About", _ => fallback,
        },
        "zh-TW" => id switch
        {
            "general" => "一般", "appearance" => "外觀", "terminal" => "終端",
            "connection" => "連線", "files" => "檔案傳輸", "security" => "安全與金鑰",
            "backup-sync" => "備份與同步", "ai" => "AI 助手", "mcp" => "MCP",
            "management" => "管理面板", "shortcuts" => "快捷鍵", "updates" => "更新", "about" => "關於", _ => fallback,
        },
        _ => fallback,
    };

    public static string PageTitle(string? language, string id, string fallback) => Normalize(language) switch
    {
        "en" => id switch
        {
            "hosts" => "Hosts", "terminal" => "Terminal", "settings" => "Settings",
            "workspaces" => "Workspaces", "snippets" => "Snippets", "forwards" => "Forwards",
            "keychain" => "Keychain", "monitor" => "Monitor", "notes" => "Notes",
            _ => fallback,
        },
        "zh-TW" => id switch
        {
            "hosts" => "主機", "terminal" => "終端", "settings" => "設定",
            "workspaces" => "工作區", "snippets" => "快速指令", "forwards" => "連接埠轉送",
            "keychain" => "金鑰鏈", "monitor" => "監控台", "notes" => "筆記",
            _ => fallback,
        },
        _ => fallback,
    };

    /// <summary>Look up a resource key for new/updated UI; falls back to the source string.</summary>
    public static string T(string? language, string key, string fallback) => Normalize(language) switch
    {
        "en" => EnglishStrings.TryGetValue(key, out var value) ? value : fallback,
        "zh-TW" => TraditionalChineseStrings.TryGetValue(key, out var value) ? value : fallback,
        _ => SimplifiedChineseStrings.TryGetValue(key, out var value) ? value : fallback,
    };

    /// <summary>Thread/UI current language used by dynamic XAML bindings and view-model helpers.</summary>
    public static string CurrentLanguage { get; private set; } = "zh-CN";

    internal static void SetCurrentLanguage(string? language) => CurrentLanguage = Normalize(language);

    public static string TCurrent(string key, string fallback) => T(CurrentLanguage, key, fallback);

    public static string Format(string? language, string key, string fallback, params object[] args)
    {
        var template = T(language, key, fallback);
        try { return string.Format(System.Globalization.CultureInfo.CurrentCulture, template, args); }
        catch (FormatException) { return template; }
    }

    public static string FormatCurrent(string key, string fallback, params object[] args) =>
        Format(CurrentLanguage, key, fallback, args);

    /// <summary>All keys available for a language (used by parity tests and tooling).</summary>
    public static IReadOnlyCollection<string> Keys(string? language) => Normalize(language) switch
    {
        "en" => EnglishStrings.Keys.ToList(),
        "zh-TW" => TraditionalChineseStrings.Keys.ToList(),
        _ => SimplifiedChineseStrings.Keys.ToList(),
    };

    private static IReadOnlyDictionary<string, string> Load(string language)
    {
        var assembly = typeof(Localization).Assembly;
        var name = $"Attoy.App.Resources.Localization.{language}.json";
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null) return new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            return values is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(values, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
