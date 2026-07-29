using ContextLayer.Storage;

namespace ContextLayer.Retrieval;

public record Retrieved(Snapshot? Current, IReadOnlyList<Snapshot> History);

public static class Retriever
{
    /// <summary>Turn arbitrary user text into a safe FTS5 MATCH expression. Raw tokens
    /// like C#, don't, or -flag are FTS5 syntax errors, so every term is double-quoted
    /// (embedded quotes doubled) and AND-joined. Empty input yields empty string.</summary>
    public static string SanitizeQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return string.Empty;
        var terms = query
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Replace("\"", "\"\""))
            .Where(t => t.Length > 0)
            .Select(t => $"\"{t}\"");
        return string.Join(" AND ", terms);
    }

    public static Retrieved Retrieve(string query, string? currentApp)
    {
        using var conn = Db.Open();
        var fts = SanitizeQuery(query);
        var history = string.IsNullOrEmpty(fts)
            ? Array.Empty<Snapshot>()
            : SnapshotRepo.Search(conn, fts);
        var current = currentApp == null ? null : SnapshotRepo.Latest(conn, currentApp);
        return new Retrieved(current, history);
    }
}
