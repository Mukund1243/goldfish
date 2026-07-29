using ContextLayer.Retrieval;
using ContextLayer.Storage;
using Dapper;
using Xunit;

namespace ContextLayer.Tests;

/// <summary>Exercises the dedup upsert and the FTS insert trigger against a real
/// temp-file SQLite DB (the bundled e_sqlite3 ships FTS5).</summary>
public class StorageTests : IDisposable
{
    readonly string _path;

    public StorageTests()
    {
        _path = Path.Combine(Path.GetTempPath(), "ctxlayer_test_" + Guid.NewGuid().ToString("N") + ".db");
        Db.UsePath(_path);
        Db.InitSchema();
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch { }
        foreach (var ext in new[] { "-wal", "-shm" })
            try { File.Delete(_path + ext); } catch { }
    }

    [Fact]
    public void Upsert_dedups_by_hash_and_bumps_sighting_count()
    {
        using var conn = Db.Open();
        var hash = TextNormalizer.Hash(TextNormalizer.Normalize("hailo datasheet 26 tops"));

        var id1 = SnapshotRepo.Upsert(conn, hash, "hailo datasheet 26 tops", "msedge.exe", "Hailo", "https://hailo.ai", 100);
        var id2 = SnapshotRepo.Upsert(conn, hash, "hailo datasheet 26 tops", "msedge.exe", "Hailo", "https://hailo.ai", 200);

        Assert.Equal(id1, id2);
        var count = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM snapshots");
        Assert.Equal(1, count);
        var sightings = conn.ExecuteScalar<int>("SELECT sighting_count FROM snapshots WHERE id=@Id", new { Id = id1 });
        Assert.Equal(2, sightings);
        var lastSeen = conn.ExecuteScalar<long>("SELECT last_seen_at FROM snapshots WHERE id=@Id", new { Id = id1 });
        Assert.Equal(200, lastSeen);
    }

    [Fact]
    public void Insert_trigger_makes_row_searchable_via_fts()
    {
        using var conn = Db.Open();
        var hash = TextNormalizer.Hash(TextNormalizer.Normalize("the Hailo-8 delivers 26 TOPS"));
        SnapshotRepo.Upsert(conn, hash, "the Hailo-8 delivers 26 TOPS", "msedge.exe", "Hailo datasheet", null, 100);

        var results = SnapshotRepo.Search(conn, Retriever.SanitizeQuery("Hailo TOPS"));

        Assert.Single(results);
        Assert.Contains("26 TOPS", results[0].Content);
    }

    [Fact]
    public void DeleteAll_empties_every_table()
    {
        using var conn = Db.Open();
        var hash = TextNormalizer.Hash(TextNormalizer.Normalize("something"));
        SnapshotRepo.Upsert(conn, hash, "something", "notepad.exe", "notes", null, 100);

        SnapshotRepo.DeleteAll(conn);

        Assert.Equal(0, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM snapshots"));
        Assert.Equal(0, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM snapshot_fts"));
    }
}
