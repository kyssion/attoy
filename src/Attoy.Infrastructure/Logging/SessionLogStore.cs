using System.Security.Cryptography;
using System.Text;
using Attoy.Core.Logging;
using Microsoft.Data.Sqlite;

namespace Attoy.Infrastructure.Logging;

/// <summary>
/// Local-only session audit database. Independent from config.db (never synced/backed up).
/// Stores one row per logical terminal session plus an optional bounded input timeline.
/// </summary>
public sealed class SessionLogStore : IDisposable
{
    private readonly object _sync = new();
    private readonly SqliteConnection _db;

    public SessionLogStore(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        _db.Open();
        using var pragma = _db.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        using var schema = _db.CreateCommand();
        schema.CommandText = """
            CREATE TABLE IF NOT EXISTS sessions (
              id TEXT PRIMARY KEY,
              kind TEXT NOT NULL,
              host_id TEXT,
              label TEXT NOT NULL,
              address TEXT,
              user TEXT,
              protocol TEXT NOT NULL,
              started_at TEXT NOT NULL,
              ended_at TEXT,
              duration_ms INTEGER NOT NULL DEFAULT 0,
              close_reason TEXT,
              input_count INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS session_inputs (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              session_id TEXT NOT NULL,
              ts TEXT NOT NULL,
              text TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_sessions_started ON sessions(started_at DESC);
            CREATE INDEX IF NOT EXISTS idx_inputs_session ON session_inputs(session_id, id);
            """;
        schema.ExecuteNonQuery();
    }

    public string StartSession(string kind, string label, string? hostId = null, string? address = null,
        string? user = null, string protocol = "", DateTimeOffset? startedAt = null)
    {
        lock (_sync)
        {
            var id = "ses_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (id, kind, host_id, label, address, user, protocol, started_at)
                VALUES ($id, $kind, $host_id, $label, $address, $user, $protocol, $started_at)
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$host_id", (object?)hostId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$label", label);
            cmd.Parameters.AddWithValue("$address", (object?)address ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$user", (object?)user ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$protocol", protocol);
            cmd.Parameters.AddWithValue("$started_at", (startedAt ?? DateTimeOffset.UtcNow).ToString("O"));
            cmd.ExecuteNonQuery();
            PruneCore();
            return id;
        }
    }

    public void EndSession(string id, string? closeReason = null, DateTimeOffset? endedAt = null)
    {
        lock (_sync)
        {
            var end = endedAt ?? DateTimeOffset.UtcNow;
            using var read = _db.CreateCommand();
            read.CommandText = "SELECT started_at FROM sessions WHERE id = $id";
            read.Parameters.AddWithValue("$id", id);
            if (read.ExecuteScalar() is not string startedText) return;
            if (!DateTimeOffset.TryParse(startedText, out var started)) started = end;
            var duration = Math.Max(0, (long)(end - started).TotalMilliseconds);
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions SET ended_at = $ended, duration_ms = $duration, close_reason = $reason WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$ended", end.ToString("O"));
            cmd.Parameters.AddWithValue("$duration", duration);
            cmd.Parameters.AddWithValue("$reason", (object?)closeReason ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public void AppendInput(string sessionId, string text, DateTimeOffset? timestamp = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_sync)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT INTO session_inputs (session_id, ts, text) VALUES ($sid, $ts, $text)";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            cmd.Parameters.AddWithValue("$ts", (timestamp ?? DateTimeOffset.UtcNow).ToString("O"));
            cmd.Parameters.AddWithValue("$text", text.Length > 4000 ? text[..4000] : text);
            cmd.ExecuteNonQuery();
            using var update = _db.CreateCommand();
            update.CommandText = "UPDATE sessions SET input_count = input_count + 1 WHERE id = $sid";
            update.Parameters.AddWithValue("$sid", sessionId);
            update.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<SessionLogEntry> Query(string? search = null, int limit = 500,
        string? kind = null, bool? ended = null)
    {
        lock (_sync)
        {
            var result = new List<SessionLogEntry>();
            using var cmd = _db.CreateCommand();
            var query = (search ?? string.Empty).Trim();
            var conditions = new List<string>();
            if (query.Length > 0)
            {
                conditions.Add("(label LIKE $q OR IFNULL(address,'') LIKE $q OR IFNULL(user,'') LIKE $q OR IFNULL(host_id,'') LIKE $q)");
                cmd.Parameters.AddWithValue("$q", "%" + query + "%");
            }
            var normalizedKind = (kind ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedKind is "ssh" or "local")
            {
                conditions.Add("kind = $kind");
                cmd.Parameters.AddWithValue("$kind", normalizedKind);
            }
            if (ended is { } isEnded)
                conditions.Add(isEnded ? "ended_at IS NOT NULL" : "ended_at IS NULL");
            var where = conditions.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", conditions);
            cmd.CommandText =
                "SELECT id, kind, host_id, label, address, user, protocol, started_at, ended_at, duration_ms, close_reason, input_count " +
                "FROM sessions" + where + " ORDER BY started_at DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 5000));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                result.Add(ReadEntry(reader));
            return result;
        }
    }

    public IReadOnlyList<SessionLogInput> GetInputs(string sessionId, int limit = 1000)
    {
        lock (_sync)
        {
            var result = new List<SessionLogInput>();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT session_id, ts, text FROM session_inputs WHERE session_id = $sid ORDER BY id ASC LIMIT $limit";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 5000));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new SessionLogInput
                {
                    SessionId = reader.GetString(0),
                    Timestamp = DateTimeOffset.TryParse(reader.GetString(1), out var ts) ? ts : DateTimeOffset.MinValue,
                    Text = reader.GetString(2),
                });
            }
            return result;
        }
    }

    public int Count()
    {
        lock (_sync)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sessions";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM session_inputs; DELETE FROM sessions;";
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Removes sessions started before the cutoff (and their inputs); returns removed session count.</summary>
    public int PruneOlderThan(DateTimeOffset cutoff)
    {
        lock (_sync)
        {
            using var count = _db.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM sessions WHERE julianday(started_at) < julianday($cutoff)";
            count.Parameters.AddWithValue("$cutoff", cutoff.ToString("O"));
            var removed = Convert.ToInt32(count.ExecuteScalar());
            if (removed == 0) return 0;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                DELETE FROM session_inputs WHERE session_id IN (
                  SELECT id FROM sessions WHERE julianday(started_at) < julianday($cutoff)
                );
                DELETE FROM sessions WHERE julianday(started_at) < julianday($cutoff);
                """;
            cmd.Parameters.AddWithValue("$cutoff", cutoff.ToString("O"));
            cmd.ExecuteNonQuery();
            return removed;
        }
    }

    /// <summary>Drops inputs for ended sessions when input logging is off, and keeps at most 5000 sessions.</summary>
    public void PruneCore(int maxSessions = 5000)
    {
        using var prune = _db.CreateCommand();
        prune.CommandText = """
            DELETE FROM sessions WHERE id IN (
              SELECT id FROM sessions ORDER BY started_at DESC LIMIT -1 OFFSET $max
            );
            DELETE FROM session_inputs WHERE session_id NOT IN (SELECT id FROM sessions);
            """;
        prune.Parameters.AddWithValue("$max", maxSessions);
        prune.ExecuteNonQuery();
    }

    private static SessionLogEntry ReadEntry(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        Kind = reader.GetString(1),
        HostId = reader.IsDBNull(2) ? null : reader.GetString(2),
        Label = reader.GetString(3),
        Address = reader.IsDBNull(4) ? null : reader.GetString(4),
        User = reader.IsDBNull(5) ? null : reader.GetString(5),
        Protocol = reader.GetString(6),
        StartedAt = DateTimeOffset.TryParse(reader.GetString(7), out var started) ? started : DateTimeOffset.MinValue,
        EndedAt = reader.IsDBNull(8) ? null : DateTimeOffset.TryParse(reader.GetString(8), out var ended) ? ended : null,
        DurationMs = reader.GetInt64(9),
        CloseReason = reader.IsDBNull(10) ? null : reader.GetString(10),
        InputCount = reader.GetInt32(11),
    };

    public void Dispose()
    {
        lock (_sync)
        {
            try { _db.Dispose(); } catch (Exception) { }
        }
    }
}
