using System.Security.Cryptography;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Proxies;

public enum ProxyType
{
    Socks5,
    HttpConnect,
}

public sealed record ProxyProfile
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public ProxyType Type { get; init; } = ProxyType.Socks5;
    public string Address { get; init; } = string.Empty;
    public int Port { get; init; } = 1080;
    public string? Username { get; init; }
}

public sealed record ProxyCredentialSecret(string? Password)
{
    public static string VaultName(string profileId) => "proxy:" + profileId;

    public static string Serialize(ProxyCredentialSecret secret) => JsonSerializer.Serialize(secret, AttoyJson.Options);

    public static ProxyCredentialSecret? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ProxyCredentialSecret>(json, AttoyJson.Options); }
        catch (JsonException) { return null; }
    }
}

public sealed record JumpRoute
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<string> HostIds { get; init; } = [];
}

public static class ProxyValidator
{
    public static IReadOnlyList<string> Validate(ProxyProfile profile)
    {
        var errors = new List<string>();
        if (profile.Version != ProxyProfile.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.proxy.unsupported_version"));
        if (string.IsNullOrWhiteSpace(profile.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (profile.Name.Length > 256 || profile.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (string.IsNullOrWhiteSpace(profile.Address)) errors.Add(Localization.TCurrent("i18n.core.proxy.address_required"));
        else if (profile.Address.Any(char.IsWhiteSpace) || profile.Address.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.proxy.address_invalid"));
        if (profile.Port is < 1 or > 65535) errors.Add(Localization.TCurrent("i18n.core.proxy.port_range"));
        if (profile.Username is not null && (profile.Username.Length > 256 || profile.Username.Any(char.IsControl)))
            errors.Add(Localization.TCurrent("i18n.core.proxy.username_invalid"));
        return errors;
    }

    public static ProxyProfile Normalize(ProxyProfile profile) => profile with
    {
        Name = (profile.Name ?? string.Empty).Trim(),
        Address = (profile.Address ?? string.Empty).Trim(),
        Username = string.IsNullOrWhiteSpace(profile.Username) ? null : profile.Username.Trim(),
    };

    public static ProxyProfile NewProfile() => new() { Id = "proxy_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() };
}

public static class JumpRouteValidator
{
    public static IReadOnlyList<string> Validate(JumpRoute route, IReadOnlyDictionary<string, string>? knownHosts = null)
    {
        var errors = new List<string>();
        if (route.Version != JumpRoute.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.jump_route.unsupported_version"));
        if (string.IsNullOrWhiteSpace(route.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (route.Name.Length > 256 || route.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (route.HostIds.Count == 0) errors.Add(Localization.TCurrent("i18n.core.jump_route.host_required"));
        if (route.HostIds.Count > 16) errors.Add(Localization.TCurrent("i18n.core.jump_route.too_many_hops"));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in route.HostIds)
        {
            if (string.IsNullOrWhiteSpace(id)) { errors.Add(Localization.TCurrent("i18n.core.jump_route.host_id_required")); continue; }
            if (!seen.Add(id)) errors.Add(Localization.FormatCurrent("i18n.core.jump_route.host_duplicate", id));
            else if (knownHosts is not null && !knownHosts.ContainsKey(id)) errors.Add(Localization.FormatCurrent("i18n.core.jump_route.host_not_found", id));
        }
        return errors;
    }

    public static JumpRoute Normalize(JumpRoute route) => route with
    {
        Name = (route.Name ?? string.Empty).Trim(),
        HostIds = route.HostIds.Select(id => id.Trim()).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList(),
    };

    public static JumpRoute NewRoute() => new() { Id = "jump_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() };
}

public sealed class ProxyValidationException : Exception
{
    public ProxyValidationException(IReadOnlyList<string> errors) : base(string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class ProxyNotFoundException : Exception
{
    public ProxyNotFoundException(string id) : base($"record not found: {id}") { }
}

public sealed class ProxyProfileCatalog
{
    private readonly IRecordStore _store;
    public ProxyProfileCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(ProxyProfile profile) => JsonSerializer.SerializeToUtf8Bytes(profile, AttoyJson.Options);
    public static ProxyProfile Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<ProxyProfile>(payload, AttoyJson.Options)
        ?? throw new ConfigStoreException("proxy profile record is empty");

    public IReadOnlyList<ProxyProfile> List()
    {
        var result = new List<ProxyProfile>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.ProxyProfile || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public ProxyProfile? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.ProxyProfile, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.ProxyProfile, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public ProxyProfile Add(ProxyProfile profile)
    {
        var normalized = ProxyValidator.Normalize(profile);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = ProxyValidator.NewProfile().Id };
        Validate(normalized);
        var existing = _store.GetRecord(RecordKinds.ProxyProfile, normalized.Id);
        if (existing is { Deleted: false }) throw new ProxyValidationException([Localization.TCurrent("i18n.core.proxy.id_exists")]);
        var change = new Change { Writer = "proxy-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.ProxyProfile, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.ProxyProfile, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public ProxyProfile Update(ProxyProfile profile, byte[] expected)
    {
        var normalized = ProxyValidator.Normalize(profile);
        if (string.IsNullOrEmpty(normalized.Id)) throw new ProxyValidationException([Localization.TCurrent("i18n.core.proxy.id_missing")]);
        Validate(normalized);
        var current = _store.GetRecord(RecordKinds.ProxyProfile, normalized.Id);
        if (current is null || current.Deleted) throw new ProxyNotFoundException(normalized.Id);
        var change = new Change { Writer = "proxy-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.ProxyProfile, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.ProxyProfile, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.ProxyProfile, id);
        if (record is null || record.Deleted || record.Payload is null) throw new ProxyNotFoundException(id);
        var change = new Change { Writer = "proxy-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.ProxyProfile, id));
        change.Expected[new RecordKey(RecordKinds.ProxyProfile, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void Validate(ProxyProfile profile)
    {
        var errors = ProxyValidator.Validate(profile);
        if (errors.Count > 0) throw new ProxyValidationException(errors);
    }
}

public sealed class JumpRouteCatalog
{
    private readonly IRecordStore _store;
    public JumpRouteCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(JumpRoute route) => JsonSerializer.SerializeToUtf8Bytes(route, AttoyJson.Options);
    public static JumpRoute Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<JumpRoute>(payload, AttoyJson.Options)
        ?? throw new ConfigStoreException("jump route record is empty");

    public IReadOnlyList<JumpRoute> List()
    {
        var result = new List<JumpRoute>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.JumpRoute || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public JumpRoute? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.JumpRoute, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.JumpRoute, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public JumpRoute Add(JumpRoute route)
    {
        var normalized = JumpRouteValidator.Normalize(route);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = JumpRouteValidator.NewRoute().Id };
        ValidateBasic(normalized);
        var existing = _store.GetRecord(RecordKinds.JumpRoute, normalized.Id);
        if (existing is { Deleted: false }) throw new ProxyValidationException([Localization.TCurrent("i18n.core.jump_route.id_exists")]);
        var change = new Change { Writer = "jump-route-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.JumpRoute, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.JumpRoute, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public JumpRoute Update(JumpRoute route, byte[] expected)
    {
        var normalized = JumpRouteValidator.Normalize(route);
        if (string.IsNullOrEmpty(normalized.Id)) throw new ProxyValidationException([Localization.TCurrent("i18n.core.jump_route.id_missing")]);
        ValidateBasic(normalized);
        var current = _store.GetRecord(RecordKinds.JumpRoute, normalized.Id);
        if (current is null || current.Deleted) throw new ProxyNotFoundException(normalized.Id);
        var change = new Change { Writer = "jump-route-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.JumpRoute, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.JumpRoute, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.JumpRoute, id);
        if (record is null || record.Deleted || record.Payload is null) throw new ProxyNotFoundException(id);
        var change = new Change { Writer = "jump-route-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.JumpRoute, id));
        change.Expected[new RecordKey(RecordKinds.JumpRoute, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void ValidateBasic(JumpRoute route)
    {
        var errors = JumpRouteValidator.Validate(route);
        if (errors.Count > 0) throw new ProxyValidationException(errors);
    }
}
