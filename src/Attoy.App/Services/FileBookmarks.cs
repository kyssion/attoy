using System.Security.Cryptography;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.App.Services;

/// <summary>A saved file-panel place; may hold a local folder, a remote folder, or both as a paired profile.</summary>
public sealed record FileBookmark
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? LocalPath { get; init; }
    public string? RemotePath { get; init; }
    /// <summary>Optional host id restricting the remote folder; null means available to every SSH host.</summary>
    public string? HostId { get; init; }
}

/// <summary>Stores file-panel place bookmarks as synced/backed-up "file-bookmark" records, migrating legacy local data once.</summary>
public sealed class FileBookmarkStore
{
    /// <summary>Legacy local key; read once to migrate old bookmarks into records.</summary>
    public const string LocalKey = "file.bookmarks";
    public const int MaxBookmarks = 200;

    private readonly IRecordStore? _store;
    private readonly object _gate = new();
    private List<FileBookmark> _bookmarks;

    public FileBookmarkStore(IRecordStore? store = null)
    {
        _store = store;
        _bookmarks = _store is null ? [] : LoadFromStore();
        if (_store is not null && _bookmarks.Count == 0)
        {
            MigrateLegacyLocal();
            _bookmarks = LoadFromStore();
        }
    }

    public IReadOnlyList<FileBookmark> List()
    {
        lock (_gate)
        {
            if (_store is not null) _bookmarks = LoadFromStore();
            return _bookmarks.ToList();
        }
    }

    public FileBookmark Add(FileBookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        var normalized = Normalize(bookmark);
        lock (_gate)
        {
            if (_store is not null) _bookmarks = LoadFromStore();
            var duplicate = _bookmarks.FindIndex(item =>
                string.Equals(item.LocalPath, normalized.LocalPath, StringComparison.Ordinal) &&
                string.Equals(item.RemotePath, normalized.RemotePath, StringComparison.Ordinal) &&
                string.Equals(item.HostId, normalized.HostId, StringComparison.Ordinal));
            if (duplicate >= 0)
            {
                normalized = normalized with { Id = _bookmarks[duplicate].Id };
            }
            else
            {
                if (_bookmarks.Count >= MaxBookmarks)
                    throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.file_bookmarks.max_reached", MaxBookmarks));
                if (string.IsNullOrWhiteSpace(normalized.Id))
                    normalized = normalized with { Id = NewId() };
                if (_bookmarks.Any(item => string.Equals(item.Id, normalized.Id, StringComparison.Ordinal)))
                    normalized = normalized with { Id = NewId() };
            }
            if (_store is null)
            {
                if (duplicate >= 0) _bookmarks[duplicate] = normalized;
                else _bookmarks.Add(normalized);
                return normalized;
            }
            var key = new RecordKey(RecordKinds.FileBookmark, normalized.Id);
            var existing = _store.GetRecord(key.Kind, key.Id);
            var change = new Change { Writer = "file-bookmarks" };
            change.Put.Add(new RecordEntry
            {
                Kind = RecordKinds.FileBookmark,
                Id = normalized.Id,
                Payload = JsonSerializer.SerializeToUtf8Bytes(normalized, AttoyJson.Options),
            });
            change.Expected[key] = existing is { Deleted: false } ? existing.Payload : null;
            _store.Commit(change);
            _bookmarks = LoadFromStore();
            return normalized;
        }
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate)
        {
            if (_store is not null) _bookmarks = LoadFromStore();
            var removedFromMemory = _bookmarks.RemoveAll(item => string.Equals(item.Id, id, StringComparison.Ordinal)) > 0;
            if (_store is null) return removedFromMemory;
            var existing = _store.GetRecord(RecordKinds.FileBookmark, id);
            if (existing is not { Deleted: false }) return false;
            var key = new RecordKey(RecordKinds.FileBookmark, id);
            var change = new Change { Writer = "file-bookmarks" };
            change.Delete.Add(key);
            change.Expected[key] = existing.Payload;
            _store.Commit(change);
            _bookmarks = LoadFromStore();
            return true;
        }
    }

    private static FileBookmark Normalize(FileBookmark bookmark)
    {
        var name = (bookmark.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > 256 || name.Any(char.IsControl))
            throw new ArgumentException(Localization.TCurrent("i18n.service.file_bookmarks.invalid_name"));
        var local = NormalizePath(bookmark.LocalPath, Localization.TCurrent("i18n.service.file_bookmarks.local_path"));
        var remote = NormalizePath(bookmark.RemotePath, Localization.TCurrent("i18n.service.file_bookmarks.remote_path"));
        if (local is null && remote is null)
            throw new ArgumentException(Localization.TCurrent("i18n.service.file_bookmarks.path_required"));
        var hostId = string.IsNullOrWhiteSpace(bookmark.HostId) ? null : bookmark.HostId.Trim();
        if (hostId is { Length: > 256 })
            throw new ArgumentException(Localization.TCurrent("i18n.service.file_bookmarks.host_id_too_long"));
        return bookmark with
        {
            Name = name,
            LocalPath = local,
            RemotePath = remote,
            HostId = hostId,
        };
    }

    private static string? NormalizePath(string? value, string label)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > 2048 || trimmed.Any(char.IsControl))
            throw new ArgumentException(Localization.FormatCurrent("i18n.service.common.invalid_label", label));
        return trimmed;
    }

    private List<FileBookmark> LoadFromStore()
    {
        if (_store is null) return [];
        var result = new List<FileBookmark>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.FileBookmark || record.Deleted || record.Payload is null) continue;
            try
            {
                var bookmark = JsonSerializer.Deserialize<FileBookmark>(record.Payload, AttoyJson.Options);
                if (bookmark is null || string.IsNullOrWhiteSpace(bookmark.Id)) continue;
                result.Add(bookmark);
            }
            catch (Exception) { }
        }
        return result
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .Take(MaxBookmarks)
            .ToList();
    }

    private void MigrateLegacyLocal()
    {
        if (_store is null) return;
        byte[]? bytes;
        try { bytes = _store.GetLocal(LocalKey); }
        catch (Exception) { return; }
        if (bytes is null || bytes.Length == 0) return;
        List<FileBookmark>? legacy;
        try { legacy = JsonSerializer.Deserialize<List<FileBookmark>>(bytes, AttoyJson.Options); }
        catch (Exception) { return; }
        if (legacy is null || legacy.Count == 0) return;
        var change = new Change { Writer = "file-bookmarks" };
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in legacy.Take(MaxBookmarks))
        {
            if (item is null) continue;
            FileBookmark normalized;
            try { normalized = Normalize(item); }
            catch (ArgumentException) { continue; }
            if (string.IsNullOrWhiteSpace(normalized.Id) || !usedIds.Add(normalized.Id))
            {
                normalized = normalized with { Id = NewId() };
                usedIds.Add(normalized.Id);
            }
            var key = new RecordKey(RecordKinds.FileBookmark, normalized.Id);
            var existing = _store.GetRecord(key.Kind, key.Id);
            if (existing is { Deleted: false }) continue;
            change.Put.Add(new RecordEntry
            {
                Kind = RecordKinds.FileBookmark,
                Id = normalized.Id,
                Payload = JsonSerializer.SerializeToUtf8Bytes(normalized, AttoyJson.Options),
            });
            change.Expected[key] = null;
        }
        change.Local[LocalKey] = [];
        try { _store.Commit(change); }
        catch (Exception) { }
    }

    private static string NewId() => "bookmark_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}
