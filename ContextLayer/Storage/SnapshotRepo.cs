using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextLayer.Storage;

public record Snapshot(
    long Id, string App, string? WindowTitle, string? Url, string? Content,
    long LastSeenAt, int SightingCount);

public record MemoryRow(
    string App, string? WindowTitle, int Length, int SightingCount, long LastSeenAt);

/// <summary>All snapshot persistence. The upsert is content-addressed: re-seeing
/// identical normalized text bumps sighting_count instead of inserting a duplicate.</summary>
public static class SnapshotRepo
{
    const string UpsertSql = @"
INSERT INTO snapshots(content_hash, content, app, window_title, url, captured_at, last_seen_at)
VALUES (@Hash, @Content, @App, @Title, @Url, @Now, @Now)
ON CONFLICT(content_hash) DO UPDATE SET
    sighting_count = sighting_count + 1,
    last_seen_at   = excluded.last_seen_at
RETURNING id;";

    public static long Upsert(SqliteConnection conn, string hash, string? content,
        string app, string? title, string? url, long now)
    {
        return conn.ExecuteScalar<long>(UpsertSql,
            new { Hash = hash, Content = content, App = app, Title = title, Url = url, Now = now });
    }

    /// <summary>Attention stream: close the previously open event when the foreground
    /// snapshot changes, then open one for the new snapshot. Returns the new open event id.</summary>
    public static long RollEvent(SqliteConnection conn, long? openEventId, long snapshotId, long now)
    {
        if (openEventId is long id)
            conn.Execute("UPDATE events SET ended_at=@Now WHERE id=@Id AND ended_at IS NULL",
                new { Now = now, Id = id });
        return conn.ExecuteScalar<long>(
            "INSERT INTO events(snapshot_id, started_at) VALUES(@Sid, @Now) RETURNING id",
            new { Sid = snapshotId, Now = now });
    }

    public static IReadOnlyList<Snapshot> Search(SqliteConnection conn, string ftsQuery, int limit = 6)
    {
        const string sql = @"
SELECT s.id AS Id, s.app AS App, s.window_title AS WindowTitle, s.url AS Url,
       s.content AS Content, s.last_seen_at AS LastSeenAt, s.sighting_count AS SightingCount
FROM snapshot_fts
JOIN snapshots s ON s.id = snapshot_fts.rowid
WHERE snapshot_fts MATCH @q
ORDER BY bm25(snapshot_fts) + ((unixepoch() - s.last_seen_at) / 86400.0) * 0.5
LIMIT @lim;";
        return conn.Query<Snapshot>(sql, new { q = ftsQuery, lim = limit }).ToList();
    }

    /// <summary>Freshest snapshot for a given app (the summoned window's current context).</summary>
    public static Snapshot? Latest(SqliteConnection conn, string app)
    {
        const string sql = @"
SELECT id AS Id, app AS App, window_title AS WindowTitle, url AS Url, content AS Content,
       last_seen_at AS LastSeenAt, sighting_count AS SightingCount
FROM snapshots WHERE app = @App ORDER BY last_seen_at DESC LIMIT 1;";
        return conn.QueryFirstOrDefault<Snapshot>(sql, new { App = app });
    }

    public static IReadOnlyList<MemoryRow> MemoryList(SqliteConnection conn, int limit = 200)
    {
        const string sql = @"
SELECT app AS App, window_title AS WindowTitle, length(content) AS Length,
       sighting_count AS SightingCount, last_seen_at AS LastSeenAt
FROM snapshots ORDER BY last_seen_at DESC LIMIT @lim;";
        return conn.Query<MemoryRow>(sql, new { lim = limit }).ToList();
    }

    public static void DeleteAll(SqliteConnection conn)
    {
        conn.Execute(@"
DELETE FROM snapshots;
DELETE FROM events;
DELETE FROM snapshot_fts;
DELETE FROM assists;");
        conn.Execute("VACUUM;");
    }
}
