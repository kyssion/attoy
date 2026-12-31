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
    public int Version { get; init; } = CurrentVersion;
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string FolderId { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public bool IsPinned { get; init; }
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;
}

public sealed record NoteFolder
{
    public const int CurrentVersion = 1;
    public int Version { get; init; } = CurrentVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string ParentId { get; init; } = string.Empty;
    public int SortOrder { get; init; }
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
        return errors;
    }

    public static Note Normalize(Note note)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        var tags = note.Tags.Select(tag => tag.Trim()).Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return note with
        {
            Id = string.IsNullOrWhiteSpace(note.Id) ? NewId() : note.Id,
            Title = (note.Title ?? string.Empty).Trim(),
            Content = note.Content ?? string.Empty,
            FolderId = (note.FolderId ?? string.Empty).Trim(),
            Tags = tags,
            CreatedAt = string.IsNullOrWhiteSpace(note.CreatedAt) ? now : note.CreatedAt,
            UpdatedAt = string.IsNullOrWhiteSpace(note.UpdatedAt) ? now : note.UpdatedAt,
        };
    }

    public static string NewId() => "note_" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

/// <summary>Record-backed note repository using the existing note/note-folder record kinds.</summary>
public sealed class NoteRepository
{
    private readonly IRecordStore _store;
    public NoteRepository(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(Note note) => JsonSerializer.SerializeToUtf8Bytes(note, AttoyJson.Options);
    public static Note Deserialize(byte[] payload) => JsonSerializer.Deserialize<Note>(payload, AttoyJson.Options) ?? throw new NoteValidationException([Localization.TCurrent("i18n.notes.record_empty")]);

    public IReadOnlyList<Note> ListNotes()
    {
        var notes = new List<Note>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Deleted || record.Kind != RecordKinds.Note || record.Payload is null) continue;
            try { notes.Add(Deserialize(record.Payload)); }
            catch (Exception ex) when (ex is JsonException or NoteValidationException) { }
        }
        return notes.OrderByDescending(note => note.IsPinned)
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

    public Note Save(Note note)
    {
        var existing = string.IsNullOrWhiteSpace(note.Id) ? null : _store.GetRecord(RecordKinds.Note, note.Id);
        var normalized = NoteValidator.Normalize(note with { UpdatedAt = DateTimeOffset.UtcNow.ToString("O") });
        var errors = NoteValidator.Validate(normalized);
        if (errors.Count > 0) throw new NoteValidationException(errors);
        var change = new Change { Writer = "note-repository" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Note, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Note, normalized.Id)] = existing is { Deleted: false } ? existing.Payload : null;
        _store.Commit(change);
        return normalized;
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var existing = _store.GetRecord(RecordKinds.Note, id);
        if (existing is null || existing.Deleted) return false;
        var change = new Change { Writer = "note-repository" };
        change.Delete.Add(new RecordKey(RecordKinds.Note, id));
        change.Expected[new RecordKey(RecordKinds.Note, id)] = existing.Payload;
        _store.Commit(change);
        return true;
    }

    public NoteFolder SaveFolder(NoteFolder folder)
    {
        var name = (folder.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 128 || name.Any(char.IsControl))
            throw new NoteValidationException([Localization.TCurrent("i18n.notes.folder_name_invalid")]);
        var normalized = folder with
        {
            Id = string.IsNullOrWhiteSpace(folder.Id) ? "notefolder_" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5)).ToLowerInvariant() : folder.Id,
            Name = name,
            ParentId = (folder.ParentId ?? string.Empty).Trim(),
        };
        var existing = _store.GetRecord(RecordKinds.NoteFolder, normalized.Id);
        var change = new Change { Writer = "note-repository" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.NoteFolder, Id = normalized.Id, Payload = JsonSerializer.SerializeToUtf8Bytes(normalized, AttoyJson.Options) });
        change.Expected[new RecordKey(RecordKinds.NoteFolder, normalized.Id)] = existing is { Deleted: false } ? existing.Payload : null;
        _store.Commit(change);
        return normalized;
    }

    private static DateTimeOffset ParseTime(string? text) =>
        DateTimeOffset.TryParse(text, out var value) ? value : DateTimeOffset.MinValue;
}
