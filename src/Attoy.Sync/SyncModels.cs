using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Sync;

[Flags]
public enum SyncScope
{
    None = 0,
    Settings = 1 << 0,
    Hosts = 1 << 1,
    Snippets = 1 << 2,
    Highlights = 1 << 3,
    Triggers = 1 << 4,
    JumpRoutes = 1 << 5,
    Forwards = 1 << 6,
    ProxyProfiles = 1 << 7,
    WorkspaceTemplates = 1 << 8,
    Keychain = 1 << 9,
    Identities = 1 << 10,
    AiProviders = 1 << 11,
    Notes = 1 << 12,
    FileBookmarks = 1 << 13,
    All = Settings | Hosts | Snippets | Highlights | Triggers | JumpRoutes | Forwards |
          ProxyProfiles | WorkspaceTemplates | Keychain | Identities | AiProviders | Notes | FileBookmarks,
}

public static class SyncScopeMapper
{
    /// <summary>Maps a record kind to its sync scope; null means local-only/never synced.</summary>
    public static SyncScope? ScopeForKind(string kind) => kind switch
    {
        RecordKinds.Setting => SyncScope.Settings,
        RecordKinds.Host => SyncScope.Hosts,
        RecordKinds.Snippet => SyncScope.Snippets,
        RecordKinds.Highlight => SyncScope.Highlights,
        RecordKinds.Trigger => SyncScope.Triggers,
        RecordKinds.JumpRoute => SyncScope.JumpRoutes,
        RecordKinds.Forward => SyncScope.Forwards,
        RecordKinds.ProxyProfile => SyncScope.ProxyProfiles,
        RecordKinds.WorkspaceTemplate => SyncScope.WorkspaceTemplates,
        RecordKinds.KeychainEntry => SyncScope.Keychain,
        RecordKinds.Identity or RecordKinds.AutofillRule => SyncScope.Identities,
        RecordKinds.AiProvider => SyncScope.AiProviders,
        RecordKinds.Note or RecordKinds.NoteFolder or RecordKinds.NoteRevision => SyncScope.Notes,
        RecordKinds.FileBookmark => SyncScope.FileBookmarks,
        _ => null,
    };

    public static bool IsIncluded(string kind, SyncScope scopes)
    {
        var scope = ScopeForKind(kind);
        return scope is { } value && (scopes & value) != 0;
    }
}

public sealed record SyncOptions
{
    public SyncScope Scopes { get; init; } = SyncScope.All;
    public BackupKdfOptions Kdf { get; init; } = new();
}

public sealed record SyncRemoteState(string? ETag, byte[]? Payload);

public sealed record SyncPushResult(bool Success, bool Conflict, string? ETag, string? Error)
{
    public static SyncPushResult Ok(string? etag) => new(true, false, etag, null);
    public static SyncPushResult ConflictResult(string? error = null) => new(false, true, null, error ?? Localization.TCurrent("i18n.sync.remote_updated_elsewhere"));
    public static SyncPushResult Failed(string error) => new(false, false, null, error);
}

public interface ISyncBackend
{
    string Id { get; }
    Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default);
    Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload, CancellationToken cancellationToken = default);
}

public interface ISyncConnectableBackend : ISyncBackend
{
    Task<string> TestAsync(CancellationToken cancellationToken = default);
}

public sealed record SyncResult(
    int Pulled,
    int Applied,
    int Refused,
    int Pushed,
    bool Conflict,
    string? Error)
{
    public bool Success => Error is null;
    /// <summary>Number of new note conflict-copy records created while reconciling incoming note edits.</summary>
    public int NoteConflicts { get; init; }
}

public sealed class SyncBackendException : Exception
{
    public SyncBackendException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Record-level encrypted sync engine. See docs/adr/ADR-002-sync-record-scope.md.
/// </summary>
public sealed class SyncService
{
    public const string Format = "attoy-sync";
    private readonly IRecordStore _store;
    private readonly ISyncBackend _backend;
    private readonly string _password;
    private readonly SyncOptions _options;

    public SyncService(IRecordStore store, ISyncBackend backend, string password, SyncOptions? options = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        if (string.IsNullOrEmpty(password)) throw new BackupException(Localization.TCurrent("i18n.sync.password_required"));
        _password = password;
        _options = options ?? new SyncOptions();
    }

    public async Task<SyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        var pulled = 0;
        var applied = 0;
        var refused = 0;
        var noteConflicts = 0;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remote = await _backend.FetchAsync(cancellationToken).ConfigureAwait(false);
            var remoteRecords = new List<BackupRecord>();
            if (remote?.Payload is { Length: > 0 } remotePayload)
            {
                var plaintext = EnvelopeCodec.Decrypt(remotePayload, _password, Format);
                var payload = BackupService.ParsePayload(plaintext);
                remoteRecords = payload.Records;
                var records = payload.Records
                    .Where(r => SyncScopeMapper.IsIncluded(r.Kind, _options.Scopes))
                    .Select(r => new Record
                    {
                        Kind = r.Kind,
                        Id = r.Id,
                        Stamp = new Stamp(r.Stamp),
                        Deleted = r.Deleted,
                        Payload = r.Deleted ? null : r.Payload,
                    }).ToList();
                pulled = records.Count;
                if (records.Count > 0)
                {
                    var pendingNotes = NoteSyncReconciler.Prepare(_store, records);
                    var merge = _store.Merge(records);
                    applied += merge.Applied.Count;
                    refused += merge.Refused;
                    noteConflicts += NoteSyncReconciler.Apply(_store, pendingNotes);
                }
            }

            var localRecords = _store.Records()
                .Where(r => SyncScopeMapper.IsIncluded(r.Kind, _options.Scopes))
                .Select(r => new BackupRecord
                {
                    Kind = r.Kind,
                    Id = r.Id,
                    Stamp = r.Stamp.Value,
                    Deleted = r.Deleted,
                    Payload = r.Deleted ? null : r.Payload,
                }).ToList();
            // Preserve remote records outside the enabled scopes so a device with a
            // narrower sync scope never drops other categories from the shared blob.
            var preserved = remoteRecords
                .Where(r => !SyncScopeMapper.IsIncluded(r.Kind, _options.Scopes))
                .ToList();
            var outgoing = new BackupPayload
            {
                Format = BackupService.PayloadFormat,
                SchemaVersion = BackupService.PayloadSchemaVersion,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                CreatedByDevice = _store.Device,
                AppVersion = typeof(SyncService).Assembly.GetName().Version?.ToString() ?? "unknown",
                Records = localRecords.Concat(preserved).ToList(),
            };
            var plaintextOut = BackupService.SerializePayload(outgoing);
            var encrypted = EnvelopeCodec.Encrypt(plaintextOut, _password, Format, _options.Kdf);
            var push = await _backend.PushAsync(remote, encrypted, cancellationToken).ConfigureAwait(false);
            if (push.Success)
                return new SyncResult(pulled, applied, refused, localRecords.Count, false, null) { NoteConflicts = noteConflicts };
            if (push.Conflict && attempt == 0) continue;
            return new SyncResult(pulled, applied, refused, 0, push.Conflict, push.Error ?? Localization.TCurrent("i18n.sync.push_failed")) { NoteConflicts = noteConflicts };
        }
        return new SyncResult(pulled, applied, refused, 0, true, Localization.TCurrent("i18n.sync.conflict_retry_failed")) { NoteConflicts = noteConflicts };
    }
}
