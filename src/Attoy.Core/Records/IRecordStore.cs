namespace Attoy.Core.Records;

/// <summary>
/// Storage contract for the record-based configuration database.
/// Implementations are safe for concurrent use within one process.
/// </summary>
public interface IRecordStore : IDisposable
{
    string Device { get; }
    int Format { get; }

    /// <summary>Live records and this device's local values.</summary>
    StoreLoadResult Load();

    /// <summary>Every record, tombstones included (what a device sends to others).</summary>
    IReadOnlyList<Record> Records();

    Record? GetRecord(string kind, string id);
    byte[]? GetLocal(string key);

    int Commit(Change change);

    /// <summary>Like <see cref="Commit"/>, but keeps a recovery copy before replacing data.</summary>
    int Restore(Change change);

    /// <summary>
    /// Restores records with their original HLC stamps (used by encrypted backups),
    /// keeping a recovery copy before replacing data.
    /// </summary>
    int RestoreRecords(IReadOnlyList<Record> records);

    MergeResult Merge(IReadOnlyList<Record> received);
    int Prune(TimeSpan keep);
    bool Acceptable(Stamp stamp);
    void Observe(params Stamp[] stamps);
    Stamp NextStamp();
    long DataVersion();
}
