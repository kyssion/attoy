using System.Text.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;
using Attoy.Notes;

namespace Attoy.Sync;

internal sealed record PendingNoteSync(Note Local, Note Remote, NoteMergeResult Result);

/// <summary>
/// Bridges HLC record-level sync with note ancestor-chain merge: prepares merge plans before
/// the store merge, then applies clean merges or saves the losing side as a conflict copy.
/// </summary>
internal static class NoteSyncReconciler
{
    public static IReadOnlyList<PendingNoteSync> Prepare(IRecordStore store, IReadOnlyList<Record> incoming)
    {
        if (incoming.Count == 0) return [];
        var repository = new NoteRepository(store);
        var revisionsByNote = new Dictionary<string, List<NoteRevision>>(StringComparer.Ordinal);
        foreach (var record in incoming)
        {
            if (record.Deleted || record.Kind != RecordKinds.NoteRevision || record.Payload is null) continue;
            try
            {
                var revision = NoteRepository.DeserializeRevision(record.Payload);
                if (string.IsNullOrWhiteSpace(revision.NoteId)) continue;
                if (!revisionsByNote.TryGetValue(revision.NoteId, out var list))
                {
                    list = [];
                    revisionsByNote[revision.NoteId] = list;
                }
                list.Add(revision);
            }
            catch (Exception ex) when (ex is JsonException or NoteValidationException) { }
        }
        var pending = new List<PendingNoteSync>();
        foreach (var record in incoming)
        {
            if (record.Deleted || record.Kind != RecordKinds.Note || record.Payload is null) continue;
            Note remote;
            try { remote = NoteRepository.Deserialize(record.Payload); }
            catch (Exception ex) when (ex is JsonException or NoteValidationException) { continue; }
            if (string.IsNullOrWhiteSpace(remote.Id)) continue;
            var local = repository.GetNote(remote.Id);
            if (local is null || SameContent(local, remote)) continue;
            revisionsByNote.TryGetValue(remote.Id, out var remoteRevisions);
            NoteMergeResult result;
            try
            {
                result = NoteMergeService.Merge(local, remote, repository.ListRevisions(local.Id), remoteRevisions ?? []);
            }
            catch (Exception ex) when (ex is NoteValidationException or ArgumentException or JsonException) { continue; }
            if (result.Conflicts == 0 && SameContent(result.Merged, local) && SameContent(result.Merged, remote)) continue;
            pending.Add(new PendingNoteSync(local, remote, result));
        }
        return pending;
    }

    public static int Apply(IRecordStore store, IReadOnlyList<PendingNoteSync> pending)
    {
        if (pending.Count == 0) return 0;
        var repository = new NoteRepository(store);
        var createdConflicts = 0;
        foreach (var item in pending)
        {
            var stored = repository.GetNote(item.Remote.Id);
            if (stored is null) continue;
            if (item.Result.Conflicts == 0)
            {
                var merged = item.Result.Merged with
                {
                    Id = stored.Id,
                    Revision = 0,
                    RevisionId = string.Empty,
                    ParentRevisionId = string.Empty,
                    SortOrder = stored.SortOrder,
                    CreatedAt = stored.CreatedAt,
                    UpdatedAt = string.Empty,
                };
                if (!SameContent(stored, merged))
                    TrySave(repository, merged);
                continue;
            }
            var storedIsLocal = IsRevision(stored, item.Local) || (string.IsNullOrEmpty(item.Local.RevisionId) && SameContent(stored, item.Local));
            var storedIsRemote = IsRevision(stored, item.Remote) || (string.IsNullOrEmpty(item.Remote.RevisionId) && SameContent(stored, item.Remote));
            Note loser;
            if (storedIsRemote && !storedIsLocal) loser = item.Local;
            else if (storedIsLocal && !storedIsRemote) loser = item.Remote;
            else if (SameContent(stored, item.Remote) && !SameContent(stored, item.Local)) loser = item.Local;
            else loser = item.Remote;

            var winnerWithMergedMetadata = stored with
            {
                Title = item.Result.Merged.Title,
                FolderId = item.Result.Merged.FolderId,
                Tags = item.Result.Merged.Tags,
                HostIds = item.Result.Merged.HostIds,
                HostGroups = item.Result.Merged.HostGroups,
                IsPinned = item.Result.Merged.IsPinned,
                SortOrder = stored.SortOrder,
                CreatedAt = stored.CreatedAt,
                UpdatedAt = string.Empty,
            };
            if (!SameContent(stored, winnerWithMergedMetadata))
            {
                var saved = TrySave(repository, winnerWithMergedMetadata with
                {
                    Revision = 0,
                    RevisionId = string.Empty,
                    ParentRevisionId = string.Empty,
                });
                if (saved is not null) stored = saved;
            }
            var baseTitle = string.IsNullOrWhiteSpace(loser.Title) ? Localization.TCurrent("notes.untitled") : loser.Title.Trim();
            var copyTitle = baseTitle + " " + Localization.TCurrent("i18n.notes.conflict_copy_suffix");
            if (copyTitle.Length > Note.MaxTitleLength) copyTitle = copyTitle[..Note.MaxTitleLength];
            var duplicate = repository.ListNotes().Any(note =>
                !string.Equals(note.Id, stored.Id, StringComparison.Ordinal) &&
                string.Equals(note.Title, copyTitle, StringComparison.Ordinal) &&
                string.Equals(note.Content, loser.Content, StringComparison.Ordinal));
            if (duplicate) continue;
            if (TrySave(repository, new Note
            {
                Title = copyTitle,
                Content = loser.Content,
                FolderId = loser.FolderId,
                Tags = loser.Tags,
                HostIds = loser.HostIds,
                HostGroups = loser.HostGroups,
                IsPinned = loser.IsPinned,
            }) is not null)
                createdConflicts++;
        }
        return createdConflicts;
    }

    private static Note? TrySave(NoteRepository repository, Note note)
    {
        try { return repository.Save(note); }
        catch (Exception ex) when (ex is NoteValidationException or ConfigConflictException or ConfigStoreException or JsonException)
        {
            return null;
        }
    }

    private static bool IsRevision(Note stored, Note candidate) =>
        !string.IsNullOrEmpty(candidate.RevisionId) &&
        string.Equals(stored.RevisionId, candidate.RevisionId, StringComparison.Ordinal);

    private static bool SameContent(Note left, Note right) =>
        string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
        string.Equals(left.Content, right.Content, StringComparison.Ordinal) &&
        string.Equals(left.FolderId, right.FolderId, StringComparison.Ordinal) &&
        left.IsPinned == right.IsPinned &&
        left.Tags.SequenceEqual(right.Tags, StringComparer.Ordinal) &&
        left.HostIds.SequenceEqual(right.HostIds, StringComparer.Ordinal) &&
        left.HostGroups.SequenceEqual(right.HostGroups, StringComparer.Ordinal);
}
