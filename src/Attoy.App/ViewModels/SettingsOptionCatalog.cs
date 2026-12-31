using System.Collections.ObjectModel;
using Attoy.Ai;
using Attoy.App.Services;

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
            new(AiProviderKind.OpenAiCompatible, Localization.TCurrent("i18n.settings_catalog.ai_provider.openai_compatible")),
            new(AiProviderKind.Anthropic, "Anthropic"),
            new(AiProviderKind.LocalCli, Localization.TCurrent("i18n.settings_catalog.ai_provider.local_cli")),
        ];
        IReadOnlyList<AiReasoningOption> aiReasoningOptions = [
            new(string.Empty, Localization.TCurrent("i18n.settings_catalog.ai_reasoning.default")),
            new("none", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.none")),
            new("minimal", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.minimal")),
            new("low", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.low")),
            new("medium", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.medium")),
            new("high", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.high")),
            new("xhigh", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.xhigh")),
            new("max", Localization.TCurrent("i18n.settings_catalog.ai_reasoning.max")),
        ];
        IReadOnlyList<ThemeOption> toastPositionOptions = [
            new ThemeOption("top-right", Localization.TCurrent("i18n.settings_catalog.toast_position.top_right")),
            new ThemeOption("top-center", Localization.TCurrent("i18n.settings_catalog.toast_position.top_center")),
            new ThemeOption("top-left", Localization.TCurrent("i18n.settings_catalog.toast_position.top_left")),
            new ThemeOption("bottom-right", Localization.TCurrent("i18n.settings_catalog.toast_position.bottom_right")),
            new ThemeOption("bottom-center", Localization.TCurrent("i18n.settings_catalog.toast_position.bottom_center")),
            new ThemeOption("bottom-left", Localization.TCurrent("i18n.settings_catalog.toast_position.bottom_left")),
        ];
        IReadOnlyList<ThemeOption> themeOptions = [
            new ThemeOption("system", Localization.TCurrent("i18n.settings_catalog.theme.system")),
            new ThemeOption("light", Localization.TCurrent("i18n.settings_catalog.theme.light")),
            new ThemeOption("dark", Localization.TCurrent("i18n.settings_catalog.theme.dark")),
        ];
        IReadOnlyList<ThemeOption> languageOptions = [
            new ThemeOption("zh-CN", Localization.TCurrent("i18n.settings_catalog.language.zh_cn")),
            new ThemeOption("zh-TW", Localization.TCurrent("i18n.settings_catalog.language.zh_tw")),
            new ThemeOption("en", "English"),
        ];
        IReadOnlyList<ThemeOption> reconnectOptions = [
            new ThemeOption("off", Localization.TCurrent("i18n.settings_catalog.reconnect.off")),
            new ThemeOption("on", Localization.TCurrent("i18n.settings_catalog.reconnect.on")),
            new ThemeOption("ask", Localization.TCurrent("i18n.settings_catalog.reconnect.ask")),
        ];
        IReadOnlyList<ThemeOption> updateChannelOptions = [
            new ThemeOption("stable", Localization.TCurrent("i18n.settings_catalog.update_channel.stable")),
            new ThemeOption("beta", Localization.TCurrent("i18n.settings_catalog.update_channel.beta")),
        ];
        IReadOnlyList<ThemeOption> tabOrientationOptions = [
            new ThemeOption("horizontal", Localization.TCurrent("i18n.settings_catalog.tab_orientation.horizontal")),
            new ThemeOption("vertical", Localization.TCurrent("i18n.settings_catalog.tab_orientation.vertical")),
        ];
        IReadOnlyList<ThemeOption> tabDoubleClickOptions = [
            new ThemeOption("rename", Localization.TCurrent("i18n.settings_catalog.tab_double_click.rename")),
            new ThemeOption("none", Localization.TCurrent("i18n.settings_catalog.tab_double_click.none")),
        ];
        IReadOnlyList<ThemeOption> closeOnEndOptions = [
            new ThemeOption("keep", Localization.TCurrent("i18n.settings_catalog.close_on_end.keep")),
            new ThemeOption("clean", Localization.TCurrent("i18n.settings_catalog.close_on_end.clean")),
            new ThemeOption("always", Localization.TCurrent("i18n.settings_catalog.close_on_end.always")),
        ];
        IReadOnlyList<FontSizeOption> fontSizeOptions = Enumerable.Range(9, 20).Select(value => new FontSizeOption(value, value.ToString())).ToList();
        IReadOnlyList<ScrollbackOption> scrollbackOptions = [
            new ScrollbackOption(1000, Localization.FormatCurrent("i18n.settings_catalog.scrollback_rows", 1000)),
            new ScrollbackOption(5000, Localization.FormatCurrent("i18n.settings_catalog.scrollback_rows", 5000)),
            new ScrollbackOption(10000, Localization.FormatCurrent("i18n.settings_catalog.scrollback_rows", 10000)),
            new ScrollbackOption(50000, Localization.FormatCurrent("i18n.settings_catalog.scrollback_rows", 50000)),
            new ScrollbackOption(100000, Localization.FormatCurrent("i18n.settings_catalog.scrollback_rows", 100000)),
        ];
        IReadOnlyList<ThemeOption> clipboardPolicyOptions = [
            new ThemeOption("block", Localization.TCurrent("i18n.settings_catalog.clipboard_policy.block")),
            new ThemeOption("ask", Localization.TCurrent("i18n.settings_catalog.clipboard_policy.ask")),
            new ThemeOption("allow", Localization.TCurrent("i18n.settings_catalog.clipboard_policy.allow")),
        ];
        IReadOnlyList<CursorShapeOption> cursorShapeOptions = [
            new CursorShapeOption("block", Localization.TCurrent("i18n.settings_catalog.cursor_shape.block")),
            new CursorShapeOption("bar", Localization.TCurrent("i18n.settings_catalog.cursor_shape.bar")),
            new CursorShapeOption("underline", Localization.TCurrent("i18n.settings_catalog.cursor_shape.underline")),
        ];
        IReadOnlyList<ParallelOption> parallelOptions = Enumerable.Range(1, 4).Select(value => new ParallelOption(value, Localization.FormatCurrent("i18n.settings_catalog.parallel_tasks", value))).ToList();
        IReadOnlyList<ConflictPolicyUiOption> conflictPolicyOptions = [
            new ConflictPolicyUiOption("keep_both", Localization.TCurrent("i18n.settings_catalog.conflict_policy.keep_both")),
            new ConflictPolicyUiOption("skip", Localization.TCurrent("i18n.settings_catalog.conflict_policy.skip")),
            new ConflictPolicyUiOption("replace", Localization.TCurrent("i18n.settings_catalog.conflict_policy.replace")),
        ];
        IReadOnlyList<SettingCategory> categories = [
            new SettingCategory("general", Localization.TCurrent("i18n.settings_catalog.category.general.title"), "⚙", Localization.TCurrent("i18n.settings_catalog.category.general.keywords")),
            new SettingCategory("management", Localization.TCurrent("i18n.settings_catalog.category.management.title"), "🧰", Localization.TCurrent("i18n.settings_catalog.category.management.keywords")),
            new SettingCategory("appearance", Localization.TCurrent("i18n.settings_catalog.category.appearance.title"), "🎨", Localization.TCurrent("i18n.settings_catalog.category.appearance.keywords")),
            new SettingCategory("terminal", Localization.TCurrent("i18n.settings_catalog.category.terminal.title"), ">_", Localization.TCurrent("i18n.settings_catalog.category.terminal.keywords")),
            new SettingCategory("connection", Localization.TCurrent("i18n.settings_catalog.category.connection.title"), "🔌", Localization.TCurrent("i18n.settings_catalog.category.connection.keywords")),
            new SettingCategory("files", Localization.TCurrent("i18n.settings_catalog.category.files.title"), "📁", Localization.TCurrent("i18n.settings_catalog.category.files.keywords")),
            new SettingCategory("security", Localization.TCurrent("i18n.settings_catalog.category.security.title"), "🔐", Localization.TCurrent("i18n.settings_catalog.category.security.keywords")),
            new SettingCategory("backup-sync", Localization.TCurrent("i18n.settings_catalog.category.backup_sync.title"), "☁", Localization.TCurrent("i18n.settings_catalog.category.backup_sync.keywords")),
            new SettingCategory("ai", Localization.TCurrent("i18n.settings_catalog.category.ai.title"), "🤖", Localization.TCurrent("i18n.settings_catalog.category.ai.keywords")),
            new SettingCategory("mcp", "MCP", "🔗", Localization.TCurrent("i18n.settings_catalog.category.mcp.keywords")),
            new SettingCategory("shortcuts", Localization.TCurrent("i18n.settings_catalog.category.shortcuts.title"), "⌨", Localization.TCurrent("i18n.settings_catalog.category.shortcuts.keywords")),
            new SettingCategory("updates", Localization.TCurrent("i18n.settings_catalog.category.updates.title"), "⬆", Localization.TCurrent("i18n.settings_catalog.category.updates.keywords")),
            new SettingCategory("about", Localization.TCurrent("i18n.settings_catalog.category.about.title"), "ℹ", Localization.TCurrent("i18n.settings_catalog.category.about.keywords")),
        ];
        IReadOnlyList<SubpageOption> terminalSubpageOptions = [
            new SubpageOption("display", Localization.TCurrent("i18n.settings_catalog.terminal_subpage.display")),
            new SubpageOption("input", Localization.TCurrent("i18n.settings_catalog.terminal_subpage.input")),
            new SubpageOption("shell", Localization.TCurrent("i18n.settings_catalog.terminal_subpage.shell")),
            new SubpageOption("automation", Localization.TCurrent("i18n.settings_catalog.terminal_subpage.automation")),
        ];
        IReadOnlyList<ShortcutHelp> shortcuts = [
            new ShortcutHelp("Ctrl/Cmd + Shift + P", Localization.TCurrent("i18n.settings_catalog.shortcut.open_command_palette")),
            new ShortcutHelp("Ctrl/Cmd + Shift + T", Localization.TCurrent("i18n.settings_catalog.shortcut.new_local_terminal_tab")),
            new ShortcutHelp("Ctrl/Cmd + Shift + N", Localization.TCurrent("i18n.settings_catalog.shortcut.new_window")),
            new ShortcutHelp("Ctrl/Cmd + W", Localization.TCurrent("i18n.settings_catalog.shortcut.close_current_tab")),
            new ShortcutHelp("Ctrl + Tab / Ctrl + Shift + Tab", Localization.TCurrent("i18n.settings_catalog.shortcut.switch_next_previous_tab")),
            new ShortcutHelp("Ctrl/Cmd + 1…9", Localization.TCurrent("i18n.settings_catalog.shortcut.switch_tab_by_number")),
            new ShortcutHelp("Ctrl/Cmd + Shift + M", Localization.TCurrent("i18n.settings_catalog.shortcut.maximize_restore_pane")),
            new ShortcutHelp("Ctrl/Cmd + Shift + L", Localization.TCurrent("i18n.settings_catalog.shortcut.lock_app")),
            new ShortcutHelp("Ctrl/Cmd + F", Localization.TCurrent("i18n.settings_catalog.shortcut.find_in_terminal")),
            new ShortcutHelp("Ctrl/Cmd + +/-/0", Localization.TCurrent("i18n.settings_catalog.shortcut.zoom_terminal_font")),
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
