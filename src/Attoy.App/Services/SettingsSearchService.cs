using Attoy.App.ViewModels;

namespace Attoy.App.Services;

/// <summary>Searchable settings registry entries and pinyin-aware category/item filtering.</summary>
public static class SettingsSearchService
{
    public static IReadOnlyList<SettingSearchItem> Entries =>
    [
        new(Localization.TCurrent("i18n.settings_search.theme.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.theme.keywords"), "theme"),
        new(Localization.TCurrent("i18n.settings_search.language.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.language.keywords"), "language"),
        new(Localization.TCurrent("i18n.settings_search.toast_position.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.toast_position.keywords"), "toast_position"),
        new(Localization.TCurrent("i18n.settings_search.local_only_mode.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.local_only_mode.keywords"), "local_only_mode"),
        new(Localization.TCurrent("i18n.settings_search.terminal_scheme.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.terminal_scheme.keywords"), "terminal_scheme_dark"),
        new(Localization.TCurrent("i18n.settings_search.tab_orientation.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.tab_orientation.keywords"), "tab_orientation"),
        new(Localization.TCurrent("i18n.settings_search.theme_corner_radius.title"), "appearance", null, Localization.TCurrent("i18n.settings_search.theme_corner_radius.keywords"), "theme_corner_radius"),
        new(Localization.TCurrent("i18n.settings_search.terminal_font_size.title"), "terminal", "display", Localization.TCurrent("i18n.settings_search.terminal_font_size.keywords"), "terminal_font_size"),
        new(Localization.TCurrent("i18n.settings_search.terminal_cursor_shape.title"), "terminal", "display", Localization.TCurrent("i18n.settings_search.terminal_cursor_shape.keywords"), "terminal_cursor_shape"),
        new(Localization.TCurrent("i18n.settings_search.terminal_ligatures.title"), "terminal", "display", Localization.TCurrent("i18n.settings_search.terminal_ligatures.keywords"), "terminal_ligatures"),
        new(Localization.TCurrent("i18n.settings_search.terminal_sixel_advertise.title"), "terminal", "display", Localization.TCurrent("i18n.settings_search.terminal_sixel_advertise.keywords"), "terminal_sixel_advertise"),
        new(Localization.TCurrent("i18n.settings_search.terminal_background_image.title"), "terminal", "display", Localization.TCurrent("i18n.settings_search.terminal_background_image.keywords"), "terminal_background_image"),
        new(Localization.TCurrent("i18n.settings_search.terminal_clipboard.title"), "terminal", "input", Localization.TCurrent("i18n.settings_search.terminal_clipboard.keywords"), "terminal_clipboard"),
        new(Localization.TCurrent("i18n.settings_search.terminal_auto_links.title"), "terminal", "input", Localization.TCurrent("i18n.settings_search.terminal_auto_links.keywords"), "terminal_auto_links"),
        new(Localization.TCurrent("i18n.settings_search.terminal_word_delimiters.title"), "terminal", "input", Localization.TCurrent("i18n.settings_search.terminal_word_delimiters.keywords"), "terminal_word_delimiters"),
        new(Localization.TCurrent("i18n.settings_search.local_shell_path.title"), "terminal", "shell", Localization.TCurrent("i18n.settings_search.local_shell_path.keywords"), "local_shell_path"),
        new(Localization.TCurrent("i18n.settings_search.shell_integration.title"), "terminal", "automation", Localization.TCurrent("i18n.settings_search.shell_integration.keywords"), "shell_integration"),
        new(Localization.TCurrent("i18n.settings_search.output_log_auto.title"), "terminal", "automation", Localization.TCurrent("i18n.settings_search.output_log_auto.keywords"), "output_log_auto"),
        new(Localization.TCurrent("i18n.settings_search.session_log_retention_days.title"), "terminal", "automation", Localization.TCurrent("i18n.settings_search.session_log_retention_days.keywords"), "session_log_retention_days"),
        new(Localization.TCurrent("i18n.settings_search.startup_hosts.title"), "general", null, Localization.TCurrent("i18n.settings_search.startup_hosts.keywords"), "startup_hosts"),
        new(Localization.TCurrent("i18n.settings_search.show_terminal_rtt.title"), "general", null, Localization.TCurrent("i18n.settings_search.show_terminal_rtt.keywords"), "show_terminal_rtt"),
        new(Localization.TCurrent("i18n.settings_search.connection_timeout_seconds.title"), "connection", null, Localization.TCurrent("i18n.settings_search.connection_timeout_seconds.keywords"), "connection_timeout_seconds"),
        new(Localization.TCurrent("i18n.settings_search.outbound_proxy_profile.title"), "connection", null, Localization.TCurrent("i18n.settings_search.outbound_proxy_profile.keywords"), "outbound_proxy_profile"),
        new(Localization.TCurrent("i18n.settings_search.sftp_parallel.title"), "files", null, Localization.TCurrent("i18n.settings_search.sftp_parallel.keywords"), "sftp_parallel"),
        new(Localization.TCurrent("i18n.settings_search.file_preview_limit_mb.title"), "files", null, Localization.TCurrent("i18n.settings_search.file_preview_limit_mb.keywords"), "file_preview_limit_mb"),
        new(Localization.TCurrent("i18n.settings_search.sftp_follow.title"), "files", null, Localization.TCurrent("i18n.settings_search.sftp_follow.keywords"), "sftp_follow"),
        new(Localization.TCurrent("i18n.settings_search.privacy_mask.title"), "security", null, Localization.TCurrent("i18n.settings_search.privacy_mask.keywords"), "privacy_mask"),
        new(Localization.TCurrent("i18n.settings_search.log_retention_days.title"), "security", null, Localization.TCurrent("i18n.settings_search.log_retention_days.keywords"), "log_retention_days"),
        new(Localization.TCurrent("i18n.settings_search.identity_autofill.title"), "security", null, Localization.TCurrent("i18n.settings_search.identity_autofill.keywords"), null),
        new(Localization.TCurrent("i18n.settings_search.backup_sync.title"), "backup-sync", null, Localization.TCurrent("i18n.settings_search.backup_sync.keywords"), null),
        new(Localization.TCurrent("i18n.settings_search.ai_assistant.title"), "ai", null, Localization.TCurrent("i18n.settings_search.ai_assistant.keywords"), "ai_max_hosts"),
        new(Localization.TCurrent("i18n.settings_search.ai_custom_instructions.title"), "ai", null, Localization.TCurrent("i18n.settings_search.ai_custom_instructions.keywords"), "ai_custom_instructions"),
        new(Localization.TCurrent("i18n.settings_search.ai_lifecycle_hooks.title"), "ai", null, Localization.TCurrent("i18n.settings_search.ai_lifecycle_hooks.keywords"), "ai_lifecycle_hooks"),
        new("MCP", "mcp", null, Localization.TCurrent("i18n.settings_search.mcp.keywords"), null),
        new(Localization.TCurrent("i18n.settings_search.shortcuts.title"), "shortcuts", null, Localization.TCurrent("i18n.settings_search.shortcuts.keywords"), null),
        new(Localization.TCurrent("i18n.settings_search.updates.title"), "updates", null, Localization.TCurrent("i18n.settings_search.updates.keywords"), "update_auto_check"),
        new(Localization.TCurrent("i18n.settings_search.about_diagnostics.title"), "about", null, Localization.TCurrent("i18n.settings_search.about_diagnostics.keywords"), "log_retention_days"),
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
