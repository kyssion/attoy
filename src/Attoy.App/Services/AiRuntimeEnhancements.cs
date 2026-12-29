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
            var clean = Path.GetFileName(name ?? string.Empty).Trim();
            if (clean.Length == 0 || clean is "." or ".." || clean.Length > 255 || clean.Any(char.IsControl) ||
                clean.IndexOfAny(['/', '\\']) >= 0)
                throw new ArgumentException("上传文件名无效：" + name);
            try { FileNameValidator.Validate(clean, "上传文件名"); }
            catch (ArgumentException ex) { throw new ArgumentException(ex.Message); }
            if (size <= 0 || size > MaxFileBytes) throw new ArgumentException($"附件「{clean}」超过 8 MiB 上限。");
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
            throw new ArgumentException("远程目录无效。", nameof(remoteDirectory));
        if (plan.Count > MaxFiles) throw new ArgumentException("一次最多上传 4 个附件。");
        var directory = backend.Normalize(remoteDirectory);
        if (!await backend.ExistsAsync(directory, cancellationToken))
            await backend.CreateDirectoryAsync(directory, cancellationToken);
        var uploaded = new List<string>();
        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!localPathsByTempId.TryGetValue(item.TempId, out var localPath) || !File.Exists(localPath))
                throw new FileNotFoundException("待上传附件不存在。", item.Name);
            var size = new FileInfo(localPath).Length;
            if (size > MaxFileBytes) throw new IOException($"附件「{item.Name}」超过 8 MiB 上限。");
            var target = backend.Combine(directory, item.RemoteName);
            if (!allowOverwrite && await backend.ExistsAsync(target, cancellationToken))
                throw new IOException($"远程文件已存在：{item.RemoteName}（未允许覆盖）。");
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
