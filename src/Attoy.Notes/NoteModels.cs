using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.Notes;

public sealed record Note
{
    public const int CurrentVersion = 1;
    public const int MaxTitleLength = 256;
    public const int MaxContentLength = 1024 * 1024;
    public const int MaxTags = 32;
    public const int MaxHostLinks = 64;
    public const int MaxHostGroups = 32;
    public int Version { get; init; } = CurrentVersion;
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string FolderId { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> HostIds { get; init; } = [];
    public IReadOnlyList<string> HostGroups { get; init; } = [];
    public bool IsPinned { get; init; }
    public int SortOrder { get; init; }
    /// <summary>Current revision number (0 for legacy notes that were never rewritten).</summary>
    public int Revision { get; init; }
    /// <summary>Current revision snapshot id; used for ancestor-chain merge and MCP/API version checks.</summary>
    public string RevisionId { get; init; } = string.Empty;
    public string ParentRevisionId { get; init; } = string.Empty;
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;
}

public sealed record NoteFolder
{
    public const int MaxNameLength = 128;
    public const int CurrentVersion = 1;
    public int Version { get; init; } = CurrentVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string ParentId { get; init; } = string.Empty;
    public int SortOrder { get; init; }
}

/// <summary>Immutable snapshot stored as its own record so note payloads stay bounded.</summary>
public sealed record NoteRevision
{
    public const int CurrentVersion = 1;
    public int Version { get; init; } = CurrentVersion;
    public string Id { get; init; } = string.Empty;
    public string NoteId { get; init; } = string.Empty;
    public int Revision { get; init; }
    public string ParentId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string FolderId { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> HostIds { get; init; } = [];
    public IReadOnlyList<string> HostGroups { get; init; } = [];
    public bool IsPinned { get; init; }
    public string CreatedAt { get; init; } = string.Empty;
}

public sealed class NoteValidationException(IReadOnlyList<string> errors) : Exception("invalid note: " + string.Join("; ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

public static class NoteValidator
{
    public static IReadOnlyList<string> Validate(Note note)
    {
        var errors = new List<string>();
        if (note.Version != Note.CurrentVersion) errors.Add(Localization.TCurrent("i18n.notes.version_unsupported"));
        if (string.IsNullOrWhiteSpace(note.Title)) errors.Add(Localization.TCurrent("i18n.notes.title_required"));
        else if (note.Title.Length > Note.MaxTitleLength || note.Title.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.notes.title_invalid"));
        else if (string.IsNullOrWhiteSpace(note.Content) && note.Tags.Count == 0) { /* empty draft is allowed */ }
        if (note.Content.Length > Note.MaxContentLength) errors.Add(Localization.TCurrent("i18n.notes.content_too_large"));
        if (note.Tags.Count > Note.MaxTags || note.Tags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Length > 64 || tag.Any(char.IsControl)))
            errors.Add(Localization.TCurrent("i18n.notes.tags_invalid"));
        ValidateLinks(note.HostIds, Note.MaxHostLinks, "host", errors);
        ValidateLinks(note.HostGroups, Note.MaxHostGroups, "group", errors);
        if ((note.FolderId ?? string.Empty).Length > 128 || (note.FolderId ?? string.Empty).Any(char.IsControl))
            errors.Add(Localization.TCurrent("i18n.notes.folder_id_invalid"));
        return errors;
    }

    private static void ValidateLinks(IReadOnlyList<string>? values, int max, string kind, List<string> errors)
    {
        if (values is null) return;
        if (values.Count > max || values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl)))
            errors.Add(Localization.FormatCurrent("i18n.notes.links_invalid_format", kind, max));
    }

    public static Note Normalize(Note note)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        var tags = NormalizeList(note.Tags, 64);
        var hostIds = NormalizeList(note.HostIds, 128);
        var hostGroups = NormalizeList(note.HostGroups, 128);
        return note with
        {
            Id = string.IsNullOrWhiteSpace(note.Id) ? NewId() : note.Id,
            Title = (note.Title ?? string.Empty).Trim(),
            Content = note.Content ?? string.Empty,
            FolderId = (note.FolderId ?? string.Empty).Trim(),
            Tags = tags,
            HostIds = hostIds,
            HostGroups = hostGroups,
            CreatedAt = string.IsNullOrWhiteSpace(note.CreatedAt) ? now : note.CreatedAt,
            UpdatedAt = string.IsNullOrWhiteSpace(note.UpdatedAt) ? now : note.UpdatedAt,
        };
    }

    private static IReadOnlyList<string> NormalizeList(IReadOnlyList<string>? values, int maxLength) =>
        (values ?? [])
            .Select(value => (value ?? string.Empty).Trim())
            .Where(value => value.Length is > 0 and <= 128 && !value.Any(char.IsControl))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxLength)
            .ToList();

    public static string NewId() => "note_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    public static string NewRevisionId() => "noterev_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
}

public sealed record NoteRevisionChange(bool Changed, NoteRevision Revision);

public sealed class NoteRevisionConflictException(Note? current, string expectedRevisionId)
    : Exception(Localization.FormatCurrent("i18n.notes.revision_conflict_format", expectedRevisionId, current?.RevisionId ?? string.Empty))
{
    public Note? Current { get; } = current;
    public string ExpectedRevisionId { get; } = expectedRevisionId;
}

/// <summary>Record-backed note repository using the existing note/note-folder records plus note-revision records.</summary>
public sealed class NoteRepository
{
    public const int MaxRevisionsPerNote = 50;
    private readonly IRecordStore _store;
    public NoteRepository(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public IRecordStore Store => _store;

    public static byte[] Serialize(Note note) => JsonSerializer.SerializeToUtf8Bytes(note, AttoyJson.Options);
    public static Note Deserialize(byte[] payload) => JsonSerializer.Deserialize<Note>(payload, AttoyJson.Options) ?? throw new NoteValidationException([Localization.TCurrent("i18n.notes.record_empty")]);
    public static byte[] SerializeRevision(NoteRevision revision) => JsonSerializer.SerializeToUtf8Bytes(revision, AttoyJson.Options);
    public static NoteRevision DeserializeRevision(byte[] payload) => JsonSerializer.Deserialize<NoteRevision>(payload, AttoyJson.Options) ?? throw new NoteValidationException([Localization.TCurrent("i18n.notes.revision_empty")]);

    public Note? GetNote(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Note, id);
        if (record is null || record.Deleted || record.Payload is null) return null;
        try { return Deserialize(record.Payload); }
        catch (Exception ex) when (ex is JsonException or NoteValidationException) { return null; }
    }

    public IReadOnlyList<Note> ListNotes() => ListNotes(null, includeSubfolders: true);

    public IReadOnlyList<Note> ListNotes(string? folderId, bool includeSubfolders = false)
    {
        var notes = new List<Note>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Deleted || record.Kind != RecordKinds.Note || record.Payload is null) continue;
            try { notes.Add(Deserialize(record.Payload)); }
            catch (Exception ex) when (ex is JsonException or NoteValidationException) { }
        }
        if (!string.IsNullOrWhiteSpace(folderId))
        {
            var allowed = includeSubfolders ? CollectFolderTreeIds(folderId) : new HashSet<string>(StringComparer.Ordinal) { folderId };
            notes = notes.Where(note => allowed.Contains(note.FolderId)).ToList();
        }
        return notes.OrderByDescending(note => note.IsPinned)
            .ThenBy(note => note.SortOrder)
            .ThenByDescending(note => ParseTime(note.UpdatedAt))
            .ThenBy(note => note.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<NoteFolder> ListFolders()
    {
        var folders = new List<NoteFolder>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Deleted || record.Kind != RecordKinds.NoteFolder || record.Payload is null) continue;
            try
            {
                var folder = JsonSerializer.Deserialize<NoteFolder>(record.Payload, AttoyJson.Options);
                if (folder is not null) folders.Add(folder);
            }
            catch (JsonException) { }
        }
        return folders.OrderBy(folder => folder.SortOrder).ThenBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public NoteFolder? GetFolder(string id) => ListFolders().FirstOrDefault(folder => string.Equals(folder.Id, id, StringComparison.Ordinal));

    public IReadOnlyList<NoteRevision> ListRevisions(string noteId)
    {
        var revisions = new List<NoteRevision>();
        if (string.IsNullOrWhiteSpace(noteId)) return revisions;
        foreach (var record in _store.Load().Records)
        {
            if (record.Deleted || record.Kind != RecordKinds.NoteRevision || record.Payload is null) continue;
            try
            {
                var revision = DeserializeRevision(record.Payload);
                if (string.Equals(revision.NoteId, noteId, StringComparison.Ordinal)) revisions.Add(revision);
            }
            catch (Exception ex) when (ex is JsonException or NoteValidationException) { }
        }
        return revisions.OrderByDescending(revision => revision.Revision).ThenByDescending(revision => revision.CreatedAt, StringComparer.Ordinal).ToList();
    }

    public NoteRevision? GetRevision(string noteId, string revisionId) =>
        ListRevisions(noteId).FirstOrDefault(revision => string.Equals(revision.Id, revisionId, StringComparison.Ordinal));

    public Note Save(Note note)
    {
        ArgumentNullException.ThrowIfNull(note);
        var existingRecord = string.IsNullOrWhiteSpace(note.Id) ? null : _store.GetRecord(RecordKinds.Note, note.Id);
        Note? existing = null;
        if (existingRecord is { Deleted: false, Payload: not null })
        {
            try { existing = Deserialize(existingRecord.Payload); } catch (Exception) { existing = null; }
        }
        var normalized = NoteValidator.Normalize(note with { UpdatedAt = string.Empty });
        var errors = NoteValidator.Validate(normalized);
        if (errors.Count > 0) throw new NoteValidationException(errors);
        if (existing is not null && SameContent(existing, normalized))
            return existing;

        var now = DateTimeOffset.UtcNow.ToString("O");
        var revisionNumber = (existing?.Revision ?? 0) + 1;
        var parentId = existing?.RevisionId ?? string.Empty;
        var revisionId = NoteValidator.NewRevisionId();
        var revision = new NoteRevision
        {
            Id = revisionId,
            NoteId = normalized.Id,
            Revision = revisionNumber,
            ParentId = parentId,
            Title = normalized.Title,
            Content = normalized.Content,
            FolderId = normalized.FolderId,
            Tags = normalized.Tags,
            HostIds = normalized.HostIds,
            HostGroups = normalized.HostGroups,
            IsPinned = normalized.IsPinned,
            CreatedAt = now,
        };
        var saved = normalized with
        {
            Revision = revisionNumber,
            RevisionId = revisionId,
            ParentRevisionId = parentId,
            CreatedAt = existing?.CreatedAt is { Length: > 0 } created ? created : normalized.CreatedAt,
            UpdatedAt = now,
        };
        var noteBytes = Serialize(saved);
        if (noteBytes.Length > ConfigLimits.MaxPayload)
            throw new NoteValidationException([Localization.TCurrent("i18n.notes.record_too_large")]);
        var change = new Change { Writer = "note-repository" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Note, Id = saved.Id, Payload = noteBytes });
        change.Expected[new RecordKey(RecordKinds.Note, saved.Id)] = existingRecord is { Deleted: false } ? existingRecord.Payload : null;
        var revisionBytes = SerializeRevision(revision);
        if (revisionBytes.Length <= ConfigLimits.MaxPayload)
        {
            change.Put.Add(new RecordEntry { Kind = RecordKinds.NoteRevision, Id = revisionId, Payload = revisionBytes });
            var oldRevisions = ListRevisions(saved.Id);
            foreach (var old in oldRevisions.Skip(MaxRevisionsPerNote - 1))
                change.Delete.Add(new RecordKey(RecordKinds.NoteRevision, old.Id));
        }
        _store.Commit(change);
        return saved;
    }

    /// <summary>Saves only if the stored note still has the expected revision id; throws a revision conflict otherwise.</summary>
    public Note SaveChecked(Note note, string expectedRevisionId)
    {
        ArgumentNullException.ThrowIfNull(note);
        var existing = GetNote(note.Id);
        if (existing is null || !string.Equals(existing.RevisionId, expectedRevisionId ?? string.Empty, StringComparison.Ordinal))
            throw new NoteRevisionConflictException(existing, expectedRevisionId ?? string.Empty);
        return Save(note);
    }

    public Note? RestoreRevision(string noteId, string revisionId)
    {
        var existing = GetNote(noteId);
        var revision = GetRevision(noteId, revisionId);
        if (existing is null || revision is null) return null;
        var restored = existing with
        {
            Title = revision.Title,
            Content = revision.Content,
            FolderId = revision.FolderId,
            Tags = revision.Tags,
            HostIds = revision.HostIds,
            HostGroups = revision.HostGroups,
            IsPinned = revision.IsPinned,
            SortOrder = existing.SortOrder,
            Revision = existing.Revision,
            RevisionId = existing.RevisionId,
            ParentRevisionId = existing.ParentRevisionId,
        };
        return Save(restored);
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var existing = _store.GetRecord(RecordKinds.Note, id);
        if (existing is null || existing.Deleted) return false;
        var change = new Change { Writer = "note-repository" };
        change.Delete.Add(new RecordKey(RecordKinds.Note, id));
        change.Expected[new RecordKey(RecordKinds.Note, id)] = existing.Payload;
        foreach (var revision in ListRevisions(id))
            change.Delete.Add(new RecordKey(RecordKinds.NoteRevision, revision.Id));
        _store.Commit(change);
        return true;
    }

    public IReadOnlyList<Note> DeleteMany(IEnumerable<string> ids)
    {
        var deleted = new List<Note>();
        foreach (var id in (ids ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal))
        {
            var note = GetNote(id);
            if (note is null) continue;
            if (Delete(id)) deleted.Add(note);
        }
        return deleted;
    }

    public NoteFolder SaveFolder(NoteFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var name = (folder.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > NoteFolder.MaxNameLength || name.Any(char.IsControl))
            throw new NoteValidationException([Localization.TCurrent("i18n.notes.folder_name_invalid")]);
        var parentId = (folder.ParentId ?? string.Empty).Trim();
        if (parentId.Any(char.IsControl) || parentId.Length > 128)
            throw new NoteValidationException([Localization.TCurrent("i18n.notes.folder_id_invalid")]);
        var normalized = folder with
        {
            Id = string.IsNullOrWhiteSpace(folder.Id) ? NewFolderId() : folder.Id,
            Name = name,
            ParentId = parentId,
        };
        if (normalized.ParentId.Length > 0)
        {
            if (string.Equals(normalized.ParentId, normalized.Id, StringComparison.Ordinal) || WouldCreateFolderCycle(normalized.Id, normalized.ParentId))
                throw new NoteValidationException([Localization.TCurrent("i18n.notes.folder_cycle")]);
            if (GetFolder(normalized.ParentId) is null)
                throw new NoteValidationException([Localization.TCurrent("i18n.notes.folder_parent_missing")]);
        }
        var existing = _store.GetRecord(RecordKinds.NoteFolder, normalized.Id);
        var change = new Change { Writer = "note-repository" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.NoteFolder, Id = normalized.Id, Payload = JsonSerializer.SerializeToUtf8Bytes(normalized, AttoyJson.Options) });
        change.Expected[new RecordKey(RecordKinds.NoteFolder, normalized.Id)] = existing is { Deleted: false } ? existing.Payload : null;
        _store.Commit(change);
        return normalized;
    }

    public bool DeleteFolder(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var folderRecord = _store.GetRecord(RecordKinds.NoteFolder, id);
        if (folderRecord is null || folderRecord.Deleted) return false;
        var change = new Change { Writer = "note-repository" };
        foreach (var child in ListFolders().Where(folder => string.Equals(folder.ParentId, id, StringComparison.Ordinal)))
        {
            var existing = _store.GetRecord(RecordKinds.NoteFolder, child.Id);
            if (existing is null || existing.Deleted) continue;
            var updated = child with { ParentId = string.Empty };
            change.Put.Add(new RecordEntry { Kind = RecordKinds.NoteFolder, Id = child.Id, Payload = JsonSerializer.SerializeToUtf8Bytes(updated, AttoyJson.Options) });
            change.Expected[new RecordKey(RecordKinds.NoteFolder, child.Id)] = existing.Payload;
        }
        foreach (var note in ListNotes(id, includeSubfolders: false))
        {
            var existing = _store.GetRecord(RecordKinds.Note, note.Id);
            if (existing is null || existing.Deleted) continue;
            var updated = note with { FolderId = string.Empty, UpdatedAt = DateTimeOffset.UtcNow.ToString("O") };
            change.Put.Add(new RecordEntry { Kind = RecordKinds.Note, Id = note.Id, Payload = Serialize(updated) });
            change.Expected[new RecordKey(RecordKinds.Note, note.Id)] = existing.Payload;
        }
        change.Delete.Add(new RecordKey(RecordKinds.NoteFolder, id));
        change.Expected[new RecordKey(RecordKinds.NoteFolder, id)] = folderRecord.Payload;
        _store.Commit(change);
        return true;
    }

    public Note? MoveNoteToFolder(string noteId, string? folderId)
    {
        var note = GetNote(noteId);
        if (note is null) return null;
        var target = (folderId ?? string.Empty).Trim();
        if (target.Length > 0 && GetFolder(target) is null) return null;
        return Save(note with { FolderId = target, Revision = note.Revision, RevisionId = note.RevisionId, ParentRevisionId = note.ParentRevisionId });
    }

    public NoteFolder? MoveFolder(string folderId, string? parentId)
    {
        var folder = GetFolder(folderId);
        if (folder is null) return null;
        var target = (parentId ?? string.Empty).Trim();
        if (target.Length > 0 && GetFolder(target) is null) return null;
        return SaveFolder(folder with { ParentId = target });
    }

    public bool ReorderNotes(IReadOnlyList<string> orderedIds)
    {
        if (orderedIds is null || orderedIds.Count == 0) return false;
        var change = new Change { Writer = "note-repository" };
        var changed = false;
        for (var i = 0; i < orderedIds.Count; i++)
        {
            var note = GetNote(orderedIds[i]);
            if (note is null) continue;
            var existing = _store.GetRecord(RecordKinds.Note, note.Id);
            if (existing is null || existing.Deleted) continue;
            var updated = note with { SortOrder = i + 1 };
            var bytes = Serialize(updated);
            change.Put.Add(new RecordEntry { Kind = RecordKinds.Note, Id = updated.Id, Payload = bytes });
            change.Expected[new RecordKey(RecordKinds.Note, updated.Id)] = existing.Payload;
            changed = true;
        }
        if (!changed) return false;
        _store.Commit(change);
        return true;
    }

    public NoteMergeApplyResult MergeIncoming(Note remote, IReadOnlyList<NoteRevision>? remoteRevisions = null)
    {
        ArgumentNullException.ThrowIfNull(remote);
        PersistMissingRevisions(remoteRevisions);
        var local = GetNote(remote.Id);
        if (local is null)
        {
            var imported = Save(remote with { Revision = 0, RevisionId = string.Empty, ParentRevisionId = string.Empty });
            return new NoteMergeApplyResult(imported, null, 0, []);
        }
        var localRevisions = ListRevisions(local.Id);
        var incomingRevisions = remoteRevisions ?? ListRevisions(remote.Id);
        var result = NoteMergeService.Merge(local, remote, localRevisions, incomingRevisions);
        var merged = Save(result.Merged);
        Note? conflictCopy = null;
        if (result.ConflictCopy is { } copy)
        {
            var createCopy = copy with
            {
                Id = string.IsNullOrWhiteSpace(copy.Id) || string.Equals(copy.Id, remote.Id, StringComparison.Ordinal) ? string.Empty : copy.Id,
                Revision = 0, RevisionId = string.Empty, ParentRevisionId = string.Empty,
                CreatedAt = string.Empty, UpdatedAt = string.Empty,
            };
            conflictCopy = Save(createCopy);
        }
        return new NoteMergeApplyResult(merged, conflictCopy, result.Conflicts, result.Messages);
    }

    /// <summary>Stores remote revision snapshots that are not present locally (immutable, bounded).</summary>
    public void PersistMissingRevisions(IEnumerable<NoteRevision>? revisions)
    {
        if (revisions is null) return;
        var change = new Change { Writer = "note-repository" };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var revision in revisions)
        {
            if (revision is null || string.IsNullOrWhiteSpace(revision.Id) || string.IsNullOrWhiteSpace(revision.NoteId) || !seen.Add(revision.Id)) continue;
            var existing = _store.GetRecord(RecordKinds.NoteRevision, revision.Id);
            if (existing is { Deleted: false }) continue;
            var bytes = SerializeRevision(revision);
            if (bytes.Length > ConfigLimits.MaxPayload) continue;
            change.Put.Add(new RecordEntry { Kind = RecordKinds.NoteRevision, Id = revision.Id, Payload = bytes });
            change.Expected[new RecordKey(RecordKinds.NoteRevision, revision.Id)] = existing is { Deleted: true } ? existing.Payload : null;
        }
        if (change.Put.Count > 0) _store.Commit(change);
    }

    /// <summary>Full-text + tag/folder search with bounded results.</summary>
    public IReadOnlyList<Note> SearchNotes(string? query, string? folderId = null, bool includeSubfolders = true,
        string? tag = null, int limit = 200)
    {
        var text = (query ?? string.Empty).Trim();
        var tagFilter = (tag ?? string.Empty).Trim().TrimStart('#');
        IEnumerable<Note> source = ListNotes(folderId, includeSubfolders);
        if (tagFilter.Length > 0)
            source = source.Where(note => note.Tags.Any(value => string.Equals(value, tagFilter, StringComparison.OrdinalIgnoreCase)));
        if (text.Length > 0)
            source = source.Where(note =>
                note.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                note.Content.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                note.Tags.Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                note.HostIds.Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                note.HostGroups.Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase)));
        return source.Take(Math.Clamp(limit, 1, 2000)).ToList();
    }

    private bool WouldCreateFolderCycle(string folderId, string parentId)
    {
        var current = parentId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (!string.IsNullOrWhiteSpace(current) && visited.Add(current))
        {
            if (string.Equals(current, folderId, StringComparison.Ordinal)) return true;
            var folder = GetFolder(current);
            if (folder is null) break;
            current = folder.ParentId;
        }
        return false;
    }

    private HashSet<string> CollectFolderTreeIds(string rootFolderId)
    {
        var result = new HashSet<string>(StringComparer.Ordinal) { rootFolderId };
        var folders = ListFolders();
        var queue = new Queue<string>();
        queue.Enqueue(rootFolderId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in folders.Where(folder => string.Equals(folder.ParentId, current, StringComparison.Ordinal)))
                if (result.Add(child.Id)) queue.Enqueue(child.Id);
        }
        return result;
    }

    private static bool SameContent(Note left, Note right) =>
        string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
        string.Equals(left.Content, right.Content, StringComparison.Ordinal) &&
        string.Equals(left.FolderId, right.FolderId, StringComparison.Ordinal) &&
        left.IsPinned == right.IsPinned &&
        left.Tags.SequenceEqual(right.Tags, StringComparer.Ordinal) &&
        left.HostIds.SequenceEqual(right.HostIds, StringComparer.Ordinal) &&
        left.HostGroups.SequenceEqual(right.HostGroups, StringComparer.Ordinal);

    public static string NewFolderId() => "notefolder_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();

    private static DateTimeOffset ParseTime(string? text) =>
        DateTimeOffset.TryParse(text, out var value) ? value : DateTimeOffset.MinValue;
}

public sealed record NoteMergeResult(Note Merged, Note? ConflictCopy, int Conflicts, IReadOnlyList<string> Messages);
public sealed record NoteMergeApplyResult(Note Saved, Note? ConflictCopy, int Conflicts, IReadOnlyList<string> Messages);
