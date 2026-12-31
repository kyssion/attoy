using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Highlights;

public sealed record HighlightRule
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Pattern { get; init; } = string.Empty;
    public bool IsRegex { get; init; }
    public bool CaseSensitive { get; init; }
    public string Color { get; init; } = "yellow";
    public bool Enabled { get; init; } = true;
    public int Priority { get; init; }
}

public readonly record struct HighlightColor(byte R, byte G, byte B)
{
    public static HighlightColor Parse(string? text)
    {
        var value = (text ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "red" => new(0xEF, 0x44, 0x44),
            "yellow" => new(0xEA, 0xB3, 0x08),
            "green" => new(0x22, 0xC5, 0x5E),
            "cyan" => new(0x06, 0xB6, 0xD4),
            "blue" => new(0x3B, 0x82, 0xF6),
            "magenta" => new(0xD9, 0x46, 0xEF),
            "orange" => new(0xF9, 0x73, 0x16),
            "white" => new(0xF8, 0xFA, 0xFC),
            _ => ParseHex(value),
        };
    }

    private static HighlightColor ParseHex(string value)
    {
        if (value.StartsWith('#'))
        {
            var hex = value[1..];
            if (hex.Length == 3)
                hex = string.Concat(hex.Select(ch => $"{ch}{ch}"));
            if (hex.Length == 6 && byte.TryParse(hex[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
                byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
                byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
                return new HighlightColor(r, g, b);
        }
        return new HighlightColor(0xEA, 0xB3, 0x08);
    }

    public static bool IsValidColor(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0) return false;
        var lower = value.ToLowerInvariant();
        if (lower is "red" or "yellow" or "green" or "cyan" or "blue" or "magenta" or "orange" or "white") return true;
        if (!lower.StartsWith('#')) return false;
        var hex = lower[1..];
        return (hex.Length is 3 or 6) && hex.All(Uri.IsHexDigit);
    }
}

public static class HighlightValidator
{
    public const int MaxRules = 64;
    public const int MaxPatternLength = 512;

    public static IReadOnlyList<string> Validate(HighlightRule rule)
    {
        var errors = new List<string>();
        if (rule.Version != HighlightRule.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.highlight.unsupported_version"));
        if (string.IsNullOrWhiteSpace(rule.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (rule.Name.Length > 256 || rule.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (string.IsNullOrWhiteSpace(rule.Pattern)) errors.Add(Localization.TCurrent("i18n.core.common.pattern_required"));
        else if (rule.Pattern.Length > MaxPatternLength) errors.Add(Localization.FormatCurrent("i18n.core.common.pattern_too_long", MaxPatternLength));
        else if (rule.IsRegex)
        {
            try { _ = new Regex(rule.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException ex) { errors.Add(Localization.FormatCurrent("i18n.core.common.invalid_regex_format", ex.Message)); }
        }
        if (!HighlightColor.IsValidColor(rule.Color)) errors.Add(Localization.TCurrent("i18n.core.highlight.color_invalid"));
        return errors;
    }

    public static HighlightRule Normalize(HighlightRule rule) => rule with
    {
        Name = (rule.Name ?? string.Empty).Trim(),
        Pattern = rule.Pattern ?? string.Empty,
        Color = (rule.Color ?? "yellow").Trim().ToLowerInvariant(),
    };

    public static string NewId() => "highlight_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public static class BuiltInHighlightRules
{
    public static IReadOnlyList<HighlightRule> All => [
        Rule("builtin:error", Localization.TCurrent("i18n.core.highlight.builtin_error"), "ERROR|FATAL|CRITICAL|失败|错误", true, true, "red", 100),
        Rule("builtin:warn", Localization.TCurrent("i18n.core.highlight.builtin_warn"), "WARN|WARNING|警告", true, true, "yellow", 90),
        Rule("builtin:info", Localization.TCurrent("i18n.core.highlight.builtin_info"), "INFO|SUCCESS|成功", true, true, "green", 80),
        Rule("builtin:debug", Localization.TCurrent("i18n.core.highlight.builtin_debug"), "DEBUG", true, true, "blue", 70),
        Rule("builtin:trace", Localization.TCurrent("i18n.core.highlight.builtin_trace"), "TRACE", true, true, "magenta", 60),
        Rule("builtin:url", "URL", @"https?://[^\s""<>]+", true, true, "cyan", 50),
        Rule("builtin:ipv4", "IPv4", @"\b(?:\d{1,3}\.){3}\d{1,3}\b", true, true, "cyan", 40),
        Rule("builtin:mac", "MAC", @"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", true, true, "blue", 30),
        Rule("builtin:uuid", "UUID", @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", true, true, "magenta", 20),
        Rule("builtin:datetime", Localization.TCurrent("i18n.core.highlight.builtin_datetime"), @"\b\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:\.\d+)?\b", true, true, "yellow", 10),
    ];

    private static HighlightRule Rule(string id, string name, string pattern, bool regex, bool enabled, string color, int priority) =>
        new() { Id = id, Name = name, Pattern = pattern, IsRegex = regex, Enabled = enabled, Color = color, Priority = priority };
}

public sealed class HighlightValidationException : Exception
{
    public HighlightValidationException(IReadOnlyList<string> errors) : base("invalid highlight rule: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class HighlightCatalog
{
    private readonly IRecordStore _store;
    public HighlightCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(HighlightRule rule) => JsonSerializer.SerializeToUtf8Bytes(rule, AttoyJson.Options);
    public static HighlightRule Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<HighlightRule>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("highlight rule record is empty");

    public IReadOnlyList<HighlightRule> List()
    {
        var result = new List<HighlightRule>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.Highlight || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) =>
        {
            var priority = b.Priority.CompareTo(a.Priority);
            return priority != 0 ? priority : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    public HighlightRule? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Highlight, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.Highlight, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public HighlightRule Add(HighlightRule rule)
    {
        var normalized = HighlightValidator.Normalize(rule);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = HighlightValidator.NewId() };
        Validate(normalized);
        if (List().Count >= HighlightValidator.MaxRules) throw new HighlightValidationException([Localization.FormatCurrent("i18n.core.highlight.max_rules", HighlightValidator.MaxRules)]);
        var existing = _store.GetRecord(RecordKinds.Highlight, normalized.Id);
        if (existing is { Deleted: false }) throw new HighlightValidationException([Localization.TCurrent("i18n.core.highlight.id_exists")]);
        var change = new Change { Writer = "highlight-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Highlight, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Highlight, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public HighlightRule Update(HighlightRule rule, byte[] expected)
    {
        var normalized = HighlightValidator.Normalize(rule);
        Validate(normalized);
        if (string.IsNullOrEmpty(normalized.Id)) throw new HighlightValidationException([Localization.TCurrent("i18n.core.highlight.id_required")]);
        var change = new Change { Writer = "highlight-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Highlight, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Highlight, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.Highlight, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"highlight rule not found: {id}");
        var change = new Change { Writer = "highlight-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.Highlight, id));
        change.Expected[new RecordKey(RecordKinds.Highlight, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void Validate(HighlightRule rule)
    {
        var errors = HighlightValidator.Validate(rule);
        if (errors.Count > 0) throw new HighlightValidationException(errors);
    }
}

public sealed record HighlightImportResult(IReadOnlyList<HighlightRule> Rules, int Skipped, IReadOnlyList<string> Messages);

/// <summary>Import/export custom highlight rules as JSON or legacy pipe-separated text.</summary>
public static class HighlightRuleImportExport
{
    public static string ExportJson(IEnumerable<HighlightRule> rules)
    {
        var array = new JsonArray();
        foreach (var rule in rules)
        {
            array.Add(new JsonObject
            {
                ["name"] = rule.Name,
                ["pattern"] = rule.Pattern,
                ["regex"] = rule.IsRegex,
                ["caseSensitive"] = rule.CaseSensitive,
                ["color"] = rule.Color,
                ["enabled"] = rule.Enabled,
                ["priority"] = rule.Priority,
            });
        }
        return array.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public static HighlightImportResult Parse(string text)
    {
        var messages = new List<string>();
        var rules = new List<HighlightRule>();
        var skipped = 0;
        var trimmed = text.Trim();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var array = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement
                    : doc.RootElement.TryGetProperty("rules", out var nested) ? nested : default;
                if (array.ValueKind != JsonValueKind.Array)
                {
                    return new HighlightImportResult([], 1, [Localization.TCurrent("i18n.core.highlight.import_missing_array")]);
                }
                var index = 0;
                foreach (var item in array.EnumerateArray())
                {
                    index++;
                    if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                    var name = GetString(item, "name");
                    var pattern = GetString(item, "pattern");
                    var color = GetString(item, "color");
                    if (color.Length == 0) color = "yellow";
                    var regex = GetBool(item, "regex") ?? GetBool(item, "isRegex") ?? false;
                    var caseSensitive = GetBool(item, "caseSensitive") ?? false;
                    var enabled = GetBool(item, "enabled") ?? true;
                    var priority = item.TryGetProperty("priority", out var p) && p.TryGetInt32(out var pv) ? pv : 0;
                    if (name.Length == 0) name = pattern.Length <= 40 ? pattern : pattern[..40];
                    var rule = HighlightValidator.Normalize(new HighlightRule { Name = name, Pattern = pattern, IsRegex = regex, CaseSensitive = caseSensitive, Color = color, Enabled = enabled, Priority = priority });
                    var errors = HighlightValidator.Validate(rule);
                    if (errors.Count > 0) { skipped++; messages.Add(Localization.FormatCurrent("i18n.core.common.item_index_errors", index, string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors))); continue; }
                    rules.Add(rule);
                }
                return new HighlightImportResult(rules, skipped, messages);
            }
            catch (JsonException ex)
            {
                return new HighlightImportResult([], 1, [Localization.FormatCurrent("i18n.core.common.json_parse_failed_format", ex.Message)]);
            }
        }
        var lineIndex = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            lineIndex++;
            var parts = line.Split('|');
            var pattern = parts.Length > 0 ? parts[0] : string.Empty;
            var color = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].Trim() : "yellow";
            var regex = parts.Length > 2 && (parts[2].Equals("regex", StringComparison.OrdinalIgnoreCase) || parts[2].Equals("re", StringComparison.OrdinalIgnoreCase));
            var rule = HighlightValidator.Normalize(new HighlightRule { Name = pattern.Length <= 40 ? pattern : pattern[..40], Pattern = pattern, Color = color, IsRegex = regex });
            var errors = HighlightValidator.Validate(rule);
            if (errors.Count > 0) { skipped++; messages.Add(Localization.FormatCurrent("i18n.core.highlight.import_line_errors", lineIndex, string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors))); continue; }
            rules.Add(rule);
        }
        return new HighlightImportResult(rules, skipped, messages);
    }

    private static string GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool? GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
