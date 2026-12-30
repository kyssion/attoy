using System.Collections.ObjectModel;
using Attoy.Ai;

namespace Attoy.App.ViewModels;

public sealed record SettingsOptionDefaults(
    IReadOnlyList<AiProviderKindOption> AiProviderKindOptions,
    IReadOnlyList<AiReasoningOption> AiReasoningOptions,
    IReadOnlyList<ThemeOption> ToastPositionOptions,
    IReadOnlyList<ThemeOption> ThemeOptions,
    IReadOnlyList<ThemeOption> LanguageOptions,
    IReadOnlyList<ThemeOption> ReconnectOptions,
    IReadOnlyList<ThemeOption> UpdateChannelOptions,
    IReadOnlyList<ThemeOption> TabOrientationOptions,
    IReadOnlyList<ThemeOption> TabDoubleClickOptions,
    IReadOnlyList<ThemeOption> CloseOnEndOptions,
    IReadOnlyList<FontSizeOption> FontSizeOptions,
    IReadOnlyList<ScrollbackOption> ScrollbackOptions,
    IReadOnlyList<ThemeOption> ClipboardPolicyOptions,
    IReadOnlyList<CursorShapeOption> CursorShapeOptions,
    IReadOnlyList<ParallelOption> ParallelOptions,
    IReadOnlyList<ConflictPolicyUiOption> ConflictPolicyOptions,
    IReadOnlyList<SettingCategory> Categories,
    IReadOnlyList<SubpageOption> TerminalSubpageOptions,
    IReadOnlyList<ShortcutHelp> Shortcuts);

/// <summary>Builds static option lists, categories and shortcut help for the settings page.</summary>
public static class SettingsOptionCatalog
{
    public static SettingsOptionDefaults Create()
    {
        IReadOnlyList<AiProviderKindOption> aiProviderKindOptions = [
            new(AiProviderKind.OpenAiCompatible, "OpenAI 兼容"),
            new(AiProviderKind.Anthropic, "Anthropic"),
            new(AiProviderKind.LocalCli, "本机 CLI"),
        ];
        IReadOnlyList<AiReasoningOption> aiReasoningOptions = [
            new(string.Empty, "默认（不发送）"),
            new("none", "关闭思考"),
            new("minimal", "最低"),
            new("low", "低"),
            new("medium", "中"),
            new("high", "高"),
            new("xhigh", "超高"),
            new("max", "最高"),
        ];
        IReadOnlyList<ThemeOption> toastPositionOptions = [
            new ThemeOption("top-right", "右上"),
            new ThemeOption("top-center", "顶部居中"),
            new ThemeOption("top-left", "左上"),
            new ThemeOption("bottom-right", "右下"),
            new ThemeOption("bottom-center", "底部居中"),
            new ThemeOption("bottom-left", "左下"),
        ];
        IReadOnlyList<ThemeOption> themeOptions = [
            new ThemeOption("system", "跟随系统"),
            new ThemeOption("light", "浅色"),
            new ThemeOption("dark", "深色"),
        ];
        IReadOnlyList<ThemeOption> languageOptions = [
            new ThemeOption("zh-CN", "简体中文"),
            new ThemeOption("zh-TW", "繁體中文"),
            new ThemeOption("en", "English"),
        ];
        IReadOnlyList<ThemeOption> reconnectOptions = [
            new ThemeOption("off", "关闭"),
            new ThemeOption("on", "自动重连"),
            new ThemeOption("ask", "询问"),
        ];
        IReadOnlyList<ThemeOption> updateChannelOptions = [
            new ThemeOption("stable", "稳定版"),
            new ThemeOption("beta", "测试版"),
        ];
        IReadOnlyList<ThemeOption> tabOrientationOptions = [
            new ThemeOption("horizontal", "水平标签栏"),
            new ThemeOption("vertical", "垂直标签栏"),
        ];
        IReadOnlyList<ThemeOption> tabDoubleClickOptions = [
            new ThemeOption("rename", "重命名标签"),
            new ThemeOption("none", "不操作"),
        ];
        IReadOnlyList<ThemeOption> closeOnEndOptions = [
            new ThemeOption("keep", "保持标签（显示退出状态）"),
            new ThemeOption("clean", "仅正常退出（退出码 0）时自动关闭"),
            new ThemeOption("always", "退出即自动关闭标签"),
        ];
        IReadOnlyList<FontSizeOption> fontSizeOptions = Enumerable.Range(9, 20).Select(value => new FontSizeOption(value, value.ToString())).ToList();
        IReadOnlyList<ScrollbackOption> scrollbackOptions = [
            new ScrollbackOption(1000, "1000 行"),
            new ScrollbackOption(5000, "5000 行"),
            new ScrollbackOption(10000, "10000 行"),
            new ScrollbackOption(50000, "50000 行"),
            new ScrollbackOption(100000, "100000 行"),
        ];
        IReadOnlyList<ThemeOption> clipboardPolicyOptions = [
            new ThemeOption("block", "阻止远程写入"),
            new ThemeOption("ask", "询问后写入"),
            new ThemeOption("allow", "允许写入"),
        ];
        IReadOnlyList<CursorShapeOption> cursorShapeOptions = [
            new CursorShapeOption("block", "方块"),
            new CursorShapeOption("bar", "竖线"),
            new CursorShapeOption("underline", "下划线"),
        ];
        IReadOnlyList<ParallelOption> parallelOptions = Enumerable.Range(1, 4).Select(value => new ParallelOption(value, $"{value} 个并发任务")).ToList();
        IReadOnlyList<ConflictPolicyUiOption> conflictPolicyOptions = [
            new ConflictPolicyUiOption("keep_both", "保留两者（自动编号）"),
            new ConflictPolicyUiOption("skip", "跳过冲突文件"),
            new ConflictPolicyUiOption("replace", "覆盖替换"),
        ];
        IReadOnlyList<SettingCategory> categories = [
            new SettingCategory("general", "通用", "⚙", "通用 general 通知 notifications 响铃 bell 托盘 tray 关闭 close 热键 hotkey 会话恢复 session restore 窗口 window"),
            new SettingCategory("management", "管理面板", "🧰", "管理 manage manager 编辑器 editor 自定义 shell 规则 rules 覆盖 override 恢复 reset"),
            new SettingCategory("appearance", "外观", "🎨", "theme 主题 配色 scheme 语言 language 深色 浅色 标签栏 tab 最大标签 max_tabs 悬停 hover 双击 double click"),
            new SettingCategory("terminal", "终端", ">_", "终端 terminal 字体 font 字号 光标 cursor 回滚 scrollback 剪贴板 clipboard 自动识别链接 链接 link 输出日志 output log 会话日志保留 shell 自定义 shell 内边距 padding 行高 背景 background 透明度 opacity 补全"),
            new SettingCategory("connection", "连接", "🔌", "连接 connection 超时 timeout 保活 keepalive 重连 reconnect 代理 proxy 跳板 jump"),
            new SettingCategory("files", "文件传输", "📁", "文件 sftp file 传输 transfer 并发 parallel 冲突 conflict 保留时间 压缩 跟随 follow 面板宽度 自动打开 文件预览上限 预览 preview 上限 limit"),
            new SettingCategory("security", "安全与密钥", "🔐", "安全 security 应用锁 lock 保险库 vault 主密码 密钥 keychain 凭据"),
            new SettingCategory("backup-sync", "备份与同步", "☁", "备份 backup 同步 sync 恢复 restore 导入 导出 .attoybak webdav"),
            new SettingCategory("ai", "AI 助手", "🤖", "AI 助手 assistant 服务商 model 模型 权限 自定义指令 instruction"),
            new SettingCategory("mcp", "MCP", "🔗", "MCP 模型上下文协议 tools 令牌 token 自动化"),
            new SettingCategory("shortcuts", "快捷键", "⌨", "快捷键 shortcut 键盘 key 热键 命令面板 分屏 标签"),
            new SettingCategory("updates", "更新", "⬆", "更新 update 升级 版本 channel 自动检查"),
            new SettingCategory("about", "关于", "ℹ", "关于 about 版本 version 数据目录 运行时 许可"),
        ];
        IReadOnlyList<SubpageOption> terminalSubpageOptions = [
            new SubpageOption("display", "显示"),
            new SubpageOption("input", "输入与剪贴板"),
            new SubpageOption("shell", "本地 Shell"),
            new SubpageOption("automation", "行为与自动化"),
        ];
        IReadOnlyList<ShortcutHelp> shortcuts = [
            new ShortcutHelp("Ctrl/Cmd + Shift + P", "打开命令面板"),
            new ShortcutHelp("Ctrl/Cmd + Shift + T", "新建本地终端标签"),
            new ShortcutHelp("Ctrl/Cmd + Shift + N", "新建窗口"),
            new ShortcutHelp("Ctrl/Cmd + W", "关闭当前标签"),
            new ShortcutHelp("Ctrl + Tab / Ctrl + Shift + Tab", "切换下一个 / 上一个标签"),
            new ShortcutHelp("Ctrl/Cmd + 1…9", "切换到指定编号标签"),
            new ShortcutHelp("Ctrl/Cmd + Shift + M", "最大化 / 还原当前窗格"),
            new ShortcutHelp("Ctrl/Cmd + Shift + L", "锁定应用"),
            new ShortcutHelp("Ctrl/Cmd + F", "在终端中查找"),
            new ShortcutHelp("Ctrl/Cmd + +/-/0", "放大 / 缩小 / 重置终端字号"),
        ];
        return new SettingsOptionDefaults(
            aiProviderKindOptions,
            aiReasoningOptions,
            toastPositionOptions,
            themeOptions,
            languageOptions,
            reconnectOptions,
            updateChannelOptions,
            tabOrientationOptions,
            tabDoubleClickOptions,
            closeOnEndOptions,
            fontSizeOptions,
            scrollbackOptions,
            clipboardPolicyOptions,
            cursorShapeOptions,
            parallelOptions,
            conflictPolicyOptions,
            categories,
            terminalSubpageOptions,
            shortcuts);
    }
}
