using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Forwards;

public enum ForwardType
{
    Local,
    Remote,
    Socks5,
    HttpConnect,
}

/// <summary>A saved port-forward rule (records kind "forward"). Explicitly started, never auto-started.</summary>
public sealed record ForwardRule
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string HostId { get; init; } = string.Empty;
    public ForwardType Type { get; init; } = ForwardType.Local;
    public string BindAddress { get; init; } = "127.0.0.1";
    public int BindPort { get; init; }
    public string TargetHost { get; init; } = string.Empty;
    public int TargetPort { get; init; }
    public bool AutoStart { get; init; }
}

public static class ForwardValidator
{
    public static IReadOnlyList<string> Validate(ForwardRule rule)
    {
        var errors = new List<string>();
        if (rule.Version != ForwardRule.CurrentModelVersion) errors.Add(Localization.FormatCurrent("i18n.core.forward.unsupported_version_format", rule.Version));
        if (string.IsNullOrWhiteSpace(rule.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (rule.Name.Length > 256 || rule.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (string.IsNullOrWhiteSpace(rule.HostId)) errors.Add(Localization.TCurrent("i18n.core.forward.host_required"));
        if (string.IsNullOrWhiteSpace(rule.BindAddress)) errors.Add(Localization.TCurrent("i18n.core.forward.bind_address_required"));
        else if (!ValidBindAddress(rule.BindAddress)) errors.Add(Localization.TCurrent("i18n.core.forward.bind_address_invalid"));
        if (rule.BindPort is < 1 or > 65535) errors.Add(Localization.TCurrent("i18n.core.forward.bind_port_range"));
        if (rule.Type is ForwardType.Local or ForwardType.Remote)
        {
            if (string.IsNullOrWhiteSpace(rule.TargetHost)) errors.Add(Localization.TCurrent("i18n.core.forward.target_host_required"));
            else if (rule.TargetHost.Any(char.IsWhiteSpace) || rule.TargetHost.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.forward.target_host_invalid"));
            if (rule.TargetPort is < 1 or > 65535) errors.Add(Localization.TCurrent("i18n.core.forward.target_port_range"));
        }
        return errors;
    }

    public static ForwardRule Normalize(ForwardRule rule) => rule with
    {
        Name = (rule.Name ?? string.Empty).Trim(),
        HostId = (rule.HostId ?? string.Empty).Trim(),
        BindAddress = string.IsNullOrWhiteSpace(rule.BindAddress) ? "127.0.0.1" : rule.BindAddress.Trim(),
        TargetHost = (rule.TargetHost ?? string.Empty).Trim(),
    };

    public static bool ValidBindAddress(string value)
    {
        var trimmed = value.Trim();
        return string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase) ||
               IPAddress.TryParse(trimmed, out _);
    }

    public static ForwardRule NewRule() => new() { Id = "fwd_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() };
}

public sealed class ForwardValidationException : Exception
{
    public ForwardValidationException(IReadOnlyList<string> errors) : base(string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class ForwardNotFoundException : Exception
{
    public ForwardNotFoundException(string id) : base($"forward rule not found: {id}") { }
}

public sealed class ForwardAlreadyExistsException : Exception
{
    public ForwardAlreadyExistsException(string id) : base($"forward rule already exists: {id}") { }
}

public sealed class ForwardCatalog
{
    private readonly IRecordStore _store;

    public ForwardCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(ForwardRule rule) => JsonSerializer.SerializeToUtf8Bytes(rule, AttoyJson.Options);

    public static ForwardRule Deserialize(byte[] payload)
    {
        try
        {
            var rule = JsonSerializer.Deserialize<ForwardRule>(payload, AttoyJson.Options)
                ?? throw new ConfigStoreException("forward record is empty");
            return rule;
        }
        catch (JsonException ex)
        {
            throw new ConfigStoreException("forward record is not valid JSON: " + ex.Message);
        }
    }

    public IReadOnlyList<ForwardRule> List()
    {
        var result = new List<ForwardRule>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.Forward || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) =>
        {
            var name = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return name != 0 ? name : string.CompareOrdinal(a.Id, b.Id);
        });
        return result;
    }

    public ForwardRule? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Forward, id);
        if (record is null || record.Deleted || record.Payload is null) return null;
        return Deserialize(record.Payload);
    }

    public byte[]? GetRevision(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Forward, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public ForwardRule Add(ForwardRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var normalized = ForwardValidator.Normalize(rule);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = ForwardValidator.NewRule().Id };
        ValidateOrThrow(normalized);
        var existing = _store.GetRecord(RecordKinds.Forward, normalized.Id);
        if (existing is { Deleted: false }) throw new ForwardAlreadyExistsException(normalized.Id);
        var change = new Change
        {
            Writer = "forward-catalog",
            Put = { new RecordEntry { Kind = RecordKinds.Forward, Id = normalized.Id, Payload = Serialize(normalized) } },
        };
        change.Expected[new RecordKey(RecordKinds.Forward, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public ForwardRule Update(ForwardRule rule, byte[] expectedPayload)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(expectedPayload);
        if (string.IsNullOrEmpty(rule.Id)) throw new ForwardValidationException([Localization.TCurrent("i18n.core.forward.id_missing")]);
        var normalized = ForwardValidator.Normalize(rule);
        ValidateOrThrow(normalized);
        var current = _store.GetRecord(RecordKinds.Forward, normalized.Id);
        if (current is null || current.Deleted) throw new ForwardNotFoundException(normalized.Id);
        var change = new Change
        {
            Writer = "forward-catalog",
            Put = { new RecordEntry { Kind = RecordKinds.Forward, Id = normalized.Id, Payload = Serialize(normalized) } },
        };
        change.Expected[new RecordKey(RecordKinds.Forward, normalized.Id)] = expectedPayload;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.Forward, id);
        if (record is null || record.Deleted || record.Payload is null) throw new ForwardNotFoundException(id);
        var change = new Change { Writer = "forward-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.Forward, id));
        change.Expected[new RecordKey(RecordKinds.Forward, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void ValidateOrThrow(ForwardRule rule)
    {
        var errors = ForwardValidator.Validate(rule);
        if (errors.Count > 0) throw new ForwardValidationException(errors);
    }
}
