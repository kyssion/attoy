using System.Text.Json;

namespace Attoy.Core.Settings;

/// <summary>Shared settings sync between devices; device settings stay on this installation.</summary>
public enum SettingScope
{
    Shared,
    Device,
}

public enum SettingType
{
    Boolean,
    Integer,
    Number,
    String,
    StringArray,
    Object,
}

/// <summary>Describes one known setting: storage scope, value type, default and optional constraints.</summary>
public sealed record SettingDefinition
{
    public required string Key { get; init; }
    public required SettingScope Scope { get; init; }
    public required SettingType Type { get; init; }
    /// <summary>Default value as raw JSON text (for example "5000", "false", "\"ask\"").</summary>
    public required string DefaultJson { get; init; }
    public IReadOnlyList<string>? AllowedStrings { get; init; }
    public long? MinInteger { get; init; }
    public long? MaxInteger { get; init; }
    public string? Description { get; init; }
}

/// <summary>
/// Registry of settings owned by Attoy. Only settings in this registry are writable
/// through <see cref="SettingsService"/>; feature work registers new keys here as they land.
/// Keys mirror Motty's savedState JSON names where the same setting exists.
/// </summary>
public sealed class SettingsRegistry
{
    private readonly Dictionary<string, SettingDefinition> _definitions = new(StringComparer.Ordinal);

    public SettingsRegistry() { }

    public SettingsRegistry(IEnumerable<SettingDefinition> definitions)
    {
        foreach (var definition in definitions) Register(definition);
    }

    public void Register(SettingDefinition definition)
    {
        if (!Records.ConfigLimits.ValidName(definition.Key))
            throw new ArgumentException("setting key must be 1..256 bytes without NUL", nameof(definition));
        if (!Records.ConfigLimits.IsValidJson(System.Text.Encoding.UTF8.GetBytes(definition.DefaultJson)))
            throw new ArgumentException($"setting {definition.Key} has invalid default JSON", nameof(definition));
        if (!_definitions.TryAdd(definition.Key, definition))
            throw new ArgumentException($"duplicate setting key: {definition.Key}", nameof(definition));
    }

    public bool TryGet(string key, out SettingDefinition definition) => _definitions.TryGetValue(key, out definition!);

    public SettingDefinition Get(string key) =>
        _definitions.TryGetValue(key, out var definition)
            ? definition
            : throw new SettingException($"unknown setting: {key}");

    public IReadOnlyCollection<SettingDefinition> All => _definitions.Values;

    /// <summary>The initial registry used by the application shell.</summary>
    public static SettingsRegistry CreateDefault()
    {
        var registry = new SettingsRegistry();
        // Device-local appearance and language settings.
        registry.Register(new SettingDefinition
        {
            Key = "toast_position", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"top-right\"",
            AllowedStrings = ["top-left", "top-center", "top-right", "bottom-left", "bottom-center", "bottom-right"],
            Description = "In-app toast position",
        });
        registry.Register(new SettingDefinition
        {
            Key = "nav_hidden_pages", Scope = SettingScope.Device, Type = SettingType.StringArray, DefaultJson = "[]",
            Description = "Sidebar pages hidden by the user",
        });
        registry.Register(new SettingDefinition
        {
            Key = "nav_order", Scope = SettingScope.Device, Type = SettingType.StringArray, DefaultJson = "[]",
            Description = "Sidebar page order",
        });
        registry.Register(new SettingDefinition
        {
            Key = "local_only_mode", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Hide non-local pages and keep only local terminal + settings",
        });
        registry.Register(new SettingDefinition
        {
            Key = "language", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"zh-CN\"",
            AllowedStrings = ["en", "zh-CN", "zh-TW"], Description = "UI language",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ai_agent_mode_approved", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "User approved switching the AI assistant to Agent mode",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ai_lifecycle_hooks", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"[]\"",
            Description = "Local AI lifecycle hooks JSON (event/command list; device-only, never synced)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ai_custom_instructions", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Custom AI assistant instructions saved on this device (max 256 characters)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "theme", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"system\"",
            AllowedStrings = ["system", "dark", "light", "custom"], Description = "Interface theme mode",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_font_size", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "13",
            MinInteger = 9, MaxInteger = 28, Description = "Terminal font size",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_font_family", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Terminal font family",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_padding", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "4",
            MinInteger = 0, MaxInteger = 32, Description = "Terminal inner padding",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_line_height", Scope = SettingScope.Device, Type = SettingType.Number, DefaultJson = "1.0",
            Description = "Terminal line height factor",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_cursor_shape", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"block\"",
            AllowedStrings = ["block", "bar", "underline"], Description = "Terminal cursor shape",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_cursor_blink", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Blink terminal cursor",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_intense_bold", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Render bold ANSI colors as bright colors",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_background_opacity", Scope = SettingScope.Device, Type = SettingType.Number, DefaultJson = "1.0",
            Description = "Terminal background image opacity (0.2-1.0)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_background_image", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Optional terminal background image path",
        });
        registry.Register(new SettingDefinition
        {
            Key = "local_shell_path", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Custom local shell executable path",
        });
        registry.Register(new SettingDefinition
        {
            Key = "local_shell_args", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Custom local shell arguments",
        });
        registry.Register(new SettingDefinition
        {
            Key = "local_shell_env", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Custom local shell environment overrides (KEY=VALUE;...)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "notifications_enabled", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Enable desktop notifications",
        });
        registry.Register(new SettingDefinition
        {
            Key = "bell_notifications", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Notify when a terminal bell rings",
        });
        registry.Register(new SettingDefinition
        {
            Key = "session_restore", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Restore open terminal tabs on startup",
        });
        registry.Register(new SettingDefinition
        {
            Key = "window_width", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "1180",
            MinInteger = 640, Description = "Window width",
        });
        registry.Register(new SettingDefinition
        {
            Key = "window_height", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "760",
            MinInteger = 480, Description = "Window height",
        });
        registry.Register(new SettingDefinition
        {
            Key = "window_x", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "0",
            MinInteger = -20000, MaxInteger = 20000, Description = "Window left position",
        });
        registry.Register(new SettingDefinition
        {
            Key = "window_y", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "0",
            MinInteger = -20000, MaxInteger = 20000, Description = "Window top position",
        });
        registry.Register(new SettingDefinition
        {
            Key = "window_maximized", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Window maximized state",
        });
        registry.Register(new SettingDefinition
        {
            Key = "tray_enabled", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Show system tray icon",
        });
        registry.Register(new SettingDefinition
        {
            Key = "close_to_tray", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Closing the last window hides to tray instead of quitting",
        });
        registry.Register(new SettingDefinition
        {
            Key = "global_hotkey_show", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"CmdOrCtrl+Alt+A\"",
            Description = "Global hotkey to show/focus Attoy",
        });
        registry.Register(new SettingDefinition
        {
            Key = "update_channel", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"stable\"",
            AllowedStrings = ["stable", "beta"], Description = "Update channel",
        });
        registry.Register(new SettingDefinition
        {
            Key = "update_auto_check", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Check for updates automatically",
        });
        // Shared settings (eligible for cloud sync through the "设置" category).
        registry.Register(new SettingDefinition
        {
            Key = "terminal_scrollback", Scope = SettingScope.Shared, Type = SettingType.Integer, DefaultJson = "5000",
            MinInteger = 1000, MaxInteger = 100000, Description = "Scrollback lines for new terminal tabs",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_scrollback_unlimited", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Keep unlimited scrollback",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_clipboard", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"ask\"",
            AllowedStrings = ["block", "ask", "allow"], Description = "Remote clipboard (OSC 52) write policy",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_copy_on_select", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_right_click_paste", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_auto_links", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Automatically detect HTTP/HTTPS and file path links in terminal output (OSC 8 links stay active)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "tab_orientation", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"horizontal\"",
            AllowedStrings = ["horizontal", "vertical"], Description = "Tab strip orientation",
        });
        registry.Register(new SettingDefinition
        {
            Key = "max_tabs", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "12",
            MinInteger = 2, MaxInteger = 32, Description = "Maximum terminal tabs per window",
        });
        registry.Register(new SettingDefinition
        {
            Key = "tab_hover_switch", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Switch to a tab when the pointer hovers over it",
        });
        registry.Register(new SettingDefinition
        {
            Key = "tab_double_click_action", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"rename\"",
            AllowedStrings = ["rename", "none"], Description = "Action when double-clicking a terminal tab",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_scheme_dark", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"\"",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_scheme_light", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"\"",
        });
        registry.Register(new SettingDefinition
        {
            Key = "outbound_proxy_profile", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Default named outbound proxy profile for hosts without a per-host override",
        });
        registry.Register(new SettingDefinition
        {
            Key = "connection_timeout_seconds", Scope = SettingScope.Shared, Type = SettingType.Integer, DefaultJson = "15",
            MinInteger = 1, MaxInteger = 300,
        });
        registry.Register(new SettingDefinition
        {
            Key = "connection_keepalive_seconds", Scope = SettingScope.Shared, Type = SettingType.Integer, DefaultJson = "30",
            MinInteger = 0, MaxInteger = 3600,
        });
        registry.Register(new SettingDefinition
        {
            Key = "connection_reconnect", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"on\"",
            AllowedStrings = ["off", "on", "ask"], Description = "Automatic reconnect policy",
        });
        registry.Register(new SettingDefinition
        {
            Key = "close_on_end", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"keep\"",
            AllowedStrings = ["keep", "clean", "always"],
        });
        registry.Register(new SettingDefinition
        {
            Key = "shell_integration", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Inject private bash/zsh hooks that report cwd/prompt/command markers (OSC 7/133)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "input_compatibility", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Warn/convert fullwidth spaces/dashes and smart quotes before sending terminal input",
        });
        registry.Register(new SettingDefinition
        {
            Key = "command_history_enabled", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Record submitted terminal command lines in the local history panel",
        });
        registry.Register(new SettingDefinition
        {
            Key = "output_log_auto", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Automatically record terminal output for new non-sensitive sessions",
        });
        registry.Register(new SettingDefinition
        {
            Key = "output_log_directory", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Output log directory; empty uses <data-dir>/logs, relative paths are relative to the data directory",
        });
        registry.Register(new SettingDefinition
        {
            Key = "output_log_timestamp", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Prefix automatic/manual output log lines with local time",
        });
        registry.Register(new SettingDefinition
        {
            Key = "output_log_max_mb", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "4",
            MinInteger = 1, MaxInteger = 1024, Description = "Rotate an output log file after this size in MiB",
        });
        registry.Register(new SettingDefinition
        {
            Key = "output_log_keep_files", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "4",
            MinInteger = 1, MaxInteger = 32, Description = "Number of rotated output log files to keep",
        });
        registry.Register(new SettingDefinition
        {
            Key = "session_log_input", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Also record submitted command lines in the local session audit log",
        });
        registry.Register(new SettingDefinition
        {
            Key = "session_log_retention_days", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "0",
            MinInteger = 0, MaxInteger = 3650, Description = "Days to retain local session logs (0 = keep; max 5000 sessions still applies)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_follow_file_panel", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Let the terminal change directory to follow the remote file panel when an idle prompt is detected",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_parallel", Scope = SettingScope.Shared, Type = SettingType.Integer, DefaultJson = "2",
            MinInteger = 1, MaxInteger = 4,
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_keep_times", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"on\"",
            AllowedStrings = ["on", "off"],
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_compress_folders", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_follow", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"on\"",
            AllowedStrings = ["on", "off"],
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_download_archive", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Group downloads by server address and local date",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_download_directory", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Fixed local download directory (empty uses current local file panel folder)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "known_hosts_accept_new", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Automatically trust unknown host keys (changed/revoked keys still prompt)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_terminal_follow", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_panel_width", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "390",
            MinInteger = 260, MaxInteger = 900, Description = "Side file panel width",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_auto_open", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Automatically open the side file panel when an SSH session connects",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sftp_conflict_policy", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"keep_both\"",
            AllowedStrings = ["keep_both", "skip", "replace"], Description = "Default file transfer/paste conflict policy",
        });
        registry.Register(new SettingDefinition
        {
            Key = "file_preview_limit_mb", Scope = SettingScope.Shared, Type = SettingType.Integer, DefaultJson = "20",
            MinInteger = 0, MaxInteger = 10240, Description = "Built-in editor text preview/load limit in MiB (0 = unlimited)",
        });
        // Backup / sync configuration is device-local; secrets live in the vault.
        registry.Register(new SettingDefinition
        {
            Key = "sync_backend", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            AllowedStrings = ["", "webdav", "s3", "gist", "gitee", "gitea", "gitlab", "cnb"],
            Description = "Active cloud sync backend",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_webdav_url", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "WebDAV base URL",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_webdav_path", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"attoy-sync.bin\"",
            Description = "WebDAV remote sync file path",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_webdav_username", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "WebDAV username",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_webdav_allow_insecure", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Allow plain HTTP WebDAV endpoints on the local network",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_auto", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Run a sync once at startup when a backend is configured",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_scopes", Scope = SettingScope.Device, Type = SettingType.StringArray, DefaultJson = "[]",
            Description = "Enabled sync scopes; empty means all scopes",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_endpoint", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "S3-compatible endpoint URL",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_region", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"us-east-1\"",
            Description = "S3 signing region",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_bucket", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "S3 bucket",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_key", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"attoy/backup.attoybak\"",
            Description = "S3 object key",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_access_key", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "S3 access key id",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_path_style", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Use path-style S3 URLs (needed by MinIO and most self-hosted services)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_s3_allow_insecure", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Allow plain HTTP S3 endpoints on the local network",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_gist_id", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "GitHub Gist or Gitee snippet id",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_gist_file", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"attoy-sync.bin\"",
            Description = "File name inside the gist/snippet",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_gist_api", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Optional custom gist API base URL",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_repo_server", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Gitea or GitLab server base URL",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_repo_repository", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Repository owner/name or full GitLab path",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_repo_branch", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"main\"",
            Description = "Repository branch for the sync file",
        });
        registry.Register(new SettingDefinition
        {
            Key = "sync_repo_path", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"attoy/sync.bin\"",
            Description = "File path inside the repository",
        });
        registry.Register(new SettingDefinition
        {
            Key = "mcp_enabled", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Enable the in-app HTTP MCP server",
        });
        registry.Register(new SettingDefinition
        {
            Key = "mcp_host", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"127.0.0.1\"",
            Description = "HTTP MCP listen address (loopback by default)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "mcp_port", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "17890",
            MinInteger = 1, MaxInteger = 65535, Description = "HTTP MCP listen port",
        });
        registry.Register(new SettingDefinition
        {
            Key = "mcp_access", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"observe\"",
            AllowedStrings = ["observe", "ask", "all"], Description = "HTTP MCP tool access level",
        });
        registry.Register(new SettingDefinition
        {
            Key = "mcp_allow_remote", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Explicitly allow the HTTP MCP server to listen on a non-loopback address",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ai_transfer_root", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Local directory authorized for AI/MCP sftp_upload and sftp_download (empty disables them)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ai_max_hosts", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "7",
            MinInteger = 1, MaxInteger = 64, Description = "Maximum hosts/terminals (1-64) exposed in one AI context",
        });
        registry.Register(new SettingDefinition
        {
            Key = "privacy_mask", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Mask host addresses/users in host lists",
        });
        registry.Register(new SettingDefinition
        {
            Key = "log_retention_days", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "30",
            MinInteger = 0, MaxInteger = 3650, Description = "Delete application log files older than N days (0 = never)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "custom_themes", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"[]\"",
            Description = "User-created terminal/UI themes JSON (shared)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ui_font_family", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Interface font family override (empty uses system font)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "ui_font_size", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "13",
            MinInteger = 10, MaxInteger = 20, Description = "Interface base font size",
        });
        registry.Register(new SettingDefinition
        {
            Key = "theme_corner_radius", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "8",
            MinInteger = 0, MaxInteger = 20, Description = "Interface corner radius",
        });
        registry.Register(new SettingDefinition
        {
            Key = "logo_color", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"#2563EB\"",
            Description = "Brand logo background color",
        });
        registry.Register(new SettingDefinition
        {
            Key = "logo_size", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "30",
            MinInteger = 18, MaxInteger = 48, Description = "Brand logo size",
        });
        registry.Register(new SettingDefinition
        {
            Key = "follow_terminal_scheme", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Derive interface theme colors from the active terminal color scheme",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_background_blur", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "0",
            MinInteger = 0, MaxInteger = 30, Description = "Terminal background image blur radius",
        });
        registry.Register(new SettingDefinition
        {
            Key = "custom_theme_active", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Active custom UI theme id (empty uses built-in appearance)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "toolbar_layout", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"{}\"",
            Description = "Terminal toolbar docking layout JSON (shared)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "side_panel_layout", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"{}\"",
            Description = "Universal side panel layout/state JSON (shared)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "startup_hosts", Scope = SettingScope.Device, Type = SettingType.StringArray, DefaultJson = "[]",
            Description = "Host ids to connect on startup (in order)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "show_terminal_rtt", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Show terminal connection latency/RTT status",
        });
        registry.Register(new SettingDefinition
        {
            Key = "window_title_follow_session", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Include active session title in the window title",
        });
        registry.Register(new SettingDefinition
        {
            Key = "tray_show_status", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Show app version and active session count in the tray tooltip",
        });
        registry.Register(new SettingDefinition
        {
            Key = "vertical_tabs_aggregate", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Group vertical tabs by connection target (display only)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "vertical_tabs_auto_collapse", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Automatically collapse vertical tab list without changing terminal width",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_word_delimiters", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\" ()[]{},;|\"",
            Description = "Extra terminal word delimiter characters for double-click selection",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_sixel_advertise", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Advertise SIXEL graphics support in terminal DA1 replies and render SIXEL images",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_force_cursor_style", Scope = SettingScope.Shared, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Force the configured cursor shape instead of DECSCUSR sequences",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_ligatures", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "true",
            Description = "Enable terminal programming font ligatures when supported by the font",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_cursor_trail", Scope = SettingScope.Shared, Type = SettingType.String, DefaultJson = "\"off\"",
            AllowedStrings = ["off", "fast", "smooth"], Description = "Terminal cursor trail animation",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_scrollbar_width", Scope = SettingScope.Device, Type = SettingType.Integer, DefaultJson = "12",
            MinInteger = 4, MaxInteger = 24, Description = "Terminal scrollbar width",
        });
        registry.Register(new SettingDefinition
        {
            Key = "terminal_predictive_echo", Scope = SettingScope.Device, Type = SettingType.Boolean, DefaultJson = "false",
            Description = "Show predictive local echo for SSH terminal input",
        });
        registry.Register(new SettingDefinition
        {
            Key = "command_catalog_url", Scope = SettingScope.Device, Type = SettingType.String, DefaultJson = "\"\"",
            Description = "Optional online command catalog URL (utf-8 lines)",
        });
        registry.Register(new SettingDefinition
        {
            Key = "remembered_directories", Scope = SettingScope.Device, Type = SettingType.Object, DefaultJson = "{}",
            Description = "Remembered terminal directories keyed by host or local",
        });
        registry.Register(new SettingDefinition
        {
            Key = "highlight_disabled_builtins", Scope = SettingScope.Shared, Type = SettingType.StringArray, DefaultJson = "[]",
            Description = "Built-in highlight rule ids disabled by the user",
        });
        return registry;
    }
}

public sealed class SettingException : Exception
{
    public SettingException(string message) : base(message) { }
}
