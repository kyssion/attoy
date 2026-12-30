using Attoy.App.ViewModels;

namespace Attoy.App.Services;

/// <summary>Searchable settings registry entries and pinyin-aware category/item filtering.</summary>
public static class SettingsSearchService
{
    public static IReadOnlyList<SettingSearchItem> Entries { get; } =
    [
        new("界面主题", "appearance", null, "theme 主题 深色 浅色 跟随系统", "theme"),
        new("界面语言", "appearance", null, "language 语言 中文 英文", "language"),
        new("应用内提示位置", "appearance", null, "toast 提示 位置", "toast_position"),
        new("纯本地终端模式", "appearance", null, "local only 本地 精简", "local_only_mode"),
        new("终端配色", "appearance", null, "scheme 配色 dracula nord", "terminal_scheme_dark"),
        new("标签栏方向 / 最大标签数", "appearance", null, "tab 标签 垂直 水平 数量", "tab_orientation"),
        new("界面圆角", "appearance", null, "圆角 corner radius ui", "theme_corner_radius"),
        new("终端字号 / 字体", "terminal", "display", "font 字号 字体 回滚 光标 内边距 行高 背景", "terminal_font_size"),
        new("终端光标样式 / 强制样式 / 闪烁", "terminal", "display", "cursor 光标 DECSCUSR 强制 闪烁", "terminal_cursor_shape"),
        new("终端连字 / 预测回显 / 拖尾 / 滚动条", "terminal", "display", "ligature 连字 trail 拖尾 scrollbar 滚动条 predictive 预测", "terminal_ligatures"),
        new("终端内联图片 / SIXEL 广告", "terminal", "display", "image 图片 sixel kitty iterm 广告", "terminal_sixel_advertise"),
        new("终端背景图 / 透明度 / 模糊", "terminal", "display", "background 背景 透明度 模糊 blur", "terminal_background_image"),
        new("选中复制 / 右键粘贴 / OSC 52", "terminal", "input", "clipboard 剪贴板 粘贴 复制", "terminal_clipboard"),
        new("终端自动识别链接", "terminal", "input", "link 链接 URL 路径 识别 auto detect", "terminal_auto_links"),
        new("终端单词分隔符", "terminal", "input", "word delimiter 单词 分隔符 双击 选择", "terminal_word_delimiters"),
        new("本地 Shell / 环境变量", "terminal", "shell", "shell 本地 wsl 自定义 环境变量", "local_shell_path"),
        new("Shell 集成 / 输入兼容 / 命令历史", "terminal", "automation", "shell integration 命令块 输入 历史 自动填充 高亮 触发器", "shell_integration"),
        new("自动输出日志 / 目录 / 轮转", "terminal", "automation", "output log 输出日志 自动 目录 时间戳 轮转 保留", "output_log_auto"),
        new("会话日志保留天数 / 输入时间线", "terminal", "automation", "session log 会话日志 保留 retention 输入", "session_log_retention_days"),
        new("启动主机 / 关闭行为 / 窗口标题", "general", null, "startup hosts 启动 主机 close end 关闭 行为 title 标题 session", "startup_hosts"),
        new("显示终端延迟 / 托盘状态", "general", null, "rtt latency 延迟 托盘 tray 状态 会话数", "show_terminal_rtt"),
        new("连接超时 / 保活 / 重连", "connection", null, "timeout keepalive reconnect 连接", "connection_timeout_seconds"),
        new("出站代理 / accept-new", "connection", null, "proxy 代理 accept-new known_hosts", "outbound_proxy_profile"),
        new("文件传输并发 / 冲突策略", "files", null, "sftp parallel conflict 冲突 并发", "sftp_parallel"),
        new("文件预览上限（编辑器大文件限制）", "files", null, "preview limit 预览 上限 编辑器 大文件 edit 20MB", "file_preview_limit_mb"),
        new("下载归档 / 目录跟随", "files", null, "download archive 归档 跟随", "sftp_follow"),
        new("应用锁 / 保险库", "security", null, "lock vault 应用锁 保险库 主密码", "privacy_mask"),
        new("隐私掩码 / 日志保留", "security", null, "privacy mask 隐私掩码 日志 保留", "log_retention_days"),
        new("密码身份 / 自动填充规则", "security", null, "identity autofill 身份 自动填充", null),
        new("备份与同步", "backup-sync", null, "backup sync 备份 同步", null),
        new("AI 助手", "ai", null, "ai assistant 服务商 模型", "ai_max_hosts"),
        new("AI 自定义指令", "ai", null, "instruction 自定义 指令 prompt system", "ai_custom_instructions"),
        new("AI 生命周期 hooks", "ai", null, "ai hooks 生命周期 钩子 lifecycle tool event", "ai_lifecycle_hooks"),
        new("MCP", "mcp", null, "mcp token 令牌", null),
        new("快捷键", "shortcuts", null, "shortcut 快捷键", null),
        new("更新", "updates", null, "update 更新 自动检查", "update_auto_check"),
        new("关于 / 诊断 / 隐私清理", "about", null, "about diagnostics privacy 诊断 清理 日志", "log_retention_days"),
    ];

    public static (IReadOnlyList<SettingCategory> Categories, IReadOnlyList<SettingSearchItem> Items) Filter(
        string? searchQuery, IEnumerable<SettingCategory> categories)
    {
        var query = (searchQuery ?? string.Empty).Trim();
        var matchedCategories = new List<SettingCategory>();
        foreach (var category in categories)
        {
            if (query.Length == 0 ||
                PinyinSearch.Matches(category.Title, query) ||
                PinyinSearch.Matches(category.Keywords, query) ||
                category.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                matchedCategories.Add(category);
            }
        }
        var matchedItems = new List<SettingSearchItem>();
        if (query.Length > 0)
        {
            foreach (var item in Entries)
            {
                if (PinyinSearch.Matches(item.Title, query) || PinyinSearch.Matches(item.Keywords, query))
                    matchedItems.Add(item);
            }
        }
        return (matchedCategories, matchedItems);
    }
}
