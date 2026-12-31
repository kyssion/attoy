using System.Security.Cryptography;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Security;

/// <summary>Metadata for a managed SSH key; the private key text lives in the vault.</summary>
public sealed record KeychainEntry
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string KeyType { get; init; } = string.Empty;
    public string PublicKey { get; init; } = string.Empty;
    /// <summary>Optional OpenSSH user certificate (public cert text).</summary>
    public string? Certificate { get; init; }
    public string? Comment { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record KeychainSecret(string PrivateKey, string? Passphrase = null);

public static class KeychainValidator
{
    public static string VaultName(string entryId) => "keychain:" + entryId;

    public static string SerializeSecret(string privateKey, string? passphrase = null) =>
        JsonSerializer.Serialize(new KeychainSecret(privateKey, string.IsNullOrEmpty(passphrase) ? null : passphrase), AttoyJson.Options);

    public static KeychainSecret? ParseSecret(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<KeychainSecret>(json, AttoyJson.Options); }
        catch (JsonException) { return null; }
    }

    public static string? TryParseSecret(string? json) => ParseSecret(json)?.PrivateKey;

    public static IReadOnlyList<string> Validate(KeychainEntry entry)
    {
        var errors = new List<string>();
        if (entry.Version != KeychainEntry.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.keychain.unsupported_version"));
        if (string.IsNullOrWhiteSpace(entry.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (entry.Name.Length > 256 || entry.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (string.IsNullOrWhiteSpace(entry.PublicKey)) errors.Add(Localization.TCurrent("i18n.core.keychain.public_key_required"));
        else if (entry.PublicKey.Length > 8192 || entry.PublicKey.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.keychain.public_key_invalid"));
        if (entry.Comment is not null && (entry.Comment.Length > 256 || entry.Comment.Any(char.IsControl))) errors.Add(Localization.TCurrent("i18n.core.keychain.comment_invalid"));
        if (entry.Certificate is not null)
        {
            if (entry.Certificate.Length > 32768 || entry.Certificate.Any(char.IsControl))
                errors.Add(Localization.TCurrent("i18n.core.keychain.certificate_invalid"));
            else if (!entry.Certificate.Contains("-cert-v01@openssh.com", StringComparison.Ordinal))
                errors.Add(Localization.TCurrent("i18n.core.keychain.certificate_format"));
        }
        return errors;
    }

    public static KeychainEntry Normalize(KeychainEntry entry) => entry with
    {
        Name = (entry.Name ?? string.Empty).Trim(),
        PublicKey = (entry.PublicKey ?? string.Empty).Trim(),
        KeyType = (entry.KeyType ?? string.Empty).Trim(),
        Comment = string.IsNullOrWhiteSpace(entry.Comment) ? null : entry.Comment.Trim(),
        Certificate = string.IsNullOrWhiteSpace(entry.Certificate) ? null : entry.Certificate.Trim(),
    };

    public static string NewId() => "key_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public sealed class KeychainValidationException : Exception
{
    public KeychainValidationException(IReadOnlyList<string> errors) : base(string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class KeychainNotFoundException : Exception
{
    public KeychainNotFoundException(string id) : base($"key entry not found: {id}") { }
}

public sealed class KeychainCatalog
{
    private readonly IRecordStore _store;
    public KeychainCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(KeychainEntry entry) => JsonSerializer.SerializeToUtf8Bytes(entry, AttoyJson.Options);
    public static KeychainEntry Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<KeychainEntry>(payload, AttoyJson.Options)
        ?? throw new ConfigStoreException("keychain record is empty");

    public IReadOnlyList<KeychainEntry> List()
    {
        var result = new List<KeychainEntry>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.KeychainEntry || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public KeychainEntry? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.KeychainEntry, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public KeychainEntry Add(KeychainEntry entry)
    {
        var normalized = KeychainValidator.Normalize(entry);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = KeychainValidator.NewId() };
        Validate(normalized);
        var existing = _store.GetRecord(RecordKinds.KeychainEntry, normalized.Id);
        if (existing is { Deleted: false }) throw new KeychainValidationException([Localization.TCurrent("i18n.core.keychain.id_exists")]);
        var change = new Change { Writer = "keychain-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.KeychainEntry, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.KeychainEntry, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public KeychainEntry Update(KeychainEntry entry)
    {
        var normalized = KeychainValidator.Normalize(entry);
        Validate(normalized);
        if (string.IsNullOrEmpty(normalized.Id)) throw new KeychainValidationException([Localization.TCurrent("i18n.core.keychain.id_required")]);
        var record = _store.GetRecord(RecordKinds.KeychainEntry, normalized.Id);
        if (record is null || record.Deleted || record.Payload is null) throw new KeychainNotFoundException(normalized.Id);
        var change = new Change { Writer = "keychain-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.KeychainEntry, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.KeychainEntry, normalized.Id)] = record.Payload;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.KeychainEntry, id);
        if (record is null || record.Deleted || record.Payload is null) throw new KeychainNotFoundException(id);
        var change = new Change { Writer = "keychain-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.KeychainEntry, id));
        change.Expected[new RecordKey(RecordKinds.KeychainEntry, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void Validate(KeychainEntry entry)
    {
        var errors = KeychainValidator.Validate(entry);
        if (errors.Count > 0) throw new KeychainValidationException(errors);
    }
}
