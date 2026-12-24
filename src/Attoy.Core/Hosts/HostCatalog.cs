using System.Text;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.Core.Hosts;

/// <summary>
/// Host records stored in the record store as <c>kind="host"</c>.
/// Adds and updates are guarded by the current payload so concurrent edits fail
/// with <see cref="ConfigConflictException"/> rather than overwriting each other.
/// </summary>
public sealed class HostCatalog : IHostCatalog
{
    private readonly IRecordStore _store;

    public HostCatalog(IRecordStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public static byte[] Serialize(Host host) =>
        JsonSerializer.SerializeToUtf8Bytes(host, AttoyJson.Options);

    public static Host Deserialize(byte[] payload)
    {
        try
        {
            var host = JsonSerializer.Deserialize<Host>(payload, AttoyJson.Options)
                ?? throw new ConfigStoreException("host record is empty");
            return host;
        }
        catch (JsonException ex)
        {
            throw new ConfigStoreException("host record is not valid JSON: " + ex.Message);
        }
    }

    public IReadOnlyList<Host> List()
    {
        var result = new List<Host>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.Host) continue;
            if (record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Group, b.Group) is var g && g != 0
            ? g
            : string.CompareOrdinal(a.Label, b.Label) is var l && l != 0 ? l : string.CompareOrdinal(a.Id, b.Id));
        return result;
    }

    public Host? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Host, id);
        if (record is null || record.Deleted || record.Payload is null) return null;
        return Deserialize(record.Payload);
    }

    public Host Add(Host host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var normalized = HostValidator.Normalize(host);
        if (string.IsNullOrEmpty(normalized.Id))
            normalized = normalized with { Id = HostId.Create(normalized.Protocol, normalized.Address, normalized.Port, normalized.User) };
        ValidateOrThrow(normalized);

        var record = _store.GetRecord(RecordKinds.Host, normalized.Id);
        if (record is { Deleted: false })
            throw new HostAlreadyExistsException(normalized.Id);

        var payload = Serialize(normalized);
        var change = new Change
        {
            Writer = "host-catalog",
            Put = { new RecordEntry { Kind = RecordKinds.Host, Id = normalized.Id, Payload = payload } },
        };
        change.Expected[new RecordKey(RecordKinds.Host, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public byte[]? GetRevision(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Host, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public Host Update(Host host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (string.IsNullOrEmpty(host.Id)) throw new HostValidationException(["host id is required"]);
        var current = _store.GetRecord(RecordKinds.Host, host.Id);
        if (current is null || current.Deleted || current.Payload is null) throw new HostNotFoundException(host.Id);
        return Update(host, current.Payload);
    }

    public Host Update(Host host, byte[] expectedPayload)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(expectedPayload);
        if (string.IsNullOrEmpty(host.Id)) throw new HostValidationException(["host id is required"]);
        var normalized = HostValidator.Normalize(host);
        ValidateOrThrow(normalized);

        var payload = Serialize(normalized);
        var change = new Change
        {
            Writer = "host-catalog",
            Put = { new RecordEntry { Kind = RecordKinds.Host, Id = normalized.Id, Payload = payload } },
        };
        change.Expected[new RecordKey(RecordKinds.Host, normalized.Id)] = expectedPayload;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new HostNotFoundException(id ?? string.Empty);
        var record = _store.GetRecord(RecordKinds.Host, id);
        if (record is null || record.Deleted || record.Payload is null) throw new HostNotFoundException(id);
        var change = new Change { Writer = "host-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.Host, id));
        change.Expected[new RecordKey(RecordKinds.Host, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void ValidateOrThrow(Host host)
    {
        var errors = HostValidator.Validate(host);
        if (errors.Count > 0) throw new HostValidationException(errors);
    }
}
