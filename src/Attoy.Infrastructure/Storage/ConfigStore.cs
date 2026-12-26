using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Attoy.Core.Records;
using Microsoft.Data.Sqlite;

namespace Attoy.Infrastructure.Storage;

/// <summary>
/// SQLite-backed configuration record store.
/// Schema matches Motty's configstore v1 (records / local / meta, WITHOUT ROWID),
/// including the fixed-width hybrid logical clock stamp format, so records can
/// be compared across devices and imported without translation.
/// </summary>
public sealed class ConfigStore : IRecordStore
{
    public const int SchemaVersion = 1;
    private const string MigrationV1 = """
        CREATE TABLE records (
            kind    TEXT NOT NULL,
            id      TEXT NOT NULL,
            stamp   TEXT NOT NULL,
            deleted INTEGER NOT NULL DEFAULT 0,
            payload BLOB,
            PRIMARY KEY (kind, id)
        ) WITHOUT ROWID;
        CREATE TABLE local (
            key   TEXT PRIMARY KEY,
            value BLOB NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE meta (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) WITHOUT ROWID;
        """;

    private static readonly object RegistryLock = new();
    private static readonly Dictionary<string, SharedStore> Registry = new(StringComparer.Ordinal);

    private sealed class SharedStore
    {
        public required ConfigStore Store { get; init; }
        public int Holders { get; set; }
    }

    private readonly object _gate = new();
    private readonly SqliteConnection _db;
    private readonly string _path;
    private readonly TimeProvider _time;
    private HybridLogicalClock _clock;
    private string? _sharedKey;
    private bool _disposed;

    /// <summary>Raised after a local commit/restore changes records (not after Merge from sync).</summary>
    public event Action? Changed;

    private ConfigStore(string path, SqliteConnection db, int format, TimeProvider time)
    {
        _path = path;
        _db = db;
        _time = time;
        Format = format;
        _clock = OpenAndMigrate(format);
    }

    /// <summary>Opens (creating if needed) a store at <paramref name="path"/>.</summary>
    public static ConfigStore Open(string path, int format = 1, TimeProvider? time = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
        time ??= TimeProvider.System;
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var connection = CreateConnection(full);
        try
        {
            var store = new ConfigStore(full, connection, format, time);
            return store;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens the store, sharing one instance per file path within this process
    /// so two windows never issue the same stamp. Each caller disposes its handle.
    /// </summary>
    public static ConfigStore OpenShared(string path, int format = 1, TimeProvider? time = null)
    {
        var full = Path.GetFullPath(path);
        lock (RegistryLock)
        {
            if (Registry.TryGetValue(full, out var shared))
            {
                if (shared.Store.Format != format)
                    throw new ConfigStoreException("config store: opened with another format");
                shared.Holders++;
                return shared.Store;
            }
            var store = Open(full, format, time);
            store._sharedKey = full;
            Registry[full] = new SharedStore { Store = store, Holders = 1 };
            return store;
        }
    }

    private static SqliteConnection CreateConnection(string fullPath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        var conn = new SqliteConnection(builder.ToString());
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private HybridLogicalClock OpenAndMigrate(int format)
    {
        var schema = Convert.ToInt32(Scalar("PRAGMA user_version"));
        if (schema > SchemaVersion)
            throw new ConfigTooNewException($"config store: schema {schema} is newer than supported {SchemaVersion}");
        if (schema < SchemaVersion)
        {
            using var tx = _db.BeginTransaction();
            using (var create = _db.CreateCommand())
            {
                create.Transaction = tx;
                create.CommandText = MigrationV1;
                create.ExecuteNonQuery();
            }
            using (var version = _db.CreateCommand())
            {
                version.Transaction = tx;
                version.CommandText = $"PRAGMA user_version={SchemaVersion}";
                version.ExecuteNonQuery();
            }
            tx.Commit();
        }

        var storedFormatText = MetaValue("format");
        if (storedFormatText is not null)
        {
            if (!int.TryParse(storedFormatText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var storedFormat))
                throw new ConfigStoreException("config store: invalid format number");
            if (storedFormat > format)
                throw new ConfigTooNewException($"config store: format {storedFormat} is newer than supported {format}");
        }
        else
        {
            SetMeta("format", format.ToString(CultureInfo.InvariantCulture));
        }

        var device = MetaValue("device");
        if (string.IsNullOrEmpty(device))
        {
            device = Convert.ToHexString(RandomNumberGenerator.GetBytes(Stamp.DeviceDigits / 2)).ToLowerInvariant();
            SetMeta("device", device);
        }
        if (device.Length != Stamp.DeviceDigits)
            throw new ConfigStoreException("config store: invalid device id");

        var clock = new HybridLogicalClock(device);
        clock.Load(MetaValue("clock"));
        return clock;
    }

    public string Device => _clock.Device;

    public int Format { get; }

    private DateTimeOffset Now() => _time.GetUtcNow();

    public StoreLoadResult Load()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var records = new List<Record>();
            using (var cmd = _db.CreateCommand())
            {
                cmd.CommandText = "SELECT kind,id,stamp,deleted,payload FROM records WHERE deleted=0 ORDER BY kind,id";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    records.Add(new Record
                    {
                        Kind = reader.GetString(0),
                        Id = reader.GetString(1),
                        Stamp = new Stamp(reader.GetString(2)),
                        Deleted = false,
                        Payload = reader.IsDBNull(4) ? null : (byte[])reader.GetValue(4),
                    });
                }
            }
            var local = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            using (var cmd = _db.CreateCommand())
            {
                cmd.CommandText = "SELECT key,value FROM local";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    local[reader.GetString(0)] = (byte[])reader.GetValue(1);
            }
            return new StoreLoadResult(records, local);
        }
    }

    public IReadOnlyList<Record> Records()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var records = new List<Record>();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT kind,id,stamp,deleted,payload FROM records ORDER BY kind,id";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                records.Add(new Record
                {
                    Kind = reader.GetString(0),
                    Id = reader.GetString(1),
                    Stamp = new Stamp(reader.GetString(2)),
                    Deleted = reader.GetInt64(3) != 0,
                    Payload = reader.IsDBNull(4) ? null : (byte[])reader.GetValue(4),
                });
            }
            return records;
        }
    }

    public Record? GetRecord(string kind, string id)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var row = ReadExisting(_db, null, kind, id);
            return row is null ? null : new Record
            {
                Kind = kind,
                Id = id,
                Stamp = row.Value.Stamp,
                Deleted = row.Value.Deleted,
                Payload = row.Value.Payload,
            };
        }
    }

    public byte[]? GetLocal(string key)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT value FROM local WHERE key=@key";
            cmd.Parameters.AddWithValue("@key", key);
            var value = cmd.ExecuteScalar();
            return value is null or DBNull ? null : (byte[])value;
        }
    }

    public int Commit(Change change) => CommitCore(change, restore: false);

    public int Restore(Change change) => CommitCore(change, restore: true);

    public int RestoreRecords(IReadOnlyList<Record> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (_gate)
        {
            ThrowIfDisposed();
            foreach (var record in records)
            {
                if (!ConfigLimits.ValidName(record.Kind) || !ConfigLimits.ValidName(record.Id))
                    throw new ConfigStoreException("config store: a record needs a kind and an id");
                if (!record.Stamp.IsValid)
                    throw new ConfigStoreException($"config store: {record.Kind} {record.Id} has an invalid stamp");
                if (record.Deleted)
                {
                    if (record.Payload is { Length: > 0 })
                        throw new ConfigStoreException($"config store: deleted record {record.Kind} {record.Id} has a payload");
                }
                else
                {
                    if (record.Payload is null || record.Payload.Length > ConfigLimits.MaxPayload ||
                        !ConfigLimits.IsValidJson(record.Payload))
                        throw new ConfigStoreException($"config store: {record.Kind} {record.Id} has no valid JSON payload");
                }
            }
            KeepBeforeRestore();
            var savedClock = _clock.SaveText;
            using var tx = _db.BeginTransaction();
            try
            {
                var written = 0;
                foreach (var record in records)
                {
                    var normalized = record.Deleted ? record with { Payload = null } : record;
                    WriteRecord(tx, normalized);
                    _clock.Observe(normalized.Stamp);
                    written++;
                }
                if (written > 0) SetMeta(tx, "clock", _clock.SaveText);
                SetMeta(tx, "writer", "restore");
                tx.Commit();
                if (written > 0) Changed?.Invoke();
                return written;
            }
            catch
            {
                tx.Rollback();
                _clock = new HybridLogicalClock(_clock.Device);
                _clock.Load(savedClock);
                throw;
            }
        }
    }

    private int CommitCore(Change change, bool restore)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(change);
            foreach (var entry in change.Put)
            {
                ValidateEntry(entry);
            }
            foreach (var patch in change.Patch)
            {
                if (!ConfigLimits.ValidName(patch.Kind) || !ConfigLimits.ValidName(patch.Id) ||
                    !ConfigLimits.IsValidJson(patch.Change.Before) || !ConfigLimits.IsValidJson(patch.Change.After))
                    throw new ConfigStoreException("config store: invalid record patch");
            }
            foreach (var key in change.Expected.Keys)
            {
                if (!ConfigLimits.ValidName(key.Kind) || !ConfigLimits.ValidName(key.Id))
                    throw new ConfigStoreException("config store: invalid expected key");
            }
            foreach (var key in change.ExpectedLocal.Keys)
            {
                if (!ConfigLimits.ValidName(key)) throw new ConfigStoreException("config store: invalid local key");
            }
            foreach (var key in change.Local.Keys)
            {
                if (!ConfigLimits.ValidName(key)) throw new ConfigStoreException("config store: a local value needs a name");
            }
            foreach (var (key, patch) in change.LocalPatch)
            {
                if (!ConfigLimits.ValidName(key) || !ConfigLimits.IsValidJson(patch.Before) || !ConfigLimits.IsValidJson(patch.After))
                    throw new ConfigStoreException("config store: invalid local patch");
            }

            if (restore) KeepBeforeRestore();

            var savedClock = _clock.SaveText;
            using var tx = _db.BeginTransaction();
            try
            {
                var now = Now();
                var written = 0;

                foreach (var (key, expected) in change.Expected)
                {
                    var row = ReadExisting(_db, tx, key.Kind, key.Id);
                    var current = row is { Deleted: false } ? row.Value.Payload : null;
                    if (!JsonMergePatch.SameJson(current, expected))
                        throw new ConfigConflictException($"{key.Kind} {key.Id}: configuration changed; reload before saving");
                }

                foreach (var (kind, expectedEntries) in change.ExpectedKinds)
                {
                    var want = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                    foreach (var entry in expectedEntries)
                    {
                        if (entry.Kind != kind) throw new ConfigStoreException("expected kind mismatch");
                        want[entry.Id] = entry.Payload;
                    }
                    var matches = true;
                    using var cmd = _db.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT id,payload FROM records WHERE kind=@kind AND deleted=0";
                    cmd.Parameters.AddWithValue("@kind", kind);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        var id = reader.GetString(0);
                        var payload = reader.IsDBNull(1) ? null : (byte[])reader.GetValue(1);
                        if (!want.TryGetValue(id, out var expected) || !JsonMergePatch.SameJson(expected, payload))
                            matches = false;
                        want.Remove(id);
                    }
                    if (!matches || want.Count > 0)
                        throw new ConfigConflictException($"{kind} collection: configuration changed; reload before saving");
                }

                foreach (var (key, expected) in change.ExpectedLocal)
                {
                    var current = ReadLocal(_db, tx, key);
                    if (!BytesEqualNullEmpty(current, expected))
                        throw new ConfigConflictException($"{key}: configuration changed; reload before saving");
                }

                foreach (var patch in change.Patch)
                {
                    var row = ReadExisting(_db, tx, patch.Kind, patch.Id);
                    if (row is null || row.Value.Deleted)
                        throw new ConfigConflictException($"{patch.Kind} {patch.Id}: configuration changed; reload before saving");
                    byte[] payload;
                    try
                    {
                        payload = JsonMergePatch.ApplyPatch(row.Value.Payload ?? [], patch.Change.Before, patch.Change.After);
                    }
                    catch (ConfigConflictException ex)
                    {
                        throw new ConfigConflictException($"{patch.Kind} {patch.Id}: {ex.Message}");
                    }
                    if (payload.Length > ConfigLimits.MaxPayload)
                        throw new ConfigStoreException($"config store: {patch.Kind} {patch.Id} is too large");
                    if (!ConfigLimits.IsValidJson(payload))
                        throw new ConfigStoreException($"config store: {patch.Kind} {patch.Id} has no JSON payload");
                    if (JsonMergePatch.SameJson(row.Value.Payload, payload)) continue;
                    WriteRecord(tx, new Record
                    {
                        Kind = patch.Kind, Id = patch.Id, Stamp = _clock.Next(now),
                        Deleted = false, Payload = payload,
                    });
                    written++;
                }

                foreach (var entry in change.Put)
                {
                    var row = ReadExisting(_db, tx, entry.Kind, entry.Id);
                    if (row is { Deleted: false } && BytesEqual(row.Value.Payload, entry.Payload)) continue;
                    WriteRecord(tx, new Record
                    {
                        Kind = entry.Kind, Id = entry.Id, Stamp = _clock.Next(now),
                        Deleted = false, Payload = entry.Payload,
                    });
                    written++;
                }

                foreach (var key in change.Delete)
                {
                    if (!ConfigLimits.ValidName(key.Kind) || !ConfigLimits.ValidName(key.Id))
                        throw new ConfigStoreException("config store: invalid delete key");
                    var row = ReadExisting(_db, tx, key.Kind, key.Id);
                    if (row is null || row.Value.Deleted) continue;
                    WriteRecord(tx, new Record
                    {
                        Kind = key.Kind, Id = key.Id, Stamp = _clock.Next(now),
                        Deleted = true, Payload = null,
                    });
                    written++;
                }

                foreach (var (key, value) in change.Local)
                {
                    using var cmd = _db.CreateCommand();
                    cmd.Transaction = tx;
                    if (value.Length == 0)
                    {
                        cmd.CommandText = "DELETE FROM local WHERE key=@key";
                        cmd.Parameters.AddWithValue("@key", key);
                    }
                    else
                    {
                        cmd.CommandText = "INSERT INTO local(key,value) VALUES(@key,@value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
                        cmd.Parameters.AddWithValue("@key", key);
                        cmd.Parameters.Add("@value", SqliteType.Blob).Value = value;
                    }
                    cmd.ExecuteNonQuery();
                }

                foreach (var (key, patch) in change.LocalPatch)
                {
                    var current = ReadLocal(_db, tx, key) ?? Encoding.UTF8.GetBytes("{}");
                    var value = JsonMergePatch.ApplyPatch(current, patch.Before, patch.After);
                    if (change.MergeLocal.TryGetValue(key, out var merge))
                        value = merge(current, value);
                    using var cmd = _db.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO local(key,value) VALUES(@key,@value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
                    cmd.Parameters.AddWithValue("@key", key);
                    cmd.Parameters.Add("@value", SqliteType.Blob).Value = value;
                    cmd.ExecuteNonQuery();
                }

                if (written > 0) SetMeta(tx, "clock", _clock.SaveText);
                if (!string.IsNullOrEmpty(change.Writer)) SetMeta(tx, "writer", change.Writer);
                tx.Commit();
                if (written > 0) Changed?.Invoke();
                return written;
            }
            catch
            {
                tx.Rollback();
                _clock = new HybridLogicalClock(_clock.Device);
                _clock.Load(savedClock);
                throw;
            }
        }
    }

    public MergeResult Merge(IReadOnlyList<Record> received)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(received);
            var now = Now();
            var limit = now.Add(Stamp.MaxFuture);
            var savedClock = _clock.SaveText;
            var applied = new List<Record>();
            var refused = 0;
            using var tx = _db.BeginTransaction();
            try
            {
                foreach (var record in received)
                {
                    if (!ConfigLimits.ValidName(record.Kind) || !ConfigLimits.ValidName(record.Id) ||
                        !record.Stamp.IsValid || record.Stamp.Time > limit ||
                        (record.Payload?.Length ?? 0) > ConfigLimits.MaxPayload ||
                        (!record.Deleted && !ConfigLimits.IsValidJson(record.Payload)))
                    {
                        refused++;
                        continue;
                    }
                    var normalized = record.Deleted
                        ? record with { Payload = null }
                        : record;
                    _clock.Observe(normalized.Stamp);
                    var row = ReadExisting(_db, tx, normalized.Kind, normalized.Id);
                    if (row is not null && row.Value.Stamp >= normalized.Stamp) continue;
                    WriteRecord(tx, normalized);
                    applied.Add(normalized);
                }
                if (applied.Count > 0)
                    SetMeta(tx, "clock", _clock.SaveText);
                tx.Commit();
                return new MergeResult(applied, refused);
            }
            catch
            {
                tx.Rollback();
                _clock = new HybridLogicalClock(_clock.Device);
                _clock.Load(savedClock);
                throw;
            }
        }
    }

    public int Prune(TimeSpan keep)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var cutoff = Stamp.Cutoff(Now().Subtract(keep));
            using var tx = _db.BeginTransaction();
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM records WHERE deleted=1 AND stamp < @cutoff";
            cmd.Parameters.AddWithValue("@cutoff", cutoff.Value);
            var count = cmd.ExecuteNonQuery();
            tx.Commit();
            return count;
        }
    }

    public bool Acceptable(Stamp stamp) =>
        stamp.IsValid && stamp.Time <= Now().Add(Stamp.MaxFuture);

    public void Observe(params Stamp[] stamps)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var savedClock = _clock.SaveText;
            using var tx = _db.BeginTransaction();
            try
            {
                var changed = false;
                foreach (var stamp in stamps)
                {
                    if (!Acceptable(stamp)) continue;
                    var before = _clock.SaveText;
                    _clock.Observe(stamp);
                    if (_clock.SaveText != before) changed = true;
                }
                if (changed)
                {
                    SetMeta(tx, "clock", _clock.SaveText);
                    tx.Commit();
                }
                else
                {
                    tx.Rollback();
                }
            }
            catch
            {
                tx.Rollback();
                _clock = new HybridLogicalClock(_clock.Device);
                _clock.Load(savedClock);
                throw;
            }
        }
    }

    public Stamp NextStamp()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var savedClock = _clock.SaveText;
            using var tx = _db.BeginTransaction();
            try
            {
                var stamp = _clock.Next(Now());
                SetMeta(tx, "clock", _clock.SaveText);
                tx.Commit();
                return stamp;
            }
            catch
            {
                tx.Rollback();
                _clock = new HybridLogicalClock(_clock.Device);
                _clock.Load(savedClock);
                throw;
            }
        }
    }

    public long DataVersion()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "PRAGMA data_version";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Transactionally consistent SQLite image bytes (VACUUM INTO a temp file).</summary>
    public byte[] Snapshot()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var temp = Path.Combine(Path.GetTempPath(), $"attoy-config-snapshot-{Guid.NewGuid():N}");
            try
            {
                SnapshotTo(temp);
                return File.ReadAllBytes(temp);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    private void SnapshotTo(string target)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "VACUUM INTO @target";
        cmd.Parameters.AddWithValue("@target", target);
        cmd.ExecuteNonQuery();
    }

    private void KeepBeforeRestore()
    {
        var target = _path + ".before-restore";
        var temp = Path.Combine(Path.GetDirectoryName(_path) ?? ".", $".attoy-before-restore-{Guid.NewGuid():N}");
        SnapshotTo(temp);
        try
        {
            if (!File.Exists(target))
            {
                File.Move(temp, target);
                return;
            }
            var info = new FileInfo(target);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ConfigStoreException($"config store: {target} is not a regular file");
            var stamp = info.LastWriteTimeUtc.ToString("yyyyMMdd'T'HHmmss.ffffff", CultureInfo.InvariantCulture);
            var aside = $"{target}.{stamp}";
            for (var i = 1; File.Exists(aside); i++) aside = $"{target}.{stamp}.{i}";
            File.Move(target, aside);
            File.Move(temp, target);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void ValidateEntry(RecordEntry entry)
    {
        if (!ConfigLimits.ValidName(entry.Kind) || !ConfigLimits.ValidName(entry.Id))
            throw new ConfigStoreException("config store: a record needs a kind and an id");
        if (entry.Payload is null)
            throw new ConfigStoreException("config store: a record needs a JSON payload");
        if (entry.Payload.Length > ConfigLimits.MaxPayload)
            throw new ConfigStoreException($"config store: {entry.Kind} {entry.Id} is too large");
        if (!ConfigLimits.IsValidJson(entry.Payload))
            throw new ConfigStoreException($"config store: {entry.Kind} {entry.Id} has no JSON payload");
    }

    private readonly record struct ExistingRow(Stamp Stamp, bool Deleted, byte[]? Payload);

    private static ExistingRow? ReadExisting(SqliteConnection db, SqliteTransaction? tx, string kind, string id)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT stamp,deleted,payload FROM records WHERE kind=@kind AND id=@id";
        cmd.Parameters.AddWithValue("@kind", kind);
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new ExistingRow(
            new Stamp(reader.GetString(0)),
            reader.GetInt64(1) != 0,
            reader.IsDBNull(2) ? null : (byte[])reader.GetValue(2));
    }

    private static byte[]? ReadLocal(SqliteConnection db, SqliteTransaction? tx, string key)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM local WHERE key=@key";
        cmd.Parameters.AddWithValue("@key", key);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : (byte[])value;
    }

    private static void WriteRecord(SqliteTransaction tx, Record record)
    {
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO records(kind,id,stamp,deleted,payload) VALUES(@kind,@id,@stamp,@deleted,@payload)
            ON CONFLICT(kind,id) DO UPDATE SET stamp=excluded.stamp, deleted=excluded.deleted, payload=excluded.payload
            """;
        cmd.Parameters.AddWithValue("@kind", record.Kind);
        cmd.Parameters.AddWithValue("@id", record.Id);
        cmd.Parameters.AddWithValue("@stamp", record.Stamp.Value);
        cmd.Parameters.AddWithValue("@deleted", record.Deleted ? 1 : 0);
        var payload = cmd.Parameters.Add("@payload", SqliteType.Blob);
        payload.Value = record.Deleted || record.Payload is null ? DBNull.Value : record.Payload;
        cmd.ExecuteNonQuery();
    }

    private string? MetaValue(string key)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key=@key";
        cmd.Parameters.AddWithValue("@key", key);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : (string)value;
    }

    private void SetMeta(string key, string value)
    {
        using var tx = _db.BeginTransaction();
        SetMeta(tx, key, value);
        tx.Commit();
    }

    private static void SetMeta(SqliteTransaction tx, string key, string value)
    {
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO meta(key,value) VALUES(@key,@value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        cmd.Parameters.AddWithValue("@key", key);
        cmd.Parameters.AddWithValue("@value", value);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static bool BytesEqual(byte[]? left, byte[]? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.AsSpan().SequenceEqual(right);
    }

    private static bool BytesEqualNullEmpty(byte[]? left, byte[]? right)
    {
        var l = left ?? [];
        var r = right ?? [];
        return l.AsSpan().SequenceEqual(r);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        lock (RegistryLock)
        {
            if (_sharedKey is not null)
            {
                if (Registry.TryGetValue(_sharedKey, out var shared))
                {
                    shared.Holders--;
                    if (shared.Holders > 0) return;
                    Registry.Remove(_sharedKey);
                }
            }
            CloseCore();
        }
    }

    private void CloseCore()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _db.Dispose();
        }
    }
}
