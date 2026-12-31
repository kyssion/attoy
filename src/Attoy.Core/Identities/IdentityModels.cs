using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Identities;

public sealed record Identity
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    /// <summary>Vault secret name holding the identity password (and optional OTP secret).</summary>
    public string VaultName { get; init; } = string.Empty;
}

public sealed record IdentitySecret(string Password, string? OtpSecret = null)
{
    public static string Serialize(IdentitySecret secret) => JsonSerializer.Serialize(secret, AttoyJson.Options);
    public static IdentitySecret? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<IdentitySecret>(json, AttoyJson.Options); }
        catch (JsonException) { return null; }
    }
}

public static class IdentityValidator
{
    public static IReadOnlyList<string> Validate(Identity identity)
    {
        var errors = new List<string>();
        if (identity.Version != Identity.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.identity.unsupported_version"));
        if (string.IsNullOrWhiteSpace(identity.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (identity.Name.Length > 256 || identity.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (identity.Username.Length > 256 || identity.Username.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.identity.username_invalid"));
        return errors;
    }

    public static Identity Normalize(Identity identity) => identity with
    {
        Name = (identity.Name ?? string.Empty).Trim(),
        Username = (identity.Username ?? string.Empty).Trim(),
    };

    public static string NewId() => "identity_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    public static string VaultSecretName(string identityId) => "identity:" + identityId;
}

public sealed class IdentityValidationException : Exception
{
    public IdentityValidationException(IReadOnlyList<string> errors) : base("invalid identity: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class IdentityCatalog
{
    private readonly IRecordStore _store;
    public IdentityCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(Identity identity) => JsonSerializer.SerializeToUtf8Bytes(identity, AttoyJson.Options);
    public static Identity Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<Identity>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("identity record is empty");

    public IReadOnlyList<Identity> List()
    {
        var result = new List<Identity>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.Identity || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public Identity? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Identity, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.Identity, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public Identity Add(Identity identity)
    {
        var normalized = IdentityValidator.Normalize(identity);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = IdentityValidator.NewId() };
        if (string.IsNullOrEmpty(normalized.VaultName)) normalized = normalized with { VaultName = IdentityValidator.VaultSecretName(normalized.Id) };
        Validate(normalized);
        var existing = _store.GetRecord(RecordKinds.Identity, normalized.Id);
        if (existing is { Deleted: false }) throw new IdentityValidationException([Localization.TCurrent("i18n.core.identity.id_exists")]);
        var change = new Change { Writer = "identity-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Identity, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Identity, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public Identity Update(Identity identity, byte[] expected)
    {
        var normalized = IdentityValidator.Normalize(identity);
        if (string.IsNullOrEmpty(normalized.VaultName) && !string.IsNullOrEmpty(normalized.Id))
            normalized = normalized with { VaultName = IdentityValidator.VaultSecretName(normalized.Id) };
        Validate(normalized);
        var change = new Change { Writer = "identity-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Identity, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Identity, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.Identity, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"identity not found: {id}");
        var change = new Change { Writer = "identity-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.Identity, id));
        change.Expected[new RecordKey(RecordKinds.Identity, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void Validate(Identity identity)
    {
        var errors = IdentityValidator.Validate(identity);
        if (errors.Count > 0) throw new IdentityValidationException(errors);
    }
}

public enum AutofillActionKind
{
    Password,
    Text,
    Totp,
}

public sealed record AutofillRule
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    /// <summary>Prompt pattern; empty matches any password prompt.</summary>
    public string Pattern { get; init; } = string.Empty;
    public bool IsRegex { get; init; }
    public bool Enabled { get; init; } = true;
    public int Priority { get; init; }
    /// <summary>When set, sends this identity's secret; otherwise sends fixed text.</summary>
    public string? IdentityId { get; init; }
    public string? Text { get; init; }
    public AutofillActionKind Action { get; init; } = AutofillActionKind.Password;
    /// <summary>Host group prefix or comma-separated host labels; empty matches every host.</summary>
    public string Scope { get; init; } = string.Empty;
    /// <summary>When true, sends without prompting only on this device.</summary>
    public bool SendWithoutConfirm { get; init; }
}

public sealed record AutofillCandidate(string Source, string Label, string Value, AutofillRule? Rule, Identity? Identity);

public static class AutofillValidator
{
    public const int MaxRules = 64;
    public const int MaxPatternLength = 512;

    public static IReadOnlyList<string> Validate(AutofillRule rule)
    {
        var errors = new List<string>();
        if (rule.Version != AutofillRule.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.autofill.unsupported_version"));
        if (string.IsNullOrWhiteSpace(rule.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (rule.Name.Length > 256 || rule.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (rule.Pattern.Length > MaxPatternLength) errors.Add(Localization.FormatCurrent("i18n.core.autofill.pattern_too_long", MaxPatternLength));
        if (rule.IsRegex && !string.IsNullOrEmpty(rule.Pattern))
        {
            try { _ = new Regex(rule.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException ex) { errors.Add(Localization.FormatCurrent("i18n.core.common.invalid_regex_format", ex.Message)); }
        }
        if (rule.Action == AutofillActionKind.Text && string.IsNullOrEmpty(rule.Text) && string.IsNullOrEmpty(rule.IdentityId))
            errors.Add(Localization.TCurrent("i18n.core.autofill.text_required"));
        if (rule.Action != AutofillActionKind.Text && string.IsNullOrEmpty(rule.IdentityId))
            errors.Add(Localization.TCurrent("i18n.core.autofill.identity_required"));
        if (rule.Priority is < -1000 or > 1000) errors.Add(Localization.TCurrent("i18n.core.autofill.priority_out_of_range"));
        return errors;
    }

    public static AutofillRule Normalize(AutofillRule rule) => rule with
    {
        Name = (rule.Name ?? string.Empty).Trim(),
        Pattern = rule.Pattern ?? string.Empty,
        Scope = string.Join(',', (rule.Scope ?? string.Empty).Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
        IdentityId = string.IsNullOrWhiteSpace(rule.IdentityId) ? null : rule.IdentityId.Trim(),
        Text = string.IsNullOrWhiteSpace(rule.Text) ? null : rule.Text,
    };

    public static string NewId() => "autofill_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public sealed class AutofillValidationException : Exception
{
    public AutofillValidationException(IReadOnlyList<string> errors) : base("invalid autofill rule: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class AutofillCatalog
{
    private readonly IRecordStore _store;
    public AutofillCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(AutofillRule rule) => JsonSerializer.SerializeToUtf8Bytes(rule, AttoyJson.Options);
    public static AutofillRule Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<AutofillRule>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("autofill rule record is empty");

    public IReadOnlyList<AutofillRule> List()
    {
        var result = new List<AutofillRule>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.AutofillRule || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) =>
        {
            var priority = b.Priority.CompareTo(a.Priority);
            return priority != 0 ? priority : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    public AutofillRule? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.AutofillRule, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.AutofillRule, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public AutofillRule Add(AutofillRule rule)
    {
        var normalized = AutofillValidator.Normalize(rule);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = AutofillValidator.NewId() };
        Validate(normalized);
        if (List().Count >= AutofillValidator.MaxRules) throw new AutofillValidationException([Localization.FormatCurrent("i18n.core.autofill.max_rules", AutofillValidator.MaxRules)]);
        var existing = _store.GetRecord(RecordKinds.AutofillRule, normalized.Id);
        if (existing is { Deleted: false }) throw new AutofillValidationException([Localization.TCurrent("i18n.core.autofill.id_exists")]);
        var change = new Change { Writer = "autofill-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.AutofillRule, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.AutofillRule, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public AutofillRule Update(AutofillRule rule, byte[] expected)
    {
        var normalized = AutofillValidator.Normalize(rule);
        Validate(normalized);
        var change = new Change { Writer = "autofill-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.AutofillRule, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.AutofillRule, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.AutofillRule, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"autofill rule not found: {id}");
        var change = new Change { Writer = "autofill-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.AutofillRule, id));
        change.Expected[new RecordKey(RecordKinds.AutofillRule, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void Validate(AutofillRule rule)
    {
        var errors = AutofillValidator.Validate(rule);
        if (errors.Count > 0) throw new AutofillValidationException(errors);
    }
}

public sealed record AutofillMatchInput(string PromptText, string? HostLabel = null, string? HostGroup = null, string? Username = null);

/// <summary>Chooses autofill candidates for a detected password prompt from rules and saved identities.</summary>
public static class AutofillEngine
{
    public static IReadOnlyList<AutofillRule> MatchRules(IEnumerable<AutofillRule> rules, AutofillMatchInput input)
    {
        var result = new List<AutofillRule>();
        foreach (var rule in rules.Where(r => r.Enabled).OrderByDescending(r => r.Priority))
        {
            if (!MatchesPattern(rule, input.PromptText)) continue;
            if (!MatchesScope(rule.Scope, input)) continue;
            result.Add(rule);
        }
        return result;
    }

    public static bool MatchesPattern(AutofillRule rule, string promptText)
    {
        var prompt = LoginPromptText.Normalize(promptText);
        if (string.IsNullOrEmpty(rule.Pattern)) return true;
        if (rule.IsRegex)
        {
            try
            {
                var regex = new Regex(rule.Pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));
                return regex.IsMatch(prompt);
            }
            catch (ArgumentException) { return false; }
        }
        return prompt.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesScope(string? scope, AutofillMatchInput input)
    {
        if (string.IsNullOrWhiteSpace(scope)) return true;
        var entries = scope.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0) return true;
        foreach (var entry in entries)
        {
            if (entry == "*") return true;
            if (!string.IsNullOrEmpty(input.HostLabel) && input.HostLabel.Contains(entry, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(input.HostGroup) &&
                (input.HostGroup.Equals(entry, StringComparison.OrdinalIgnoreCase) ||
                 input.HostGroup.StartsWith(entry + "/", StringComparison.OrdinalIgnoreCase))) return true;
            if (!string.IsNullOrEmpty(input.Username) && input.Username.Equals(entry, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

public static class LoginPromptText
{
    private static readonly Regex PromptRegex = new(@"(?:^|[\r\n])[^\r\n:]{0,120}?(?:password|passphrase|口令|密码|verification code|otp)(?:\s+for\s+[^:\r\n]+)?\s*[:：]\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ChinesePromptRegex = new(@"(?:^|[\r\n])\s*(?:请输入)?(?:密码|口令)\s*[:：]\s*$", RegexOptions.Compiled);
    private static readonly Regex AnsiRegex = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);

    public static string StripAnsi(string? text) => string.IsNullOrEmpty(text) ? string.Empty : AnsiRegex.Replace(text, string.Empty);

    public static string Normalize(string? text) => StripAnsi(text).Replace("\r\n", "\n").Replace('\r', '\n');

    public static bool IsPasswordPrompt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = Normalize(text);
        var tail = clean.Length > 400 ? clean[^400..] : clean;
        return PromptRegex.IsMatch(tail) || ChinesePromptRegex.IsMatch(tail);
    }

    public static string? ExtractPromptLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = Normalize(text);
        var tail = clean.Length > 400 ? clean[^400..] : clean;
        if (!PromptRegex.IsMatch(tail) && !ChinesePromptRegex.IsMatch(tail)) return null;
        var lines = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? null : lines[^1].Trim();
    }
}
