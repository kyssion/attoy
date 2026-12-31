using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Records;

namespace Attoy.App.Services;

public static class AiNoteContextProvider
{
    private static readonly Regex MentionRegex = new("""@(?:note:|\[note:)(?:"([^"]+)"|([^\s@\]]+))\]?""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<(string Title, string Content)> FindReferencedNotes(IRecordStore? store, string? input, int maxNotes = 8)
    {
        if (store is null || string.IsNullOrWhiteSpace(input)) return [];
        var wanted = new List<string>();
        foreach (Match match in MentionRegex.Matches(input))
        {
            var title = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Trim();
            if (title.Length is > 0 and <= 200 && !wanted.Contains(title, StringComparer.OrdinalIgnoreCase)) wanted.Add(title);
            if (wanted.Count >= maxNotes) break;
        }
        if (wanted.Count == 0) return [];
        var notes = new List<(string Title, string Content)>();
        foreach (var record in store.Load().Records.Where(r => !r.Deleted && r.Kind == RecordKinds.Note && r.Payload is not null))
        {
            try
            {
                using var doc = JsonDocument.Parse(record.Payload!);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty
                    : root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
                var content = root.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty
                    : root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? string.Empty
                    : root.TryGetProperty("text", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty : string.Empty;
                if (title.Length == 0 || !wanted.Any(w => string.Equals(w, title, StringComparison.OrdinalIgnoreCase))) continue;
                notes.Add((title, AiContextSanitizer.BuildTerminalContext(content, 4000)));
                if (notes.Count >= maxNotes) break;
            }
            catch (JsonException) { }
        }
        return notes;
    }

    public static IReadOnlyList<string> ListNoteTitles(IRecordStore? store, int maxTitles = 32)
    {
        if (store is null) return [];
        var titles = new List<string>();
        try
        {
            foreach (var record in store.Load().Records.Where(r => !r.Deleted && r.Kind == RecordKinds.Note && r.Payload is not null))
            {
                try
                {
                    using var doc = JsonDocument.Parse(record.Payload!);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    var title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty
                        : root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
                    title = title.Trim();
                    if (title.Length is > 0 and <= 200 && !titles.Contains(title, StringComparer.OrdinalIgnoreCase))
                        titles.Add(title);
                    if (titles.Count >= maxTitles) break;
                }
                catch (JsonException) { }
            }
        }
        catch (Exception) { }
        return titles;
    }

    public static string BuildContext(IRecordStore? store, string? input, int maxNotes = 8)
    {
        var notes = FindReferencedNotes(store, input, maxNotes);
        if (notes.Count == 0) return string.Empty;
        var builder = new StringBuilder();
        foreach (var (title, content) in notes)
        {
            var safeTitle = AiContextSanitizer.Sanitize(title).Replace("`", "'").Replace("\r", " ").Replace("\n", " ");
            builder.Append("\n\nReferenced local note («").Append(safeTitle).Append("»):\n```\n").Append(content).Append("\n```");
        }
        return builder.ToString();
    }
}

public sealed record AiUploadCandidate(string TempId, string Name, long SizeBytes, string RemoteName);

/// <summary>Stages attachments for confirmed SSH-host upload; the model only ever sees name/size/temp id.</summary>
public sealed class AiHostUploadService
{
    public const int MaxFiles = 4;
    public const long MaxFileBytes = 8 * 1024 * 1024;
    public const string TempPrefix = "attoy-upload-";

    public IReadOnlyList<AiUploadCandidate> Plan(IEnumerable<(string Name, long Size)> files)
    {
        var result = new List<AiUploadCandidate>();
        foreach (var (name, size) in files)
        {
            if (result.Count >= MaxFiles) break;
            var rawName = name ?? string.Empty;
            if (rawName.IndexOfAny(['/', '\\']) >= 0)
                throw new ArgumentException(Localization.FormatCurrent("i18n.service.ai_upload.invalid_name", name));
            var clean = rawName.Trim();
            if (clean.Length == 0 || clean is "." or ".." || clean.Length > 255 || clean.Any(char.IsControl))
                throw new ArgumentException(Localization.FormatCurrent("i18n.service.ai_upload.invalid_name", name));
            try { FileNameValidator.Validate(clean, Localization.TCurrent("i18n.service.ai_upload.file_name_label")); }
            catch (ArgumentException ex) { throw new ArgumentException(ex.Message); }
            if (size <= 0 || size > MaxFileBytes) throw new ArgumentException(Localization.FormatCurrent("i18n.service.ai_upload.attachment_too_large", clean));
            result.Add(new AiUploadCandidate(TempPrefix + Guid.NewGuid().ToString("N")[..12], clean, size, clean));
        }
        return result;
    }

    public async Task<IReadOnlyList<string>> UploadAsync(
        IReadOnlyList<AiUploadCandidate> plan,
        IReadOnlyDictionary<string, string> localPathsByTempId,
        IFileBackend backend,
        string remoteDirectory,
        bool allowOverwrite,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(localPathsByTempId);
        ArgumentNullException.ThrowIfNull(backend);
        if (string.IsNullOrWhiteSpace(remoteDirectory) || remoteDirectory.Any(char.IsControl))
            throw new ArgumentException(Localization.TCurrent("i18n.service.ai_upload.remote_directory_invalid"), nameof(remoteDirectory));
        if (plan.Count > MaxFiles) throw new ArgumentException(Localization.FormatCurrent("i18n.service.ai_upload.too_many_files", MaxFiles));
        var directory = backend.Normalize(remoteDirectory);
        if (!await backend.ExistsAsync(directory, cancellationToken))
            await backend.CreateDirectoryAsync(directory, cancellationToken);
        var uploaded = new List<string>();
        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!localPathsByTempId.TryGetValue(item.TempId, out var localPath) || !File.Exists(localPath))
                throw new FileNotFoundException(Localization.TCurrent("i18n.service.ai_upload.attachment_missing"), item.Name);
            var size = new FileInfo(localPath).Length;
            if (size > MaxFileBytes) throw new IOException(Localization.FormatCurrent("i18n.service.ai_upload.attachment_too_large", item.Name));
            var target = backend.Combine(directory, item.RemoteName);
            if (!allowOverwrite && await backend.ExistsAsync(target, cancellationToken))
                throw new IOException(Localization.FormatCurrent("i18n.service.ai_upload.remote_exists", item.RemoteName));
            await backend.UploadAtomicAsync(localPath, target, null, cancellationToken);
            uploaded.Add(item.RemoteName);
        }
        return uploaded;
    }
}

/// <summary>Static CLI model hints plus tolerant response parsing for adapter model refresh.</summary>
public static class AiCliModelCatalog
{
    private static readonly Dictionary<string, IReadOnlyList<string>> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-code"] = ["default", "sonnet", "opus", "haiku"],
        ["codex"] = ["default", "gpt-5", "gpt-5-codex", "o3"],
        ["opencode"] = ["default", "anthropic/claude-sonnet", "openai/gpt-5", "google/gemini"],
        ["pi"] = ["default", "claude-sonnet", "gpt-5", "gemini"],
        ["qoder"] = ["default", "auto", "qwen-coder", "claude-sonnet"],
        ["codebuddy"] = ["default", "claude-sonnet", "gpt-5"],
        ["antigravity"] = ["default", "gemini-pro", "gemini-flash"],
    };

    public static IReadOnlyList<string> KnownModels(string adapterId) =>
        Known.TryGetValue(adapterId ?? string.Empty, out var models) ? models : ["default"];

    public static IReadOnlyList<string> ParseModelOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];
        var text = output.Trim();
        var result = new List<string>();
        if (text.StartsWith('[') || text.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var value = item.ValueKind == JsonValueKind.String ? item.GetString()
                            : item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()
                            : null;
                        Add(value);
                    }
                    return result;
                }
            }
            catch (JsonException) { }
        }
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var trimmed = line.Trim().TrimStart('*', '-', '•').Trim();
            var colon = trimmed.IndexOf(':');
            if (colon > 0 && trimmed.Length > 64) trimmed = trimmed[..colon].Trim();
            if (trimmed.Length is > 0 and <= 128 && !trimmed.Any(char.IsControl)) Add(trimmed);
        }
        return result;

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var clean = value.Trim();
            if (clean.Length > 128 || clean.Any(char.IsControl) || result.Contains(clean, StringComparer.OrdinalIgnoreCase)) return;
            result.Add(clean);
        }
    }

    public static IReadOnlyList<string> MergeWithKnown(string adapterId, IEnumerable<string>? discovered, int max = 64)
    {
        var list = new List<string> { "default" };
        foreach (var model in (discovered ?? []).Concat(KnownModels(adapterId)))
            if (!string.IsNullOrWhiteSpace(model) && !list.Contains(model, StringComparer.OrdinalIgnoreCase) && list.Count < max) list.Add(model.Trim());
        return list;
    }
}

public sealed record AiCliModelDiscoveryResult(IReadOnlyList<string> Models, bool FromCli, string Message);

public sealed record AiCliProcessRequest(
    string Executable,
    IReadOnlyList<string> Arguments,
    string? StandardInput,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

public delegate Task<(int ExitCode, string Stdout)> AiCliProcessRunner(AiCliProcessRequest request, CancellationToken cancellationToken);

/// <summary>Discovers each supported CLI's own model catalog in an isolated temporary directory with bounded time and no secret logging.</summary>
public static class AiCliModelService
{
    public const int MaxModels = 2000;
    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

    public static async Task<AiCliModelDiscoveryResult> DiscoverAsync(
        string adapterId, string executablePath, TimeSpan? timeout = null, CancellationToken cancellationToken = default,
        AiCliProcessRunner? runner = null)
    {
        var adapter = (adapterId ?? string.Empty).Trim().ToLowerInvariant();
        var fallback = AiCliModelCatalog.KnownModels(adapter);
        if (string.IsNullOrWhiteSpace(executablePath))
            return new AiCliModelDiscoveryResult(fallback, false, Localization.TCurrent("i18n.service.ai_cli_models.executable_missing"));
        var workDir = Path.Combine(Path.GetTempPath(), "attoy-ai-models-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            var request = BuildRequest(adapter, executablePath, workDir);
            if (request is null)
                return new AiCliModelDiscoveryResult(fallback, false, Localization.TCurrent("i18n.service.ai_cli_models.adapter_unsupported"));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout is { } limit && limit > TimeSpan.Zero ? limit : TimeSpan.FromSeconds(8));
            int exitCode;
            string stdout;
            try
            {
                (exitCode, stdout) = runner is not null
                    ? await runner(request, cts.Token)
                    : await RunProcessAsync(request, cts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new AiCliModelDiscoveryResult(fallback, false, Localization.TCurrent("i18n.service.ai_cli_models.discovery_timeout"));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                return new AiCliModelDiscoveryResult(fallback, false, Localization.FormatCurrent("i18n.service.ai_cli_models.discovery_failed", ex.GetType().Name));
            }
            if (exitCode != 0)
                return new AiCliModelDiscoveryResult(fallback, false, Localization.FormatCurrent("i18n.service.ai_cli_models.exit_nonzero", exitCode));
            var parsed = Parse(adapter, stdout);
            if (parsed.Count == 0)
                return new AiCliModelDiscoveryResult(fallback, false, Localization.TCurrent("i18n.service.ai_cli_models.unrecognized"));
            var models = new List<string> { "default" };
            foreach (var model in parsed)
            {
                var clean = model.Trim();
                if (clean.Length is 0 or > 200 || clean.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) continue;
                if (clean.Equals("default", StringComparison.OrdinalIgnoreCase)) continue;
                if (models.Contains(clean, StringComparer.OrdinalIgnoreCase)) continue;
                models.Add(clean);
                if (models.Count >= MaxModels) break;
            }
            if (models.Count <= 1)
                return new AiCliModelDiscoveryResult(fallback, false, Localization.TCurrent("i18n.service.ai_cli_models.no_models"));
            return new AiCliModelDiscoveryResult(models, true, Localization.FormatCurrent("i18n.service.ai_cli_models.discovered", models.Count - 1));
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch (Exception) { }
        }
    }

    private static AiCliProcessRequest? BuildRequest(string adapter, string executable, string workDir)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        switch (adapter)
        {
            case "opencode":
                return new AiCliProcessRequest(executable, ["models"], null, workDir, env);
            case "qoder":
                env["NO_BROWSER"] = "1";
                env["NO_COLOR"] = "1";
                return new AiCliProcessRequest(executable, ["--list-models"], null, workDir, env);
            case "antigravity":
                return new AiCliProcessRequest(executable,
                    [$"--gemini_dir={workDir}", "--no-server", "--output-format", "json", "models"], null, workDir, env);
            case "claude-code":
            case "codebuddy":
            {
                var settingsPath = Path.Combine(workDir, "settings.json");
                var mcpPath = Path.Combine(workDir, "mcp.json");
                File.WriteAllText(settingsPath, "{\"disableAllHooks\":true,\"enabledPlugins\":{}}");
                File.WriteAllText(mcpPath, "{\"mcpServers\":{}}");
                var args = new List<string>
                {
                    "--print", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json",
                    "--no-session-persistence", "--permission-mode", "dontAsk",
                    "--setting-sources", "user", "--settings", settingsPath,
                    "--strict-mcp-config", "--mcp-config", mcpPath, "--tools", "",
                };
                if (adapter == "claude-code")
                {
                    args.Insert(5, "--disable-slash-commands");
                    env["ENABLE_TOOL_SEARCH"] = "false";
                    env["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
                }
                env["DISABLE_AUTOUPDATER"] = "1";
                env["DISABLE_TELEMETRY"] = "1";
                var stdin = "{\"type\":\"control_request\",\"request_id\":\"attoy-models\",\"request\":{\"subtype\":\"initialize\"}}\n";
                return new AiCliProcessRequest(executable, args, stdin, workDir, env);
            }
            case "pi":
            {
                var agentDir = Path.Combine(workDir, "pi-agent");
                Directory.CreateDirectory(agentDir);
                env["PI_CODING_AGENT_DIR"] = agentDir;
                env["PI_SKIP_VERSION_CHECK"] = "1";
                env["PI_TELEMETRY"] = "0";
                env["PI_OFFLINE"] = "1";
                var args = new[] { "--mode", "rpc", "--no-extensions", "--no-builtin-tools", "--no-skills", "--no-prompt-templates", "--no-context-files", "--no-approve", "--no-session" };
                return new AiCliProcessRequest(executable, args,
                    "{\"id\":\"attoy-models\",\"type\":\"get_available_models\"}\n", workDir, env);
            }
            case "codex":
            {
                var stdin = string.Concat(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"attoy\",\"version\":\"1\"}}}\n",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"initialized\"}\n",
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"model/list\",\"params\":{}}\n");
                return new AiCliProcessRequest(executable, ["app-server"], stdin, workDir, env);
            }
            default:
                return null;
        }
    }

    public static IReadOnlyList<string> Parse(string adapter, string output)
    {
        var clean = AnsiRegex.Replace(output ?? string.Empty, string.Empty);
        return adapter switch
        {
            "opencode" => ParsePlain(clean),
            "qoder" => ParseQoder(clean),
            "antigravity" => ParseAntigravity(clean),
            "claude-code" => ParseControlResponse(clean, "value"),
            "codebuddy" => ParseControlResponse(clean, "id"),
            "pi" => ParsePi(clean),
            "codex" => ParseCodex(clean),
            _ => [],
        };
    }

    private static IReadOnlyList<string> ParsePlain(string output)
    {
        var result = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim().TrimStart('*', '-', '•').Trim();
            if (line.Length == 0 || line.StartsWith("Tip:", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Available models", StringComparison.OrdinalIgnoreCase) || line.Equals("MODEL", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Fetching", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Contains(' ') && line.Contains(" - ", StringComparison.Ordinal))
                line = line[..line.IndexOf(" - ", StringComparison.Ordinal)].Trim();
            if (line.Equals("auto", StringComparison.OrdinalIgnoreCase)) line = "default";
            if (line.Length is > 0 and <= 200 && !line.Any(char.IsWhiteSpace) && !line.Any(char.IsControl) && !result.Contains(line, StringComparer.OrdinalIgnoreCase))
                result.Add(line);
        }
        return result;
    }

    private static IReadOnlyList<string> ParseQoder(string output)
    {
        var trimmed = output.Trim();
        var result = new List<string>();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String) Add(item.GetString());
                        else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) Add(id.GetString());
                    }
                    return result;
                }
            }
            catch (JsonException) { }
        }
        var lines = trimmed.Replace("\r\n", "\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !string.Equals(lines[0], "MODEL", StringComparison.Ordinal)) return [];
        foreach (var line in lines.Skip(1))
        {
            var name = line;
            var open = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (open >= 0 && name.EndsWith(')'))
            {
                name = name[(open + 2)..^1];
                if (name.EndsWith('…')) return [];
            }
            Add(name);
        }
        return result;

        void Add(string? value)
        {
            var clean = (value ?? string.Empty).Trim();
            if (clean.Length is > 0 and <= 200 && !clean.Any(char.IsWhiteSpace) && !clean.Any(char.IsControl)) result.Add(clean);
        }
    }

    private static IReadOnlyList<string> ParseAntigravity(string output)
    {
        var result = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.Object &&
                    command.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                {
                    foreach (var model in models.EnumerateArray())
                        if (model.ValueKind == JsonValueKind.Object && model.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                            Add(id.GetString());
                }
            }
            catch (JsonException) { }
        }
        return result;

        void Add(string? id)
        {
            var clean = (id ?? string.Empty).Trim();
            if (clean.Length is > 0 and <= 200 && !clean.Any(char.IsWhiteSpace) && !clean.Any(char.IsControl) && !result.Contains(clean, StringComparer.OrdinalIgnoreCase))
                result.Add(clean);
        }
    }

    private static IReadOnlyList<string> ParseControlResponse(string output, string idProperty)
    {
        var result = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "control_response") continue;
                if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object) continue;
                if (!response.TryGetProperty("request_id", out var rid) || rid.GetString() != "attoy-models") continue;
                if (!response.TryGetProperty("subtype", out var subtype) || subtype.GetString() != "success") continue;
                if (!response.TryGetProperty("response", out var inner) || inner.ValueKind != JsonValueKind.Object) continue;
                if (!inner.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) continue;
                foreach (var model in models.EnumerateArray())
                {
                    if (model.ValueKind != JsonValueKind.Object) continue;
                    var value = model.TryGetProperty(idProperty, out var field) && field.ValueKind == JsonValueKind.String
                        ? field.GetString()
                        : model.TryGetProperty("id", out var fallback) && fallback.ValueKind == JsonValueKind.String ? fallback.GetString() : null;
                    Add(value);
                }
                if (result.Count > 0) return result;
            }
            catch (JsonException) { }
        }
        return result;

        void Add(string? value)
        {
            var clean = (value ?? string.Empty).Trim();
            if (clean.Length is > 0 and <= 200 && !clean.Any(char.IsWhiteSpace) && !clean.Any(char.IsControl) && !result.Contains(clean, StringComparer.OrdinalIgnoreCase))
                result.Add(clean);
        }
    }

    private static IReadOnlyList<string> ParsePi(string output)
    {
        var result = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "response") continue;
                if (!root.TryGetProperty("id", out var id) || id.GetString() != "attoy-models") continue;
                if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True) continue;
                if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) continue;
                if (!data.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) continue;
                foreach (var model in models.EnumerateArray())
                {
                    if (model.ValueKind != JsonValueKind.Object) continue;
                    var provider = model.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : string.Empty;
                    var mid = model.TryGetProperty("id", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;
                    if (mid.Length == 0) continue;
                    var full = provider.Length > 0 ? provider + "/" + mid : mid;
                    if (!result.Contains(full, StringComparer.OrdinalIgnoreCase)) result.Add(full);
                }
                return result;
            }
            catch (JsonException) { }
        }
        return result;
    }

    private static IReadOnlyList<string> ParseCodex(string output)
    {
        var result = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("result", out var resultElement) || resultElement.ValueKind != JsonValueKind.Object) continue;
                if (!resultElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
                    var model = item.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()
                        : item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
                    if (string.IsNullOrWhiteSpace(model)) continue;
                    if (model.Length <= 200 && !model.Any(char.IsWhiteSpace) && !result.Contains(model, StringComparer.OrdinalIgnoreCase))
                        result.Add(model);
                }
            }
            catch (JsonException) { }
        }
        return result;
    }

    private static async Task<(int ExitCode, string Stdout)> RunProcessAsync(AiCliProcessRequest request, CancellationToken token)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(request.Executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = request.StandardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = request.WorkingDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in request.Arguments) psi.ArgumentList.Add(arg);
        foreach (var (key, value) in request.Environment) psi.Environment[key] = value;
        using var process = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException(Localization.TCurrent("i18n.service.ai_cli_models.start_process_failed"));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        var stderrTask = process.StandardError.ReadToEndAsync(token);
        if (request.StandardInput is not null)
        {
            try
            {
                await process.StandardInput.WriteAsync(request.StandardInput.AsMemory(), token);
                await process.StandardInput.FlushAsync(token);
                process.StandardInput.Close();
            }
            catch (IOException) { }
        }
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { }
        });
        await process.WaitForExitAsync(token);
        var stdout = await stdoutTask;
        _ = await stderrTask;
        return (process.ExitCode, stdout.Length > 2 * 1024 * 1024 ? stdout[..(2 * 1024 * 1024)] : stdout);
    }
}
