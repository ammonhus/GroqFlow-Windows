using System.IO;
using GroqFlow.Core;
using Microsoft.Data.Sqlite;

namespace GroqFlow.App.Storage;

// Transcript history in SQLite (WAL mode), schema-compatible with the Mac
// store (bundle_id column carries the Windows process name). One connection,
// serialized with a lock.
public sealed class HistoryStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    public static string DbPath => Path.Combine(SettingsStore.AppDataDir, "history.db");
    public static string RecoveryDir => Path.Combine(SettingsStore.AppDataDir, "recovery");

    public HistoryStore(string? dbPath = null)
    {
        Directory.CreateDirectory(SettingsStore.AppDataDir);
        _db = new SqliteConnection($"Data Source={dbPath ?? DbPath}");
        _db.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts REAL NOT NULL,
                raw TEXT NOT NULL,
                formatted TEXT NOT NULL,
                bundle_id TEXT,
                app_name TEXT,
                duration_ms INTEGER NOT NULL,
                char_count INTEGER NOT NULL,
                mode TEXT NOT NULL,
                status TEXT NOT NULL
            );
            """);
        Exec("CREATE INDEX IF NOT EXISTS idx_history_ts ON history(ts DESC);");
    }

    public long Insert(TranscriptRecord r)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO history (ts, raw, formatted, bundle_id, app_name, duration_ms, char_count, mode, status)
                VALUES ($ts, $raw, $formatted, $bundle, $app, $dur, $chars, $mode, $status);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", new DateTimeOffset(r.Date).ToUnixTimeMilliseconds() / 1000.0);
            cmd.Parameters.AddWithValue("$raw", r.Raw);
            cmd.Parameters.AddWithValue("$formatted", r.Formatted);
            cmd.Parameters.AddWithValue("$bundle", (object?)r.ProcessName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$app", (object?)r.AppName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dur", r.DurationMs);
            cmd.Parameters.AddWithValue("$chars", r.Formatted.Length);
            cmd.Parameters.AddWithValue("$mode", r.Mode);
            cmd.Parameters.AddWithValue("$status", r.Status);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void Delete(long id)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM history WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // Retry re-ran the pipeline successfully: replace formatted text and mark ok.
    public void MarkRetried(long id, string formatted)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "UPDATE history SET formatted = $f, char_count = $c, status = 'ok' WHERE id = $id;";
            cmd.Parameters.AddWithValue("$f", formatted);
            cmd.Parameters.AddWithValue("$c", formatted.Length);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<TranscriptRecord> All(string? query = null)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            var trimmed = query?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                cmd.CommandText = SelectColumns + " ORDER BY ts DESC, id DESC;";
            }
            else
            {
                cmd.CommandText = SelectColumns + " WHERE raw LIKE $q OR formatted LIKE $q ORDER BY ts DESC, id DESC;";
                cmd.Parameters.AddWithValue("$q", $"%{trimmed}%");
            }
            using var reader = cmd.ExecuteReader();
            var results = new List<TranscriptRecord>();
            while (reader.Read())
                results.Add(ReadRow(reader));
            return results;
        }
    }

    public TranscriptRecord? Record(long id)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = SelectColumns + " WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadRow(reader) : null;
        }
    }

    private const string SelectColumns =
        "SELECT id, ts, raw, formatted, bundle_id, app_name, duration_ms, mode, status FROM history";

    private static TranscriptRecord ReadRow(SqliteDataReader r) => new(
        r.GetInt64(0),
        DateTimeOffset.FromUnixTimeMilliseconds((long)(r.GetDouble(1) * 1000)).LocalDateTime,
        r.GetString(2),
        r.GetString(3),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : r.GetString(5),
        r.GetInt32(6),
        r.GetString(7),
        r.GetString(8));

    private void Exec(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
