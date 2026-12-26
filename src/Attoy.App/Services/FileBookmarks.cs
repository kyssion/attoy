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

/// <summary>Persists file-panel place bookmarks in the local (non-synced) config store.</summary>
public sealed class FileBookmarkStore
{
    public const string LocalKey = "file.bookmarks";
    public const int MaxBookmarks = 200;

    private readonly IRecordStore? _store;
    private readonly object _gate = new();
    private readonly List<FileBookmark> _bookmarks;

    public FileBookmarkStore(IRecordStore? store = null)
    {
        _store = store;
        _bookmarks = Load();
    }

    public IReadOnlyList<FileBookmark> List()
    {
        lock (_gate) return _bookmarks.ToList();
    }

    public FileBookmark Add(FileBookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        var name = (bookmark.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > 256 || name.Any(char.IsControl))
            throw new ArgumentException("书签名称无效");
        var local = NormalizePath(bookmark.LocalPath, "本地路径");
        var remote = NormalizePath(bookmark.RemotePath, "远程路径");
        if (local is null && remote is null)
            throw new ArgumentException("书签至少需要包含本地或远程路径");
        var hostId = string.IsNullOrWhiteSpace(bookmark.HostId) ? null : bookmark.HostId.Trim();
        if (hostId is { Length: > 256 })
            throw new ArgumentException("主机 ID 过长");
        var normalized = bookmark with
        {
            Name = name,
            LocalPath = local,
            RemotePath = remote,
            HostId = hostId,
        };
        lock (_gate)
        {
            var duplicate = _bookmarks.FindIndex(item =>
                string.Equals(item.LocalPath, normalized.LocalPath, StringComparison.Ordinal) &&
                string.Equals(item.RemotePath, normalized.RemotePath, StringComparison.Ordinal) &&
                string.Equals(item.HostId, normalized.HostId, StringComparison.Ordinal));
            if (duplicate >= 0)
            {
                normalized = normalized with { Id = _bookmarks[duplicate].Id };
                _bookmarks[duplicate] = normalized;
            }
            else
            {
                if (_bookmarks.Count >= MaxBookmarks)
                    throw new InvalidOperationException($"位置书签数量已达上限（{MaxBookmarks}）");
                if (string.IsNullOrWhiteSpace(normalized.Id))
                    normalized = normalized with { Id = NewId() };
                if (_bookmarks.Any(item => string.Equals(item.Id, normalized.Id, StringComparison.Ordinal)))
                    normalized = normalized with { Id = NewId() };
                _bookmarks.Add(normalized);
            }
            PersistLocked();
            return normalized;
        }
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate)
        {
            var removed = _bookmarks.RemoveAll(item => string.Equals(item.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) PersistLocked();
            return removed;
        }
    }

    private static string? NormalizePath(string? value, string label)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > 2048 || trimmed.Any(char.IsControl))
            throw new ArgumentException(label + "无效");
        return trimmed;
    }

    private List<FileBookmark> Load()
    {
        if (_store is null) return [];
        try
        {
            var bytes = _store.GetLocal(LocalKey);
            if (bytes is null || bytes.Length == 0) return [];
            var parsed = JsonSerializer.Deserialize<List<FileBookmark>>(bytes, AttoyJson.Options);
            return parsed?.Where(item => item is not null).Take(MaxBookmarks).ToList() ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private void PersistLocked()
    {
        if (_store is null) return;
        var change = new Change { Writer = "file-bookmarks" };
        change.Local[LocalKey] = JsonSerializer.SerializeToUtf8Bytes(_bookmarks, AttoyJson.Options);
        _store.Commit(change);
    }

    private static string NewId() => "bookmark_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}
