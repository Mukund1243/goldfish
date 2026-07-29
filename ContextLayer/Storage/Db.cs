using System.IO;
using Microsoft.Data.Sqlite;

namespace ContextLayer.Storage;

/// <summary>
/// Connection factory + one-time schema creation. All writes flow through the single
/// CaptureWorker (its own long-lived connection); readers open short ones. WAL lets
/// readers run concurrently with the single writer.
/// </summary>
public static class Db
{
    public static string DbPath { get; private set; } = DefaultPath();

    static string DefaultPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ContextLayer");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "context.db");
    }

    /// <summary>Override the DB location (tests point this at a temp file).</summary>
    public static void UsePath(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        DbPath = path;
    }

    public static SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={DbPath}");
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText =
                "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
            pragma.ExecuteNonQuery();
        }
        return conn;
    }

    public static void InitSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = Schema;
        cmd.ExecuteNonQuery();
    }

    public const string Schema = @"
CREATE TABLE IF NOT EXISTS snapshots (
    id             INTEGER PRIMARY KEY,
    content_hash   TEXT NOT NULL UNIQUE,
    content        TEXT,
    app            TEXT NOT NULL,
    window_title   TEXT,
    url            TEXT,
    captured_at    INTEGER NOT NULL,
    last_seen_at   INTEGER NOT NULL,
    sighting_count INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX IF NOT EXISTS idx_snap_seen ON snapshots(last_seen_at DESC);

CREATE TABLE IF NOT EXISTS events (
    id          INTEGER PRIMARY KEY,
    snapshot_id INTEGER NOT NULL REFERENCES snapshots(id),
    started_at  INTEGER NOT NULL,
    ended_at    INTEGER
);

CREATE VIRTUAL TABLE IF NOT EXISTS snapshot_fts USING fts5(
    content, window_title,
    content='snapshots', content_rowid='id',
    tokenize='porter unicode61'
);
CREATE TRIGGER IF NOT EXISTS snap_ai AFTER INSERT ON snapshots BEGIN
  INSERT INTO snapshot_fts(rowid, content, window_title)
  VALUES (new.id, new.content, new.window_title);
END;

CREATE TABLE IF NOT EXISTS assists (
    id           INTEGER PRIMARY KEY,
    ts           INTEGER NOT NULL,
    query        TEXT,
    trigger_app  TEXT,
    injected_ids TEXT,
    answer       TEXT,
    outcome      TEXT
);";
}
