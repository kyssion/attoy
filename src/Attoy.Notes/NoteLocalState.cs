using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Core.Hosts;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.Notes;

/// <summary>Local-only link between a note/folder and a Markdown file/directory. Never stored as a synced record.</summary>
public sealed record NoteLocalFileLink
{
    public string NoteId { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public bool IsFolder { get; init; }
    public string BaselineDiskFingerprint { get; init; } = string.Empty;
    public string BaselineNoteFingerprint { get; init; } = string.Empty;
    public bool HasUtf8Bom { get; init; }
    public string NewLine { get; init; } = "\n";
    public string LastSyncedAt { get; init; } = string.Empty;
}

/// <summary>Unsaved note draft persisted in the local device store only (excluded from sync and backup).</summary>
public sealed record NoteDraft
{
    public string NoteId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string FolderId { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> HostIds { get; init; } = [];
    public IReadOnlyList<string> HostGroups { get; init; } = [];
    public bool IsPinned { get; init; }
    public string SavedAt { get; init; } = string.Empty;
}

/// <summary>Stores drafts and local Markdown links in the device-local table of the record store.</summary>
public sealed class NoteLocalStateStore
{
    public const string LinkPrefix = "note_link:";
    public const string FolderLinkPrefix = "note_folder_link:";
    public const string DraftPrefix = "note_draft:";
    public const string NewDraftId = "new";
    private readonly IRecordStore _store;

    public NoteLocalStateStore(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public NoteLocalFileLink? GetLink(string noteId) => Read<NoteLocalFileLink>(LinkPrefix + noteId);
    public IReadOnlyList<NoteLocalFileLink> ListLinks()
    {
        var list = new List<NoteLocalFileLink>();
        foreach (var (key, bytes) in EnumerateLocal(LinkPrefix))
        {
            var link = TryRead<NoteLocalFileLink>(bytes);
            if (link is not null && !string.IsNullOrWhiteSpace(link.NoteId)) list.Add(link);
        }
        return list;
    }
    public void SaveLink(NoteLocalFileLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (string.IsNullOrWhiteSpace(link.NoteId) || string.IsNullOrWhiteSpace(link.Path))
            throw new ArgumentException("note link requires note id and path", nameof(link));
        Write(LinkPrefix + link.NoteId, JsonSerializer.SerializeToUtf8Bytes(link, AttoyJson.Options));
    }
    public void DeleteLink(string noteId) => Remove(LinkPrefix + noteId);

    public NoteLocalFileLink? GetFolderLink(string folderId) => Read<NoteLocalFileLink>(FolderLinkPrefix + folderId);
    public void SaveFolderLink(NoteLocalFileLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (string.IsNullOrWhiteSpace(link.NoteId) || string.IsNullOrWhiteSpace(link.Path))
            throw new ArgumentException("folder link requires folder id and path", nameof(link));
        Write(FolderLinkPrefix + link.NoteId, JsonSerializer.SerializeToUtf8Bytes(link with { IsFolder = true }, AttoyJson.Options));
    }
    public void DeleteFolderLink(string folderId) => Remove(FolderLinkPrefix + folderId);

    public NoteDraft? GetDraft(string noteId) => Read<NoteDraft>(DraftPrefix + (string.IsNullOrWhiteSpace(noteId) ? NewDraftId : noteId));
    public void SaveDraft(NoteDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var key = string.IsNullOrWhiteSpace(draft.NoteId) ? NewDraftId : draft.NoteId;
        var saved = draft with
        {
            NoteId = key,
            SavedAt = string.IsNullOrWhiteSpace(draft.SavedAt) ? DateTimeOffset.UtcNow.ToString("O") : draft.SavedAt,
        };
        Write(DraftPrefix + key, JsonSerializer.SerializeToUtf8Bytes(saved, AttoyJson.Options));
    }
    public void DeleteDraft(string noteId) => Remove(DraftPrefix + (string.IsNullOrWhiteSpace(noteId) ? NewDraftId : noteId));
    public bool HasDraft(string noteId) => GetDraft(noteId) is not null;
    public IReadOnlyList<NoteDraft> ListDrafts()
    {
        var list = new List<NoteDraft>();
        foreach (var (_, bytes) in EnumerateLocal(DraftPrefix))
        {
            var draft = TryRead<NoteDraft>(bytes);
            if (draft is not null) list.Add(draft);
        }
        return list;
    }
    public void ClearAllDrafts() => RemoveByPrefix(DraftPrefix);

    private IEnumerable<(string Key, byte[] Value)> EnumerateLocal(string prefix)
    {
        foreach (var pair in _store.Load().Local)
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                yield return (pair.Key, pair.Value);
    }

    private T? Read<T>(string key) where T : class =>
        _store.Load().Local.TryGetValue(key, out var bytes) ? TryRead<T>(bytes) : null;

    private static T? TryRead<T>(byte[] bytes) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(bytes, AttoyJson.Options); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return null; }
    }

    private void Write(string key, byte[] value)
    {
        var change = new Change { Writer = "note-local-state" };
        change.Local[key] = value;
        _store.Commit(change);
    }

    private void Remove(string key)
    {
        if (!_store.Load().Local.ContainsKey(key)) return;
        var change = new Change { Writer = "note-local-state" };
        change.Local[key] = [];
        _store.Commit(change);
    }

    private void RemoveByPrefix(string prefix)
    {
        var keys = _store.Load().Local.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (keys.Count == 0) return;
        var change = new Change { Writer = "note-local-state" };
        foreach (var key in keys) change.Local[key] = [];
        _store.Commit(change);
    }
}

public sealed record NoteInlineHostMarker(
    string Raw, int Start, int Length, string Host, string Address, string User, string Label);

public sealed record NoteInlineHostReference(NoteInlineHostMarker Marker, Host? Host, bool Resolved);

/// <summary>Parses/renders inline host markers ({@Host:…@Address:…@User:…@Label:…@}) without rewriting note text.</summary>
public static class NoteHostLinkParser
{
    private const int MaxMarkers = 64;
    private static readonly Regex MarkerPattern = new(
        @"\{@Host:(?<host>[^@{}]*)@Address:(?<address>[^@{}]*)@User:(?<user>[^@{}]*)@Label:(?<label>[^@{}]*)@\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<NoteInlineHostMarker> FindMarkers(string? content)
    {
        var markers = new List<NoteInlineHostMarker>();
        if (string.IsNullOrEmpty(content)) return markers;
        foreach (Match match in MarkerPattern.Matches(content))
        {
            markers.Add(new NoteInlineHostMarker(
                match.Value, match.Index, match.Length,
                match.Groups["host"].Value.Trim(),
                match.Groups["address"].Value.Trim(),
                match.Groups["user"].Value.Trim(),
                match.Groups["label"].Value.Trim()));
            if (markers.Count >= MaxMarkers) break;
        }
        return markers;
    }

    public static IReadOnlyList<NoteInlineHostReference> Resolve(string? content, IEnumerable<Host>? hosts)
    {
        var markers = FindMarkers(content);
        if (markers.Count == 0) return [];
        var list = (hosts ?? []).ToList();
        return markers.Select(marker => { var host = MatchHost(marker, list); return new NoteInlineHostReference(marker, host, host is not null); }).ToList();
    }

    public static Host? MatchHost(NoteInlineHostMarker marker, IEnumerable<Host>? hosts)
    {
        var list = (hosts ?? []).ToList();
        var hostKey = marker.Host;
        if (hostKey.Length > 0)
        {
            var direct = list.FirstOrDefault(host =>
                string.Equals(host.Id, hostKey, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host.Label, hostKey, StringComparison.OrdinalIgnoreCase));
            if (direct is not null) return direct;
        }
        if (marker.Address.Length > 0)
        {
            return list.FirstOrDefault(host =>
                string.Equals(host.Address, marker.Address, StringComparison.OrdinalIgnoreCase) &&
                (marker.User.Length == 0 || string.Equals(host.User, marker.User, StringComparison.OrdinalIgnoreCase)));
        }
        return null;
    }

    public static string BuildMarker(Host host)
    {
        ArgumentNullException.ThrowIfNull(host);
        static string Clean(string? value) => (value ?? string.Empty).Replace('@', '(').Replace('}', ')').Replace('{', '(').Trim();
        return $"{{@Host:{Clean(host.Id)}@Address:{Clean(host.Address)}@User:{Clean(host.User)}@Label:{Clean(host.Label)}@}}";
    }
}

public sealed record NoteHostResolution(
    IReadOnlyList<Host> ExplicitHosts,
    IReadOnlyList<Host> GroupHosts,
    IReadOnlyList<Host> InlineHosts,
    IReadOnlyList<Host> AllHosts,
    IReadOnlyList<string> UnresolvedHostIds,
    IReadOnlyList<string> UnresolvedGroups,
    IReadOnlyList<NoteInlineHostReference> InlineReferences);

public static class NoteHostAssociation
{
    public static NoteHostResolution Resolve(Note note, IEnumerable<Host>? hosts)
    {
        ArgumentNullException.ThrowIfNull(note);
        var all = (hosts ?? []).ToList();
        var explicitHosts = new List<Host>();
        var unresolvedIds = new List<string>();
        foreach (var id in note.HostIds ?? [])
        {
            var match = all.FirstOrDefault(host =>
                string.Equals(host.Id, id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host.Label, id, StringComparison.OrdinalIgnoreCase));
            if (match is not null) explicitHosts.Add(match);
            else unresolvedIds.Add(id);
        }
        var groupHosts = all.Where(host =>
            !string.IsNullOrWhiteSpace(host.Group) &&
            (note.HostGroups ?? []).Any(group => string.Equals(group, host.Group, StringComparison.OrdinalIgnoreCase))).ToList();
        var knownGroups = all.Select(host => host.Group).Where(group => !string.IsNullOrWhiteSpace(group))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unresolvedGroups = (note.HostGroups ?? []).Where(group => !knownGroups.Contains(group)).ToList();
        var inlineRefs = NoteHostLinkParser.Resolve(note.Content, all);
        var inlineHosts = inlineRefs.Where(reference => reference.Resolved && reference.Host is not null)
            .Select(reference => reference.Host!).ToList();
        var combined = explicitHosts.Concat(groupHosts).Concat(inlineHosts)
            .GroupBy(host => host.Id, StringComparer.Ordinal).Select(group => group.First())
            .OrderBy(host => host.Label, StringComparer.OrdinalIgnoreCase).ToList();
        return new NoteHostResolution(
            Distinct(explicitHosts), Distinct(groupHosts), Distinct(inlineHosts), combined,
            unresolvedIds, unresolvedGroups, inlineRefs);
    }

    private static IReadOnlyList<Host> Distinct(IEnumerable<Host> hosts) =>
        hosts.GroupBy(host => host.Id, StringComparer.Ordinal).Select(group => group.First()).ToList();
}
