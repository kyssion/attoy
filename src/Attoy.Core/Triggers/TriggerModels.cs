using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Triggers;

public enum TriggerActionKind
{
    SendText,
    Notify,
    Alert,
    RingBell,
    SetTitle,
    RunCommand,
    HighlightText,
    HighlightLine,
    Hyperlink,
    InjectData,
    ReportDirectory,
    StopProcessing,
}

public sealed record TriggerAction
{
    public TriggerActionKind Kind { get; init; } = TriggerActionKind.Notify;
    public string Text { get; init; } = string.Empty;
    public bool AppendEnter { get; init; }
    public int DelayMs { get; init; }
    public bool VaultParameter { get; init; }
}

public sealed record TriggerRule
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Pattern { get; init; } = string.Empty;
    public bool IsRegex { get; init; }
    public bool CaseSensitive { get; init; }
    public bool Instant { get; init; }
    public bool Enabled { get; init; } = true;
    public bool OncePerSession { get; init; }
    public int CooldownSeconds { get; init; }
    public string HostId { get; init; } = string.Empty;
    public string HostGroup { get; init; } = string.Empty;
    public IReadOnlyList<TriggerAction> Actions { get; init; } = [];
}

public sealed record TriggerFiring(TriggerRule Rule, TriggerAction Action, string Text);

public static class TriggerValidator
{
    public const int MaxRules = 32;
    public const int MaxPatternLength = 512;
    public const int MaxActions = 8;

    public static IReadOnlyList<string> Validate(TriggerRule rule)
    {
        var errors = new List<string>();
        if (rule.Version != TriggerRule.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.trigger.unsupported_version"));
        if (string.IsNullOrWhiteSpace(rule.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (rule.Name.Length > 256 || rule.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (string.IsNullOrWhiteSpace(rule.Pattern)) errors.Add(Localization.TCurrent("i18n.core.common.pattern_required"));
        else if (rule.Pattern.Length > MaxPatternLength) errors.Add(Localization.FormatCurrent("i18n.core.common.pattern_too_long", MaxPatternLength));
        else if (rule.IsRegex)
        {
            try { _ = new Regex(rule.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException ex) { errors.Add(Localization.FormatCurrent("i18n.core.common.invalid_regex_format", ex.Message)); }
        }
        if (rule.CooldownSeconds is < 0 or > 3600) errors.Add(Localization.TCurrent("i18n.core.trigger.cooldown_range"));
        if (rule.Actions.Count is < 1 or > MaxActions) errors.Add(Localization.FormatCurrent("i18n.core.trigger.actions_count_range", MaxActions));
        foreach (var action in rule.Actions)
        {
            if (action.Text.Length > 4000) errors.Add(Localization.TCurrent("i18n.core.trigger.action_text_too_long"));
            if (action.DelayMs is < 0 or > 60000) errors.Add(Localization.TCurrent("i18n.core.trigger.delay_range"));
            if (action.Kind is TriggerActionKind.SendText or TriggerActionKind.Notify or TriggerActionKind.Alert or TriggerActionKind.SetTitle
                or TriggerActionKind.RunCommand or TriggerActionKind.HighlightText or TriggerActionKind.HighlightLine
                or TriggerActionKind.Hyperlink or TriggerActionKind.InjectData &&
                string.IsNullOrEmpty(action.Text))
                errors.Add(Localization.FormatCurrent("i18n.core.trigger.action_text_required", ActionLabel(action.Kind)));
            if (action.VaultParameter && action.Kind is not (TriggerActionKind.SendText or TriggerActionKind.RunCommand or TriggerActionKind.InjectData))
                errors.Add(Localization.TCurrent("i18n.core.trigger.vault_parameter_unsupported"));
        }
        return errors;
    }

    public static TriggerRule Normalize(TriggerRule rule) => rule with
    {
        Name = (rule.Name ?? string.Empty).Trim(),
        Pattern = rule.Pattern ?? string.Empty,
        HostId = (rule.HostId ?? string.Empty).Trim(),
        HostGroup = (rule.HostGroup ?? string.Empty).Trim(),
        Actions = rule.Actions.Select(a => a with { Text = a.Text ?? string.Empty, DelayMs = Math.Clamp(a.DelayMs, 0, 60000) }).ToList(),
    };

    public static string NewId() => "trigger_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    public static string ActionLabel(TriggerActionKind kind) => kind switch
    {
        TriggerActionKind.SendText => Localization.TCurrent("i18n.core.trigger.action_send_text"),
        TriggerActionKind.Notify => Localization.TCurrent("i18n.core.trigger.action_notify"),
        TriggerActionKind.Alert => Localization.TCurrent("i18n.core.trigger.action_alert"),
        TriggerActionKind.RingBell => Localization.TCurrent("i18n.core.trigger.action_ring_bell"),
        TriggerActionKind.SetTitle => Localization.TCurrent("i18n.core.trigger.action_set_title"),
        TriggerActionKind.RunCommand => Localization.TCurrent("i18n.core.trigger.action_run_command"),
        TriggerActionKind.HighlightText => Localization.TCurrent("i18n.core.trigger.action_highlight_text"),
        TriggerActionKind.HighlightLine => Localization.TCurrent("i18n.core.trigger.action_highlight_line"),
        TriggerActionKind.Hyperlink => Localization.TCurrent("i18n.core.trigger.action_hyperlink"),
        TriggerActionKind.InjectData => Localization.TCurrent("i18n.core.trigger.action_inject_data"),
        TriggerActionKind.ReportDirectory => Localization.TCurrent("i18n.core.trigger.action_report_directory"),
        TriggerActionKind.StopProcessing => Localization.TCurrent("i18n.core.trigger.action_stop_processing"),
        _ => kind.ToString(),
    };
}

public sealed class TriggerValidationException : Exception
{
    public TriggerValidationException(IReadOnlyList<string> errors) : base("invalid trigger: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class TriggerCatalog
{
    private readonly IRecordStore _store;
    public TriggerCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(TriggerRule rule) => JsonSerializer.SerializeToUtf8Bytes(rule, AttoyJson.Options);
    public static TriggerRule Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<TriggerRule>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("trigger record is empty");

    public IReadOnlyList<TriggerRule> List()
    {
        var result = new List<TriggerRule>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.Trigger || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public TriggerRule? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Trigger, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.Trigger, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public TriggerRule Add(TriggerRule rule)
    {
        var normalized = TriggerValidator.Normalize(rule);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = TriggerValidator.NewId() };
        Validate(normalized);
        if (List().Count >= TriggerValidator.MaxRules) throw new TriggerValidationException([Localization.FormatCurrent("i18n.core.trigger.max_rules", TriggerValidator.MaxRules)]);
        var existing = _store.GetRecord(RecordKinds.Trigger, normalized.Id);
        if (existing is { Deleted: false }) throw new TriggerValidationException([Localization.TCurrent("i18n.core.trigger.id_exists")]);
        var change = new Change { Writer = "trigger-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Trigger, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Trigger, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public TriggerRule Update(TriggerRule rule, byte[] expected)
    {
        var normalized = TriggerValidator.Normalize(rule);
        Validate(normalized);
        if (string.IsNullOrEmpty(normalized.Id)) throw new TriggerValidationException([Localization.TCurrent("i18n.core.trigger.id_required")]);
        var change = new Change { Writer = "trigger-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Trigger, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Trigger, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.Trigger, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"trigger not found: {id}");
        var change = new Change { Writer = "trigger-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.Trigger, id));
        change.Expected[new RecordKey(RecordKinds.Trigger, id)] = expectedPayload(record);
        _store.Commit(change);
        static byte[] expectedPayload(Record r) => r.Payload!;
    }

    private static void Validate(TriggerRule rule)
    {
        var errors = TriggerValidator.Validate(rule);
        if (errors.Count > 0) throw new TriggerValidationException(errors);
    }
}

/// <summary>Output trigger matcher with per-session once/cooldown state and capture-group expansion.</summary>
public sealed class TriggerEngine
{
    private sealed class RuleState
    {
        public HashSet<string> FiredOnce { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTimeOffset> LastFired { get; } = new(StringComparer.Ordinal);
    }

    private sealed record Compiled(TriggerRule Rule, Regex? Regex);
    private readonly List<Compiled> _rules;
    private readonly Dictionary<string, RuleState> _stateBySession = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public TriggerEngine(IEnumerable<TriggerRule> rules)
    {
        _rules = [];
        foreach (var rule in rules.Where(r => r.Enabled))
        {
            Regex? regex = null;
            if (rule.IsRegex)
            {
                try
                {
                    var options = RegexOptions.CultureInvariant | (rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                    regex = new Regex(rule.Pattern, options, TimeSpan.FromMilliseconds(50));
                }
                catch (ArgumentException) { continue; }
            }
            _rules.Add(new Compiled(rule, regex));
        }
    }

    public static TriggerEngine Empty { get; } = new([]);
    public bool HasRules => _rules.Count > 0;

    public IReadOnlyList<TriggerFiring> Process(string sessionKey, string text, DateTimeOffset? now = null,
        string? hostId = null, string? hostGroup = null, bool? instantOnly = null)
    {
        if (_rules.Count == 0 || string.IsNullOrEmpty(text)) return [];
        var current = now ?? DateTimeOffset.UtcNow;
        var result = new List<TriggerFiring>();
        lock (_sync)
        {
            if (!_stateBySession.TryGetValue(sessionKey, out var state))
                _stateBySession[sessionKey] = state = new RuleState();
            foreach (var compiled in _rules)
            {
                var rule = compiled.Rule;
                if (instantOnly is { } onlyInstant && rule.Instant != onlyInstant) continue;
                if (!string.IsNullOrWhiteSpace(rule.HostId) && !string.Equals(rule.HostId, hostId, StringComparison.Ordinal)) continue;
                if (!string.IsNullOrWhiteSpace(rule.HostGroup) && !string.Equals(rule.HostGroup, hostGroup, StringComparison.Ordinal)) continue;
                var matches = new List<(string Full, string[] Groups)>();
                if (compiled.Regex is not null)
                {
                    try
                    {
                        foreach (Match match in compiled.Regex.Matches(text))
                        {
                            if (!match.Success) continue;
                            var groups = new string[match.Groups.Count];
                            for (var i = 0; i < groups.Length; i++) groups[i] = match.Groups[i].Value;
                            matches.Add((match.Value, groups));
                        }
                    }
                    catch (RegexMatchTimeoutException) { }
                }
                else
                {
                    var comparison = rule.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                    var start = 0;
                    while (start <= text.Length - rule.Pattern.Length)
                    {
                        var index = text.IndexOf(rule.Pattern, start, comparison);
                        if (index < 0) break;
                        matches.Add((text.Substring(index, rule.Pattern.Length), [rule.Pattern]));
                        start = index + Math.Max(1, rule.Pattern.Length);
                    }
                }
                if (matches.Count == 0) continue;
                // Instant matching is approximated per received chunk; non-instant rules also evaluate the chunk once.
                foreach (var match in matches)
                {
                    if (rule.OncePerSession && state.FiredOnce.Contains(rule.Id)) continue;
                    if (rule.CooldownSeconds > 0 && state.LastFired.TryGetValue(rule.Id, out var last) &&
                        (current - last).TotalSeconds < rule.CooldownSeconds) continue;
                    state.LastFired[rule.Id] = current;
                    if (rule.OncePerSession) state.FiredOnce.Add(rule.Id);
                    foreach (var action in rule.Actions)
                    {
                        result.Add(new TriggerFiring(rule, action, Expand(action.Text, match.Groups)));
                        if (action.Kind == TriggerActionKind.StopProcessing) return result;
                    }
                    break;
                }
            }
        }
        return result;
    }

    public static string Expand(string template, IReadOnlyList<string> groups)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;
        var result = template;
        for (var i = groups.Count - 1; i >= 0; i--)
            result = result.Replace("\\" + i, groups[i]);
        return result
            .Replace("\\a", "\a").Replace("\\b", "\b").Replace("\\e", "\u001b")
            .Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\t", "\t").Replace("\\\\", "\\");
    }
}

/// <summary>Import/export triggers in a compact JSON format (iTerm2-inspired fields tolerated).</summary>
public static class TriggerImportExport
{
    public static string ExportJson(IEnumerable<TriggerRule> rules)
    {
        var array = new JsonArray();
        foreach (var rule in rules)
        {
            var actions = new JsonArray();
            foreach (var action in rule.Actions)
                actions.Add(new JsonObject { ["kind"] = action.Kind.ToString(), ["text"] = action.Text, ["appendEnter"] = action.AppendEnter, ["delayMs"] = action.DelayMs, ["vaultParameter"] = action.VaultParameter });
            array.Add(new JsonObject
            {
                ["name"] = rule.Name,
                ["pattern"] = rule.Pattern,
                ["regex"] = rule.IsRegex,
                ["caseSensitive"] = rule.CaseSensitive,
                ["instant"] = rule.Instant,
                ["enabled"] = rule.Enabled,
                ["oncePerSession"] = rule.OncePerSession,
                ["cooldownSeconds"] = rule.CooldownSeconds,
                ["hostId"] = rule.HostId,
                ["hostGroup"] = rule.HostGroup,
                ["actions"] = actions,
            });
        }
        return array.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public static (IReadOnlyList<TriggerRule> Rules, int Skipped, IReadOnlyList<string> Messages) Parse(string text)
    {
        var rules = new List<TriggerRule>();
        var messages = new List<string>();
        var skipped = 0;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var array = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement
                : doc.RootElement.TryGetProperty("triggers", out var nested) ? nested : default;
            if (array.ValueKind != JsonValueKind.Array) return ([], 1, [Localization.TCurrent("i18n.core.trigger.import_missing_array")]);
            var index = 0;
            foreach (var item in array.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                var pattern = Str(item, "pattern", "regularExpression");
                var name = Str(item, "name", "title");
                if (name.Length == 0) name = pattern.Length <= 40 ? pattern : pattern[..40];
                var actions = new List<TriggerAction>();
                if (item.TryGetProperty("actions", out var actionsEl) && actionsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in actionsEl.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object) continue;
                        var kindText = Str(a, "kind", "action");
                        if (!Enum.TryParse<TriggerActionKind>(kindText.Replace(" ", ""), true, out var kind))
                        {
                            kind = kindText.ToLowerInvariant() switch
                            {
                                "sendtext" or "send text" => TriggerActionKind.SendText,
                                "postnotification" or "notify" or "notification" => TriggerActionKind.Notify,
                                "showalert" or "alert" => TriggerActionKind.Alert,
                                "ringbell" or "bell" => TriggerActionKind.RingBell,
                                "settitle" or "title" => TriggerActionKind.SetTitle,
                                _ => TriggerActionKind.Notify,
                            };
                        }
                        var actionText = Str(a, "text", "parameter");
                        var appendEnter = a.TryGetProperty("appendEnter", out var ae) && ae.ValueKind == JsonValueKind.True;
                        actions.Add(new TriggerAction { Kind = kind, Text = actionText, AppendEnter = appendEnter });
                    }
                }
                else
                {
                    // iTerm2 .it2triggers single action fields
                    var actionText = Str(item, "action");
                    var parameter = Str(item, "parameter");
                    if (actionText.Length > 0)
                    {
                        var kind = actionText.ToLowerInvariant() switch
                        {
                            "send text" => TriggerActionKind.SendText,
                            "post notification" => TriggerActionKind.Notify,
                            "show alert" => TriggerActionKind.Alert,
                            "ring bell" => TriggerActionKind.RingBell,
                            "set title" => TriggerActionKind.SetTitle,
                            _ => TriggerActionKind.Notify,
                        };
                        actions.Add(new TriggerAction { Kind = kind, Text = parameter });
                    }
                }
                if (actions.Count == 0) actions.Add(new TriggerAction { Kind = TriggerActionKind.Notify, Text = Localization.FormatCurrent("i18n.core.trigger.default_action_text", name) });
                var rule = TriggerValidator.Normalize(new TriggerRule
                {
                    Name = name,
                    Pattern = pattern,
                    IsRegex = Bool(item, "regex") ?? true,
                    CaseSensitive = Bool(item, "caseSensitive") ?? false,
                    Instant = Bool(item, "instant") ?? Bool(item, "partial") ?? false,
                    Enabled = !(Bool(item, "disabled") ?? false) && (Bool(item, "enabled") ?? true),
                    OncePerSession = Bool(item, "oncePerSession") ?? false,
                    CooldownSeconds = item.TryGetProperty("cooldownSeconds", out var cd) && cd.TryGetInt32(out var cdv) ? cdv : 0,
                    Actions = actions,
                });
                var errors = TriggerValidator.Validate(rule);
                if (errors.Count > 0) { skipped++; messages.Add(Localization.FormatCurrent("i18n.core.common.item_index_errors", index, string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors))); continue; }
                rules.Add(rule);
            }
        }
        catch (JsonException ex)
        {
            return ([], 1, [Localization.FormatCurrent("i18n.core.common.json_parse_failed_format", ex.Message)]);
        }
        return (rules, skipped, messages);
    }

    private static string Str(JsonElement obj, params string[] names)
    {
        foreach (var n in names)
            if (obj.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static bool? Bool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
}
