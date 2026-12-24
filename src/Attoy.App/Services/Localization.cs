namespace Attoy.App.Services;

/// <summary>Small runtime localization layer for navigation and settings category labels.</summary>
public static class Localization
{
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
            "shortcuts" => "Shortcuts", "updates" => "Updates", "about" => "About", _ => fallback,
        },
        "zh-TW" => id switch
        {
            "general" => "一般", "appearance" => "外觀", "terminal" => "終端",
            "connection" => "連線", "files" => "檔案傳輸", "security" => "安全與金鑰",
            "backup-sync" => "備份與同步", "ai" => "AI 助手", "mcp" => "MCP",
            "shortcuts" => "快捷鍵", "updates" => "更新", "about" => "關於", _ => fallback,
        },
        _ => fallback,
    };

    public static string PageTitle(string? language, string id, string fallback) => Normalize(language) switch
    {
        "en" => id switch
        {
            "hosts" => "Hosts", "terminal" => "Terminal", "settings" => "Settings",
            _ => fallback,
        },
        "zh-TW" => id switch
        {
            "hosts" => "主機", "terminal" => "終端", "settings" => "設定",
            _ => fallback,
        },
        _ => fallback,
    };
}
