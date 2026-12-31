using System.Security.Cryptography;
using System.Text.Json;
using Attoy.App.ViewModels;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.App.Services;

/// <summary>One persisted finished transfer shown in the transfer center history.</summary>
public sealed record TransferHistoryEntry
{
    public string Id { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public TransferDirection Direction { get; init; }
    public string Name { get; init; } = string.Empty;
    public string SourcePath { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public TransferState State { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public bool IsFolder { get; init; }
    public int FileCount { get; init; }
    public int CompletedFiles { get; init; }

    public string DirectionText => Direction == TransferDirection.Upload ? Localization.TCurrent("i18n.service.transfer_history.upload") : Localization.TCurrent("i18n.service.transfer_history.download");
    public string StateText => State switch
    {
        TransferState.Completed => Localization.TCurrent("i18n.service.transfer_history.state_completed"),
        TransferState.Failed => Localization.TCurrent("i18n.service.transfer_history.state_failed"),
        TransferState.Cancelled => Localization.TCurrent("i18n.service.transfer_history.state_cancelled"),
        TransferState.Skipped => Localization.TCurrent("i18n.service.transfer_history.state_skipped"),
        TransferState.Paused => Localization.TCurrent("i18n.service.transfer_history.state_paused"),
        TransferState.Running => Localization.TCurrent("i18n.service.transfer_history.state_running"),
        _ => Localization.TCurrent("i18n.service.transfer_history.state_waiting"),
    };
    public string TimeText => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string SizeText => TransferItem.FormatBytes(TotalBytes);
    public string FileCountText => IsFolder && FileCount > 0 ? Localization.FormatCurrent("i18n.service.transfer_history.file_count", CompletedFiles, FileCount) : string.Empty;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool IsFailed => State == TransferState.Failed;
    public string PathText => string.IsNullOrWhiteSpace(TargetPath) ? SourcePath : TargetPath;
}

/// <summary>Persists finished transfer history in the local (non-synced) config store.</summary>
public sealed class TransferHistoryStore
{
    public const string LocalKey = "transfer.history";
    public const int MaxEntries = 500;

    private readonly IRecordStore? _store;
    private readonly object _gate = new();
    private readonly List<TransferHistoryEntry> _entries;

    public TransferHistoryStore(IRecordStore? store = null)
    {
        _store = store;
        _entries = Load();
    }

    public event Action? Changed;

    public IReadOnlyList<TransferHistoryEntry> List()
    {
        lock (_gate) return _entries.ToList();
    }

    public TransferHistoryEntry Record(TransferItem item, TransferState state)
    {
        ArgumentNullException.ThrowIfNull(item);
        var entry = new TransferHistoryEntry
        {
            Id = "transfer_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            Timestamp = DateTimeOffset.UtcNow,
            Direction = item.Direction,
            Name = item.Name,
            SourcePath = item.SourcePath,
            TargetPath = item.TargetPath,
            TotalBytes = item.TotalBytes,
            State = state,
            ErrorMessage = item.ErrorMessage ?? string.Empty,
            IsFolder = item.IsFolder,
            FileCount = item.FileCount,
            CompletedFiles = state == TransferState.Completed && item.FileCount > 0
                ? item.FileCount
                : item.CompletedFiles,
        };
        Add(entry);
        return entry;
    }

    public void Add(TransferHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalized = string.IsNullOrWhiteSpace(entry.Id)
            ? entry with { Id = "transfer_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() }
            : entry;
        lock (_gate)
        {
            _entries.Insert(0, normalized);
            _entries.Sort((a, b) =>
            {
                var order = b.Timestamp.CompareTo(a.Timestamp);
                return order != 0 ? order : string.CompareOrdinal(b.Id, a.Id);
            });
            if (_entries.Count > MaxEntries)
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            PersistLocked();
        }
        Changed?.Invoke();
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var removed = false;
        lock (_gate)
        {
            removed = _entries.RemoveAll(item => string.Equals(item.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) PersistLocked();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    public void Clear()
    {
        var hadEntries = false;
        lock (_gate)
        {
            hadEntries = _entries.Count > 0;
            _entries.Clear();
            PersistLocked();
        }
        if (hadEntries) Changed?.Invoke();
    }

    private List<TransferHistoryEntry> Load()
    {
        if (_store is null) return [];
        try
        {
            var bytes = _store.GetLocal(LocalKey);
            if (bytes is null || bytes.Length == 0) return [];
            var parsed = JsonSerializer.Deserialize<List<TransferHistoryEntry>>(bytes, AttoyJson.Options);
            if (parsed is null) return [];
            var entries = parsed
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Id))
                .OrderByDescending(item => item.Timestamp)
                .Take(MaxEntries)
                .ToList();
            return entries;
        }
        catch (Exception)
        {
            return [];
        }
    }

    private void PersistLocked()
    {
        if (_store is null) return;
        var change = new Change { Writer = "transfer-history" };
        change.Local[LocalKey] = JsonSerializer.SerializeToUtf8Bytes(_entries, AttoyJson.Options);
        _store.Commit(change);
    }
}
