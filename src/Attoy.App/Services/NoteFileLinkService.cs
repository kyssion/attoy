using System.Security.Cryptography;
using System.Text;
using Attoy.Notes;

namespace Attoy.App.Services;

public sealed record NoteFileSyncResult(
    bool Success,
    string Status,
    string Message,
    Note? Note = null,
    Note? ConflictCopy = null,
    string Path = "");

public sealed record NoteFolderSyncResult(
    bool Success,
    string Status,
    string Message,
    int Pushed,
    int Pulled,
    int Conflicts,
    int Created,
    IReadOnlyList<NoteFileSyncResult> Results);

/// <summary>
/// Bidirectional local Markdown file/folder sync with content fingerprints, UTF-8 BOM/newline
/// preservation, atomic replacement and conflict copies. Link metadata lives only in the local
/// device store so paths never enter sync or backups.
/// </summary>
public sealed class NoteFileLinkService
{
    public const string StatusSynced = "synced";
    public const string StatusUnchanged = "unchanged";
    public const string StatusPulled = "pulled";
    public const string StatusPushed = "pushed";
    public const string StatusFileConflict = "file_conflict";
    public const string StatusFileMissing = "file_missing";
    public const string StatusNoteMissing = "note_missing";
    public const string StatusNotLinked = "not_linked";
    public const string StatusInvalid = "invalid";
    public const string StatusTooLarge = "too_large";
    public const string StatusError = "error";
    public const int MaxMarkdownBytes = 1024 * 1024;

    private readonly NoteRepository _repository;
    private readonly NoteLocalStateStore _local;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public NoteFileLinkService(NoteRepository repository, NoteLocalStateStore? local = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _local = local ?? new NoteLocalStateStore(repository.Store);
    }

    public NoteLocalStateStore LocalState => _local;
    public NoteLocalFileLink? GetLink(string noteId) => _local.GetLink(noteId);
    public NoteLocalFileLink? GetFolderLink(string folderId) => _local.GetFolderLink(folderId);

    public NoteFileSyncResult LinkFile(string noteId, string path, bool preferDisk = true)
    {
        var note = _repository.GetNote(noteId);
        if (note is null) return new NoteFileSyncResult(false, StatusNoteMissing, Localization.TCurrent("notes.link.note_missing"), Path: path);
        return LinkFileCore(note, path, preferDisk);
    }

    private NoteFileSyncResult LinkFileCore(Note note, string path, bool preferDisk)
    {
        var fullPath = NormalizePath(path);
        if (fullPath.Length == 0)
            return new NoteFileSyncResult(false, StatusInvalid, Localization.TCurrent("notes.link.path_invalid"));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            if (File.Exists(fullPath))
            {
                var read = ReadDiskFile(fullPath);
                if (!read.Success) return new NoteFileSyncResult(false, read.Status, read.Message, Path: fullPath);
                var current = note;
                if (preferDisk && !string.Equals(NormalizeText(current.Content), read.NormalizedText, StringComparison.Ordinal))
                {
                    var updated = _repository.Save(current with { Content = read.NormalizedText });
                    current = updated;
                }
                var link = new NoteLocalFileLink
                {
                    NoteId = current.Id,
                    Path = fullPath,
                    BaselineDiskFingerprint = read.RawFingerprint,
                    BaselineNoteFingerprint = NoteFingerprint(current.Content),
                    HasUtf8Bom = read.HasUtf8Bom,
                    NewLine = read.NewLine,
                    LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
                };
                _local.SaveLink(link);
                return new NoteFileSyncResult(true, StatusSynced, Localization.FormatCurrent("notes.link.linked_format", fullPath), current, Path: fullPath);
            }
            var missingLink = new NoteLocalFileLink
            {
                NoteId = note.Id,
                Path = fullPath,
                BaselineDiskFingerprint = string.Empty,
                BaselineNoteFingerprint = NoteFingerprint(note.Content),
                HasUtf8Bom = false,
                NewLine = "\n",
                LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            _local.SaveLink(missingLink);
            return new NoteFileSyncResult(true, StatusSynced, Localization.FormatCurrent("notes.link.linked_format", fullPath), note, Path: fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new NoteFileSyncResult(false, StatusInvalid, ex.Message, Path: fullPath);
        }
    }

    public void UnlinkFile(string noteId) => _local.DeleteLink(noteId);

    public NoteFileSyncResult SyncNote(string noteId)
    {
        var link = _local.GetLink(noteId);
        if (link is null)
            return new NoteFileSyncResult(false, StatusNotLinked, Localization.TCurrent("notes.link.not_linked"));
        var note = _repository.GetNote(noteId);
        if (note is null)
            return new NoteFileSyncResult(false, StatusNoteMissing, Localization.TCurrent("notes.link.note_missing"), Path: link.Path);
        return SyncCore(note, link);
    }

    private NoteFileSyncResult SyncCore(Note note, NoteLocalFileLink link)
    {
        var path = link.Path;
        try
        {
            var noteNormalized = NormalizeText(note.Content);
            var noteHash = NoteFingerprint(note.Content);
            if (!File.Exists(path))
            {
                var bytes = EncodeMarkdown(noteNormalized, link.HasUtf8Bom, link.NewLine);
                WriteAtomic(path, bytes);
                var newHash = DiskFingerprint(bytes);
                _local.SaveLink(link with
                {
                    BaselineDiskFingerprint = newHash,
                    BaselineNoteFingerprint = noteHash,
                    LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
                });
                return new NoteFileSyncResult(true, StatusPushed, Localization.FormatCurrent("notes.link.pushed_format", path), note, Path: path);
            }
            var disk = ReadDiskFile(path);
            if (!disk.Success)
                return new NoteFileSyncResult(false, disk.Status, disk.Message, note, Path: path);
            var diskHash = disk.RawFingerprint;
            var baselineEmpty = string.IsNullOrEmpty(link.BaselineDiskFingerprint);
            var diskChanged = !baselineEmpty && !string.Equals(link.BaselineDiskFingerprint, diskHash, StringComparison.Ordinal);
            var noteChanged = !string.IsNullOrEmpty(link.BaselineNoteFingerprint) &&
                              !string.Equals(link.BaselineNoteFingerprint, noteHash, StringComparison.Ordinal);
            if (baselineEmpty)
            {
                if (!string.Equals(noteNormalized, disk.NormalizedText, StringComparison.Ordinal))
                {
                    // Existing file with no baseline: treat as external source, import into the note.
                    var imported = _repository.Save(note with { Content = disk.NormalizedText });
                    UpdateBaseline(link, imported, disk);
                    return new NoteFileSyncResult(true, StatusPulled, Localization.FormatCurrent("notes.link.pulled_format", path), imported, Path: path);
                }
                UpdateBaseline(link, note, disk);
                return new NoteFileSyncResult(true, StatusSynced, Localization.TCurrent("notes.link.unchanged"), note, Path: path);
            }
            if (!diskChanged && !noteChanged)
                return new NoteFileSyncResult(true, StatusUnchanged, Localization.TCurrent("notes.link.unchanged"), note, Path: path);
            if (diskChanged && !noteChanged)
            {
                if (string.Equals(noteNormalized, disk.NormalizedText, StringComparison.Ordinal))
                {
                    UpdateBaseline(link, note, disk);
                    return new NoteFileSyncResult(true, StatusSynced, Localization.TCurrent("notes.link.unchanged"), note, Path: path);
                }
                var pulled = _repository.Save(note with { Content = disk.NormalizedText });
                UpdateBaseline(link, pulled, disk);
                return new NoteFileSyncResult(true, StatusPulled, Localization.FormatCurrent("notes.link.pulled_format", path), pulled, Path: path);
            }
            if (!diskChanged && noteChanged)
            {
                var bytes = EncodeMarkdown(noteNormalized, link.HasUtf8Bom, link.NewLine);
                WriteAtomic(path, bytes);
                _local.SaveLink(link with
                {
                    BaselineDiskFingerprint = DiskFingerprint(bytes),
                    BaselineNoteFingerprint = noteHash,
                    LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
                });
                return new NoteFileSyncResult(true, StatusPushed, Localization.FormatCurrent("notes.link.pushed_format", path), note, Path: path);
            }
            // Both sides changed concurrently.
            if (string.Equals(noteNormalized, disk.NormalizedText, StringComparison.Ordinal))
            {
                UpdateBaseline(link, note, disk);
                return new NoteFileSyncResult(true, StatusSynced, Localization.TCurrent("notes.link.unchanged"), note, Path: path);
            }
            var conflictCopy = _repository.Save(new Note
            {
                Title = TruncateTitle(note.Title + " " + Localization.TCurrent("i18n.notes.conflict_copy_suffix")),
                Content = note.Content,
                FolderId = note.FolderId,
                Tags = note.Tags,
                HostIds = note.HostIds,
                HostGroups = note.HostGroups,
            });
            var resolved = _repository.Save(note with { Content = disk.NormalizedText });
            UpdateBaseline(link, resolved, disk);
            return new NoteFileSyncResult(true, StatusFileConflict,
                Localization.FormatCurrent("notes.link.file_conflict_format", path, conflictCopy.Title),
                resolved, conflictCopy, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or NoteValidationException)
        {
            return new NoteFileSyncResult(false, StatusError, ex.Message, note, Path: path);
        }
    }

    private void UpdateBaseline(NoteLocalFileLink link, Note note, DiskReadResult disk)
    {
        _local.SaveLink(link with
        {
            BaselineDiskFingerprint = disk.RawFingerprint,
            BaselineNoteFingerprint = NoteFingerprint(note.Content),
            HasUtf8Bom = disk.HasUtf8Bom,
            NewLine = disk.NewLine,
            LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
        });
    }

    public NoteFolderSyncResult LinkFolder(string folderId, string directory)
    {
        var folder = _repository.GetFolder(folderId);
        if (folder is null)
            return new NoteFolderSyncResult(false, StatusInvalid, Localization.TCurrent("notes.link.folder_missing"), 0, 0, 0, 0, []);
        var fullPath = NormalizePath(directory);
        if (fullPath.Length == 0)
            return new NoteFolderSyncResult(false, StatusInvalid, Localization.TCurrent("notes.link.path_invalid"), 0, 0, 0, 0, []);
        try { Directory.CreateDirectory(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new NoteFolderSyncResult(false, StatusInvalid, ex.Message, 0, 0, 0, 0, []);
        }
        _local.SaveFolderLink(new NoteLocalFileLink
        {
            NoteId = folder.Id,
            Path = fullPath,
            IsFolder = true,
            NewLine = "\n",
            LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
        });
        return new NoteFolderSyncResult(true, StatusSynced, Localization.FormatCurrent("notes.link.folder_linked_format", fullPath), 0, 0, 0, 0, []);
    }

    public NoteFolderSyncResult SyncFolder(string folderId)
    {
        var link = _local.GetFolderLink(folderId);
        if (link is null)
            return new NoteFolderSyncResult(false, StatusNotLinked, Localization.TCurrent("notes.link.folder_not_linked"), 0, 0, 0, 0, []);
        if (_repository.GetFolder(folderId) is null)
            return new NoteFolderSyncResult(false, StatusInvalid, Localization.TCurrent("notes.link.folder_missing"), 0, 0, 0, 0, []);
        var directory = link.Path;
        try { Directory.CreateDirectory(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new NoteFolderSyncResult(false, StatusInvalid, ex.Message, 0, 0, 0, 0, []);
        }
        var results = new List<NoteFileSyncResult>();
        var mappedPaths = new HashSet<string>(PathComparer);
        var notes = _repository.ListNotes(folderId, includeSubfolders: true);
        foreach (var note in notes)
        {
            var existing = _local.GetLink(note.Id);
            if (existing is not null)
            {
                mappedPaths.Add(Path.GetFullPath(existing.Path));
                results.Add(SyncNote(note.Id));
                continue;
            }
            var path = BuildUniqueFolderPath(directory, note, mappedPaths);
            mappedPaths.Add(path);
            var linked = LinkFileCore(note, path, preferDisk: File.Exists(path));
            if (!linked.Success)
            {
                results.Add(linked);
                continue;
            }
            results.Add(SyncCore(linked.Note ?? note, _local.GetLink(note.Id)!));
        }
        var created = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly).OrderBy(path => path, StringComparer.Ordinal))
        {
            var full = Path.GetFullPath(file);
            if (mappedPaths.Contains(full)) continue;
            var fileName = Path.GetFileName(full);
            if (fileName.StartsWith('.')) continue;
            if (new FileInfo(full).Length > MaxMarkdownBytes) continue;
            var disk = ReadDiskFile(full);
            if (!disk.Success) continue;
            var note = _repository.Save(new Note
            {
                Title = TitleFromMarkdown(fileName, disk.NormalizedText),
                Content = disk.NormalizedText,
                FolderId = folderId,
            });
            var noteLink = new NoteLocalFileLink
            {
                NoteId = note.Id,
                Path = full,
                BaselineDiskFingerprint = disk.RawFingerprint,
                BaselineNoteFingerprint = NoteFingerprint(note.Content),
                HasUtf8Bom = disk.HasUtf8Bom,
                NewLine = disk.NewLine,
                LastSyncedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            _local.SaveLink(noteLink);
            mappedPaths.Add(full);
            created++;
            results.Add(new NoteFileSyncResult(true, StatusPulled, Localization.FormatCurrent("notes.link.pulled_format", full), note, Path: full));
        }
        var conflicts = results.Count(result => result.Status == StatusFileConflict);
        var failed = results.Any(result => !result.Success);
        var status = conflicts > 0 ? StatusFileConflict : failed ? StatusError : StatusSynced;
        var message = Localization.FormatCurrent("notes.link.folder_sync_format", results.Count(r => r.Status == StatusPushed), results.Count(r => r.Status == StatusPulled), conflicts, created);
        return new NoteFolderSyncResult(!failed, status, message,
            results.Count(r => r.Status == StatusPushed), results.Count(r => r.Status == StatusPulled), conflicts, created, results);
    }

    public IReadOnlyList<NoteFileSyncResult> SyncAllLinked()
    {
        var results = new List<NoteFileSyncResult>();
        foreach (var link in _local.ListLinks())
            results.Add(SyncNote(link.NoteId));
        return results;
    }

    private string BuildUniqueFolderPath(string directory, Note note, HashSet<string> mappedPaths)
    {
        var baseName = SanitizeFileName(note.Title);
        if (baseName.Length == 0) baseName = note.Id;
        var candidate = Path.GetFullPath(Path.Combine(directory, baseName + ".md"));
        var suffix = 2;
        while (mappedPaths.Contains(candidate))
        {
            candidate = Path.GetFullPath(Path.Combine(directory, $"{baseName}-{suffix}.md"));
            suffix++;
        }
        return candidate;
    }

    public static string SanitizeFileName(string? title)
    {
        var raw = (title ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsControl(ch) || invalid.Contains(ch)) builder.Append('_');
            else builder.Append(ch);
        }
        var clean = builder.ToString().Trim().TrimEnd('.', ' ');
        while (clean.StartsWith('.')) clean = clean[1..];
        if (clean.Length > 80) clean = clean[..80].TrimEnd('.', ' ');
        return clean;
    }

    private static string TitleFromMarkdown(string fileName, string content)
    {
        foreach (var line in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                var heading = trimmed[2..].Trim();
                if (heading.Length is > 0 and <= Note.MaxTitleLength && !heading.Any(char.IsControl)) return heading;
            }
            if (trimmed.Length > 0) break;
        }
        var title = Path.GetFileNameWithoutExtension(fileName).Trim();
        if (title.Length == 0) title = Localization.TCurrent("notes.untitled");
        return title.Length > Note.MaxTitleLength ? title[..Note.MaxTitleLength] : title;
    }

    private static string TruncateTitle(string title) =>
        title.Length <= Note.MaxTitleLength ? title : title[..Note.MaxTitleLength];

    public static string NormalizeText(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

    public static string NoteFingerprint(string? content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeText(content)))).ToLowerInvariant();

    private static string DiskFingerprint(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] EncodeMarkdown(string normalizedText, bool hasBom, string newLine)
    {
        var newline = newLine is "\r\n" or "\r" ? newLine : "\n";
        var text = newline == "\n" ? normalizedText : normalizedText.Replace("\n", newline);
        var body = StrictUtf8.GetBytes(text);
        if (!hasBom) return body;
        var result = new byte[body.Length + 3];
        result[0] = 0xEF; result[1] = 0xBB; result[2] = 0xBF;
        Buffer.BlockCopy(body, 0, result, 3, body.Length);
        return result;
    }

    private sealed record DiskReadResult(bool Success, string Status, string Message, string NormalizedText,
        string RawFingerprint, bool HasUtf8Bom, string NewLine);

    private static DiskReadResult ReadDiskFile(string path)
    {
        if (!File.Exists(path))
            return new DiskReadResult(false, StatusFileMissing, Localization.TCurrent("notes.link.file_missing"), string.Empty, string.Empty, false, "\n");
        var info = new FileInfo(path);
        if (info.Length > MaxMarkdownBytes)
            return new DiskReadResult(false, StatusTooLarge, Localization.TCurrent("notes.link.file_too_large"), string.Empty, string.Empty, false, "\n");
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > MaxMarkdownBytes)
            return new DiskReadResult(false, StatusTooLarge, Localization.TCurrent("notes.link.file_too_large"), string.Empty, string.Empty, false, "\n");
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var offset = hasBom ? 3 : 0;
        string text;
        try { text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset); }
        catch (DecoderFallbackException)
        {
            return new DiskReadResult(false, StatusInvalid, Localization.TCurrent("notes.link.file_invalid_utf8"), string.Empty, string.Empty, false, "\n");
        }
        if (text.IndexOf('\0') >= 0)
            return new DiskReadResult(false, StatusInvalid, Localization.TCurrent("notes.link.file_binary"), string.Empty, string.Empty, false, "\n");
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\r') ? "\r" : "\n";
        return new DiskReadResult(true, StatusSynced, string.Empty, NormalizeText(text),
            DiskFingerprint(bytes), hasBom, newLine);
    }

    public static void WriteAtomic(string path, byte[] bytes)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory)) throw new IOException("missing directory");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "." + Path.GetFileName(fullPath) + ".attoy-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!OperatingSystem.IsWindows() && File.Exists(fullPath))
            {
                try { File.SetUnixFileMode(temp, File.GetUnixFileMode(fullPath)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
            }
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    private static string NormalizePath(string? path)
    {
        var value = (path ?? string.Empty).Trim();
        if (value.Length == 0 || value.Any(char.IsControl)) return string.Empty;
        try
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(value));
            if (full.Length == 0 || full == Path.GetPathRoot(full)) return string.Empty;
            return full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return string.Empty;
        }
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
