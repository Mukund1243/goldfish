using Dapper;

namespace ContextLayer.Storage;

/// <summary>The improvement loop: every summon writes a row; the outcome is updated
/// when the user copies/inserts/dismisses. Read by nobody today; it is the seam a
/// learned ranker plugs into tomorrow.</summary>
public static class AssistRepo
{
    public static long Insert(string? query, string? triggerApp, string injectedIdsJson,
        string? answer, long now)
    {
        using var conn = Db.Open();
        return conn.ExecuteScalar<long>(@"
INSERT INTO assists(ts, query, trigger_app, injected_ids, answer, outcome)
VALUES(@Ts, @Q, @App, @Ids, @Ans, 'dismissed')
RETURNING id;",
            new { Ts = now, Q = query, App = triggerApp, Ids = injectedIdsJson, Ans = answer });
    }

    public static void SetOutcome(long assistId, string outcome)
    {
        using var conn = Db.Open();
        conn.Execute("UPDATE assists SET outcome=@O WHERE id=@Id",
            new { O = outcome, Id = assistId });
    }
}
