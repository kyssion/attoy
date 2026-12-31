using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;

namespace Attoy.Ai;

public sealed record AiCliPluginProbeResult(bool Verified, IReadOnlyList<string> PluginIds, string Message);

public sealed record AiCliOpenCodeProbeResult(
    bool Verified,
    string Flavor,
    IReadOnlyList<string> ForeignMcpServers,
    string Message);

/// <summary>
/// Probes user-scope plugins for adapters that otherwise load them (Claude Code,
/// CodeBuddy, Qoder) so the private runtime can explicitly disable each one.
/// Fails closed when the list cannot be verified.
/// </summary>
public static class AiCliCompatibilityProbe
{
    private const int MaxOutputChars = 4 * 1024 * 1024;

    public static bool RequiresPluginProbe(string? adapterId) =>
        adapterId is "claude-code" or "codebuddy" or "qoder";

    public static async Task<AiCliPluginProbeResult> ProbeForeignPluginsAsync(
        string adapterId,
        string executablePath,
        string workspaceRoot,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var adapter = AiCliAdapters.Find(adapterId)
            ?? throw new AiCliException(AiCliFailureKind.Unsupported, Localization.FormatCurrent("i18n.ai_core.unknown_cli_adapter", adapterId));
        if (!RequiresPluginProbe(adapter.Id))
            return new AiCliPluginProbeResult(true, [], Localization.TCurrent("i18n.ai_core.plugin_probe_not_required"));
        if (string.IsNullOrWhiteSpace(executablePath) || executablePath.Any(char.IsControl))
            return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.cli_executable_invalid"));
        if (string.IsNullOrWhiteSpace(workspaceRoot) || workspaceRoot.Any(char.IsControl))
            return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.probe_workdir_invalid"));
        var root = Path.GetFullPath(workspaceRoot);
        var probeDir = Path.Combine(root, "probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(probeDir);
            TrySetUnixMode(probeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var arguments = new List<string>();
            if (adapter.Id == "claude-code")
            {
                var settingsPath = Path.Combine(probeDir, "probe-settings.json");
                File.WriteAllText(settingsPath, "{\"disableAllHooks\":true}");
                TrySetUnixMode(settingsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                arguments.AddRange(["--settings", settingsPath, "plugin", "list", "--json"]);
            }
            else if (adapter.Id == "codebuddy")
            {
                arguments.AddRange(["plugin", "list", "--json"]);
            }
            else
            {
                arguments.AddRange(["--setting-sources", "user", "plugins", "list", "--json"]);
            }

            using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = probeDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            AiCliProcess.Configure(startInfo, executablePath, arguments);
            using var process = new Process { StartInfo = startInfo };
            try
            {
                if (!process.Start())
                    return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_probe_start_failed"));
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_probe_start_failed"));
            }
            using var registration = linked.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { }
            });
            try { process.StandardInput.Close(); } catch (Exception) { }
            var stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxOutputChars, linked.Token);
            var stderrTask = ReadBoundedAsync(process.StandardError, 64 * 1024, linked.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_probe_timeout"));
            }
            var (stdout, stdoutExceeded) = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            if (stdoutExceeded)
                return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_list_output_too_large"));
            if (process.ExitCode != 0)
                return new AiCliPluginProbeResult(false, [], Localization.FormatCurrent("i18n.ai_core.plugin_list_command_failed", process.ExitCode));
            return ParsePluginIds(stdout);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_probe_failed"));
        }
        finally
        {
            try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, recursive: true); } catch (Exception) { }
        }
    }

    /// <summary>
    /// Detects the installed OpenCode isolation profile (v1 --pure vs v2 --standalone)
    /// and enumerates merged user/project MCP servers so the private run config can
    /// explicitly disable every foreign server. Fails closed when the profile or
    /// merged MCP list cannot be verified.
    /// </summary>
    public static async Task<AiCliOpenCodeProbeResult> ProbeOpenCodeAsync(
        string executablePath,
        string workspaceRoot,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || executablePath.Any(char.IsControl))
            return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.cli_executable_invalid"));
        if (string.IsNullOrWhiteSpace(workspaceRoot) || workspaceRoot.Any(char.IsControl))
            return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.probe_workdir_invalid"));
        var probeDir = Path.Combine(Path.GetFullPath(workspaceRoot), "opencode-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(probeDir);
            TrySetUnixMode(probeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var baseEnv = new Dictionary<string, string?>
            {
                ["OPENCODE_DISABLE_PROJECT_CONFIG"] = "1",
                ["OPENCODE_DISABLE_CLAUDE_CODE"] = "1",
                ["OPENCODE_DISABLE_AUTOUPDATE"] = "1",
                ["OPENCODE_DISABLE_DEFAULT_PLUGINS"] = "1",
                ["OPENCODE_DB"] = ":memory:",
            };
            var help = await RunProbeProcessAsync(executablePath, ["--help"], baseEnv, probeDir,
                cancellationToken, timeout ?? TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (!help.Started) return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.opencode_help_probe_start_failed"));
            if (help.TimedOut) return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.opencode_help_probe_timeout"));
            if (help.ExitCode != 0 || help.OutputExceeded)
                return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.opencode_help_probe_failed"));
            var flags = ExtractHelpFlags(help.Stdout + "\n" + help.Stderr);
            string flavor;
            if (flags.Contains("--pure")) flavor = "v1";
            else if (flags.Contains("--standalone")) flavor = "v2";
            else return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.opencode_isolation_flags_unrecognized"));

            var configEnv = new Dictionary<string, string?>(baseEnv);
            List<string> configArgs;
            if (flavor == "v2")
            {
                configEnv["OPENCODE_CONFIG_CONTENT"] = "{}";
                configArgs = ["--standalone", "debug", "config"];
            }
            else
            {
                configEnv["OPENCODE_CONFIG_CONTENT"] = "{\"permission\":\"deny\"}";
                configEnv["OPENCODE_DISABLE_EXTERNAL_SKILLS"] = "1";
                configEnv["OPENCODE_DISABLE_LSP_DOWNLOAD"] = "1";
                configEnv["OPENCODE_PERMISSION"] = "";
                configEnv["OPENCODE_PURE"] = "1";
                configArgs = ["debug", "config", "--pure"];
            }
            var config = await RunProbeProcessAsync(executablePath, configArgs, configEnv, probeDir,
                cancellationToken, timeout ?? TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (!config.Started) return new AiCliOpenCodeProbeResult(false, flavor, [], Localization.TCurrent("i18n.ai_core.opencode_config_probe_start_failed"));
            if (config.TimedOut) return new AiCliOpenCodeProbeResult(false, flavor, [], Localization.TCurrent("i18n.ai_core.opencode_config_probe_timeout"));
            if (config.ExitCode != 0 || config.OutputExceeded)
                return new AiCliOpenCodeProbeResult(false, flavor, [], Localization.TCurrent("i18n.ai_core.opencode_config_probe_failed"));
            if (!TryParseForeignMcp(config.Stdout, flavor, out var servers))
                return new AiCliOpenCodeProbeResult(false, flavor, [], Localization.TCurrent("i18n.ai_core.opencode_mcp_list_parse_failed"));
            return new AiCliOpenCodeProbeResult(true, flavor, servers, Localization.FormatCurrent("i18n.ai_core.opencode_probe_success", flavor, servers.Count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new AiCliOpenCodeProbeResult(false, string.Empty, [], Localization.TCurrent("i18n.ai_core.opencode_probe_failed"));
        }
        finally
        {
            try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, recursive: true); } catch (Exception) { }
        }
    }

    private static HashSet<string> ExtractHelpFlags(string text)
    {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith('-')) continue;
            var cut = line.IndexOf("  ", StringComparison.Ordinal);
            if (cut >= 0) line = line[..cut];
            foreach (var field in line.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                var name = field.Trim(',');
                var equals = name.IndexOf('=');
                if (equals >= 0) name = name[..equals];
                if (name.StartsWith("--", StringComparison.Ordinal)) flags.Add(name);
            }
        }
        return flags;
    }

    private static bool TryParseForeignMcp(string stdout, string flavor, out IReadOnlyList<string> servers)
    {
        servers = [];
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var found = new SortedSet<string>(StringComparer.Ordinal);
            if (flavor == "v1")
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                if (!doc.RootElement.TryGetProperty("mcp", out var mcp)) return true;
                if (mcp.ValueKind != JsonValueKind.Object) return false;
                foreach (var property in mcp.EnumerateObject())
                {
                    if (!ValidMcpName(property.Name)) return false;
                    found.Add(property.Name);
                }
                servers = found.ToList();
                return true;
            }
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var source in doc.RootElement.EnumerateArray())
                {
                    if (source.ValueKind != JsonValueKind.Object) return false;
                    if (!source.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) continue;
                    if (!info.TryGetProperty("mcp", out var mcp) || mcp.ValueKind != JsonValueKind.Object) continue;
                    CollectOpenCodeV2Mcp(mcp, found);
                }
                servers = found.ToList();
                return true;
            }
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (!doc.RootElement.TryGetProperty("mcp", out var mcp)) return true;
                if (mcp.ValueKind != JsonValueKind.Object) return false;
                CollectOpenCodeV2Mcp(mcp, found);
                servers = found.ToList();
                return true;
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void CollectOpenCodeV2Mcp(JsonElement mcp, SortedSet<string> found)
    {
        if (mcp.TryGetProperty("servers", out var native) && native.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in native.EnumerateObject())
            {
                if (ValidMcpName(property.Name)) found.Add(property.Name);
            }
            return;
        }
        foreach (var property in mcp.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object &&
                property.Value.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String)
            {
                if (ValidMcpName(property.Name)) found.Add(property.Name);
            }
        }
    }

    private static bool ValidMcpName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 128 && !name.Any(char.IsControl);

    private sealed record ProbeProcessResult(
        bool Started,
        bool TimedOut,
        int ExitCode,
        string Stdout,
        string Stderr,
        bool OutputExceeded);

    private static async Task<ProbeProcessResult> RunProbeProcessAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string?> environment,
        string workingDirectory,
        CancellationToken cancellationToken,
        TimeSpan timeout)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        AiCliProcess.Configure(startInfo, executablePath, arguments);
        foreach (var pair in environment)
        {
            if (pair.Value is null) startInfo.Environment.Remove(pair.Key);
            else startInfo.Environment[pair.Key] = pair.Value;
        }
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return new ProbeProcessResult(false, false, -1, string.Empty, string.Empty, false);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new ProbeProcessResult(false, false, -1, string.Empty, string.Empty, false);
        }
        using var registration = linked.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { }
        });
        try { process.StandardInput.Close(); } catch (Exception) { }
        var stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxOutputChars, linked.Token);
        var stderrTask = ReadBoundedAsync(process.StandardError, 64 * 1024, linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return new ProbeProcessResult(true, true, -1, string.Empty, string.Empty, false);
        }
        var (stdout, stdoutExceeded) = await stdoutTask.ConfigureAwait(false);
        var (stderr, _) = await stderrTask.ConfigureAwait(false);
        return new ProbeProcessResult(true, false, process.ExitCode, stdout, stderr, stdoutExceeded);
    }

    private static AiCliPluginProbeResult ParsePluginIds(string stdout)
    {
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_list_not_array"));
            var ids = new List<string>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String)
                    return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_list_entry_missing_id"));
                var id = idElement.GetString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || id.Any(char.IsControl))
                    return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_list_entry_invalid_id"));
                if (!ids.Contains(id, StringComparer.Ordinal)) ids.Add(id);
            }
            ids.Sort(StringComparer.Ordinal);
            return new AiCliPluginProbeResult(true, ids, Localization.FormatCurrent("i18n.ai_core.plugin_probe_success", ids.Count));
        }
        catch (JsonException)
        {
            return new AiCliPluginProbeResult(false, [], Localization.TCurrent("i18n.ai_core.plugin_list_invalid_json"));
        }
    }

    private static async Task<(string Text, bool Exceeded)> ReadBoundedAsync(StreamReader reader, int maxChars, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;
                if (builder.Length + read > maxChars) return (string.Empty, true);
                builder.Append(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        return (builder.ToString(), false);
    }

    private static void TrySetUnixMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, mode); } catch (Exception) { }
    }
}
