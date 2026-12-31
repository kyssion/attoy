using System.Security.Cryptography;
using Attoy.Core.I18n;

namespace Attoy.Ai;

/// <summary>Static metadata for one supported local AI CLI agent.</summary>
public sealed record AiCliAdapter(
    string Id,
    string Name,
    string Program,
    string Description,
    IReadOnlyList<string> LoginArgs,
    IReadOnlyList<string>? AuthProbeArgs = null,
    bool LoginClearsCredentials = false)
{
    public bool HasAuthProbe => AuthProbeArgs is { Count: > 0 };
}

/// <summary>The seven local CLI agents Attoy can launch with an isolated runtime.</summary>
public static class AiCliAdapters
{
    public static IReadOnlyList<AiCliAdapter> All { get; } =
    [
        new("claude-code", "Claude Code", "claude", "Anthropic Claude Code CLI（claude）",
            ["auth", "login"], ["auth", "status", "--json"]),
        new("codex", "Codex CLI", "codex", "OpenAI Codex CLI（codex）",
            ["login"], ["login", "status"], LoginClearsCredentials: true),
        new("opencode", "OpenCode", "opencode", "OpenCode CLI（opencode）",
            ["auth", "login"]),
        new("pi", "Pi Coding Agent", "pi", "Pi Coding Agent CLI（pi）",
            []),
        new("qoder", "Qoder CLI", "qodercli", "Qoder CLI（qodercli）",
            ["login"], ["status", "-o", "json"]),
        new("codebuddy", "CodeBuddy Code CLI", "codebuddy", "CodeBuddy Code CLI（codebuddy）",
            []),
        new("antigravity", "Antigravity CLI", "agy", "Google Antigravity CLI（agy）",
            ["login"], ["login", "--status"]),
    ];

    public static AiCliAdapter? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : All.FirstOrDefault(a => string.Equals(a.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string NewServerName() =>
        "attoy_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

/// <summary>Result of looking up one CLI executable without executing it.</summary>
public sealed record AiCliDiscoveryResult(
    AiCliAdapter Adapter,
    bool Installed,
    string ExecutablePath,
    string Source,
    string Message);

/// <summary>
/// Resolves CLI programs from an explicit path, PATH, or common install directories.
/// It never invokes a shell, so user input cannot be interpreted as a command.
/// </summary>
public static class AiCliDiscovery
{
    public static AiCliDiscoveryResult Discover(
        string adapterId,
        string? customPath = null,
        string? pathEnv = null,
        string? homeDirectory = null,
        string? localAppData = null)
    {
        var adapter = AiCliAdapters.Find(adapterId)
            ?? throw new AiCliException(AiCliFailureKind.Unsupported, Localization.FormatCurrent("i18n.ai_core.unknown_cli_adapter", adapterId));
        var home = ResolveHome(homeDirectory);
        var pathValue = pathEnv ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var custom = (customPath ?? string.Empty).Trim();
        if (custom.Length > 0)
        {
            if (custom.Length > 1024 || custom.Any(char.IsControl))
                return new AiCliDiscoveryResult(adapter, false, string.Empty, "custom", Localization.TCurrent("i18n.ai_core.specified_cli_path_invalid"));
            var expanded = ExpandTilde(custom, home);
            if (Path.IsPathRooted(expanded))
            {
                var full = Path.GetFullPath(expanded);
                return IsExecutableFile(full)
                    ? new AiCliDiscoveryResult(adapter, true, full, "custom", Localization.TCurrent("i18n.ai_core.using_specified_cli_path"))
                    : new AiCliDiscoveryResult(adapter, false, string.Empty, "custom", Localization.FormatCurrent("i18n.ai_core.specified_cli_path_not_executable", full));
            }
            if (!expanded.Contains(Path.DirectorySeparatorChar) && !expanded.Contains(Path.AltDirectorySeparatorChar))
            {
                var named = FindInDirectories(adapter, expanded, SplitPath(pathValue), home);
                if (named is not null)
                    return new AiCliDiscoveryResult(adapter, true, named, "custom", Localization.TCurrent("i18n.ai_core.specified_cli_found_in_path"));
            }
            return new AiCliDiscoveryResult(adapter, false, string.Empty, "custom", Localization.TCurrent("i18n.ai_core.specified_cli_path_must_be_absolute_or_name"));
        }

        var pathMatch = FindInDirectories(adapter, adapter.Program, SplitPath(pathValue), home);
        if (pathMatch is not null)
            return new AiCliDiscoveryResult(adapter, true, pathMatch, "path", Localization.TCurrent("i18n.ai_core.cli_found_in_path"));

        foreach (var directory in CommonDirectories(adapter, home, localAppData))
        {
            var found = FindInDirectory(adapter.Program, directory);
            if (found is not null)
                return new AiCliDiscoveryResult(adapter, true, found, "common", Localization.FormatCurrent("i18n.ai_core.cli_found_in_common_dir", directory));
        }
        return new AiCliDiscoveryResult(adapter, false, string.Empty, "auto",
            Localization.FormatCurrent("i18n.ai_core.cli_not_found", adapter.Name, adapter.Program));
    }

    private static string? FindInDirectories(AiCliAdapter adapter, string program, IEnumerable<string> directories, string home)
    {
        foreach (var directory in directories)
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var expanded = ExpandTilde(directory.Trim().Trim('"'), home);
            var found = FindInDirectory(program, expanded);
            if (found is not null) return found;
        }
        return null;
    }

    private static string? FindInDirectory(string program, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        foreach (var name in CandidateNames(program))
        {
            string candidate;
            try { candidate = Path.GetFullPath(Path.Combine(directory, name)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (IsExecutableFile(candidate)) return candidate;
        }
        return null;
    }

    private static IEnumerable<string> CandidateNames(string program)
    {
        if (!OperatingSystem.IsWindows())
        {
            yield return program;
            yield break;
        }
        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD;.PS1")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        yield return program;
        if (Path.HasExtension(program)) yield break;
        foreach (var extension in extensions)
        {
            var normalized = extension.StartsWith('.') ? extension : "." + extension;
            yield return program + normalized.ToLowerInvariant();
        }
    }

    private static IEnumerable<string> CommonDirectories(AiCliAdapter adapter, string home, string? localAppData)
    {
        yield return Path.Combine(home, ".qoder", "entry");
        yield return Path.Combine(home, ".qoder", "bin");
        yield return Path.Combine(home, ".opencode", "bin");
        yield return Path.Combine(home, ".local", "bin");
        yield return Path.Combine(home, ".npm-global", "bin");
        yield return Path.Combine(home, ".bun", "bin");
        yield return "/opt/homebrew/bin";
        yield return "/usr/local/bin";
        if (adapter.Id == "pi") yield return Path.Combine(home, ".pi", "agent", "bin");
        if (adapter.Id == "antigravity")
        {
            var local = localAppData ?? Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(local)) yield return Path.Combine(local, "agy", "bin");
        }
        if (adapter.Id == "claude-code") yield return Path.Combine(home, ".claude", "local");
    }

    private static IEnumerable<string> SplitPath(string pathEnv) =>
        pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string ResolveHome(string? homeDirectory)
    {
        if (!string.IsNullOrWhiteSpace(homeDirectory))
        {
            try { return Path.GetFullPath(homeDirectory.Trim()); }
            catch (Exception) { }
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile)) return profile;
        return Environment.GetEnvironmentVariable("HOME") ?? Environment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty;
    }

    private static string ExpandTilde(string value, string home)
    {
        if (value == "~") return home;
        if (value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
            return Path.Combine(home, value[2..]);
        return value;
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (OperatingSystem.IsWindows()) return true;
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

public enum AiCliAuthState
{
    Unknown,
    Configured,
    SignedOut,
    Failed,
}

public sealed record AiCliAuthResult(AiCliAuthState State, string Message);

/// <summary>Pure classification of non-interactive CLI login status output.</summary>
public static class AiCliAuthClassifier
{
    public static AiCliAuthState Classify(string adapterId, string? stdout, string? stderr, bool failed)
    {
        var id = (adapterId ?? string.Empty).Trim().ToLowerInvariant();
        stdout ??= string.Empty;
        stderr ??= string.Empty;
        var text = stdout + "\n" + stderr;
        var lower = text.ToLowerInvariant();
        if (AiCliErrors.IsLoginFailure(text)) return AiCliAuthState.SignedOut;
        switch (id)
        {
            case "claude-code":
            {
                if (TryReadBool(stdout, "loggedIn", out var loggedIn))
                {
                    if (loggedIn && !failed) return AiCliAuthState.Configured;
                    if (!loggedIn) return AiCliAuthState.SignedOut;
                }
                return AiCliAuthState.Unknown;
            }
            case "codex":
                if (!failed && lower.Contains("logged in using", StringComparison.Ordinal)) return AiCliAuthState.Configured;
                if (failed && (lower.Contains("not logged in", StringComparison.Ordinal) || lower.Contains("login required", StringComparison.Ordinal)))
                    return AiCliAuthState.SignedOut;
                return AiCliAuthState.Unknown;
            case "qoder":
            {
                if (TryReadBool(stdout, "logged_in", out var loggedIn))
                {
                    if (loggedIn && !failed) return AiCliAuthState.Configured;
                    if (!loggedIn) return AiCliAuthState.SignedOut;
                }
                return AiCliAuthState.Unknown;
            }
            case "antigravity":
                if (!failed && lower.Contains("signed in as", StringComparison.Ordinal)) return AiCliAuthState.Configured;
                if (failed && lower.Contains("not signed in", StringComparison.Ordinal)) return AiCliAuthState.SignedOut;
                return AiCliAuthState.Unknown;
            case "opencode":
                return failed ? AiCliAuthState.Unknown : ClassifyOpenCode(stdout);
            default:
                return AiCliAuthState.Unknown;
        }
    }

    private static AiCliAuthState ClassifyOpenCode(string stdout)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(stdout);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return AiCliAuthState.Unknown;
            if (doc.RootElement.GetArrayLength() == 0) return AiCliAuthState.SignedOut;
            foreach (var provider in doc.RootElement.EnumerateArray())
            {
                if (provider.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                if (provider.TryGetProperty("connections", out var connections) &&
                    connections.ValueKind == System.Text.Json.JsonValueKind.Array &&
                    connections.GetArrayLength() > 0)
                    return AiCliAuthState.Configured;
            }
            return AiCliAuthState.Unknown;
        }
        catch (System.Text.Json.JsonException)
        {
            return AiCliAuthState.Unknown;
        }
    }

    private static bool TryReadBool(string stdout, string propertyName, out bool value)
    {
        value = false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(stdout);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty(propertyName, out var element)) return false;
            if (element.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)) return false;
            value = element.GetBoolean();
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
