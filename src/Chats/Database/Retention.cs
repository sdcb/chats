using System.Text.Json.Nodes;

namespace Chats;

sealed partial class Store
{
    // Preserve ledger balances and rollups. Never remove a reservation or a pending receipt.
    const string Expired = """
        FROM usage_logs l WHERE l.created<$p0 AND NOT EXISTS
        (SELECT 1 FROM requests r WHERE r.usage_id=l.id AND r.state IN ('active','pending'))
        """;

    public string Retain(int days, int hours, bool apply, int batches = 32)
    {
        if (days is < 1 or > 36500 || hours is < 1 or > 36500) throw new ArgumentOutOfRangeException(nameof(days));
        long cutoff = Now - days * 86400L, hourly = Now / 3600 * 3600 - hours * 86400L;
        long details = 0, totals = 0;
        if (!apply)
        {
            details = Number("SELECT count(*) " + Expired, cutoff);
            totals = Number("SELECT count(*) FROM hourly WHERE hour<$p0", hourly);
        }
        else
        {
            for (int i = 0; i < batches; i++)
            {
                int deleted = Atomic(() =>
                {
                    Run("CREATE TEMP TABLE IF NOT EXISTS expired_usage(id INTEGER PRIMARY KEY)");
                    Run("DELETE FROM expired_usage");
                    int n = Run("INSERT INTO expired_usage SELECT l.id " + Expired + " LIMIT 512", cutoff);
                    if (n != 0)
                    {
                        Run("DELETE FROM attempts WHERE request IN (SELECT request FROM requests WHERE usage_id IN expired_usage)");
                        Run("DELETE FROM requests WHERE usage_id IN expired_usage");
                        Run("UPDATE ledger SET usage_id=NULL WHERE usage_id IN expired_usage");
                        Run("DELETE FROM usage_logs WHERE id IN expired_usage");
                        Run("INSERT OR REPLACE INTO preferences VALUES('pruned','1')");
                    }
                    return n;
                });
                details += deleted;
                if (deleted < 512) break;
            }
            totals = Run("DELETE FROM hourly WHERE hour<$p0", hourly);
        }
        return new JsonObject { ["apply"] = apply, ["usage"] = details, ["hourly"] = totals }.ToJsonString();
    }
}
