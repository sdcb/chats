using System.Diagnostics;

public class WorkspaceTests
{
    [Fact]
    public async Task LocalTimeGroups()
    {
        using var g = new Gateway();
        g.Cli("db", "migrate");
        Sql(g.Db, """
            INSERT INTO usage_logs(created,user_id,model,channel,status,duration_ms,input,output,cost,stream)
            VALUES(1798819200,1,'model','mock',200,250,20,10,0,1);
            """);
        await g.Start();
        var local = DateTimeOffset.FromUnixTimeSeconds(1798819200).LocalDateTime;
        foreach (var (group, format) in new[] { ("", "yyyy-MM-dd"), ("hour", "yyyy-MM-dd HH:00"), ("month", "yyyy-MM") })
        {
            var rows = g.Call("/api/workspace/stats?&from=0&group=" + group, g.Admin).AsArray();
            var row = Assert.Single(rows)!;
            Assert.Equal(local.ToString(format, System.Globalization.CultureInfo.InvariantCulture), row.Text("label"));
            Assert.Equal(1, row.Number("calls"));
        }
    }

    [Fact(Explicit = true)]
    public async Task MillionRows()
    {
        using var g = new Gateway();
        g.Cli("db", "migrate");
        var timer = Stopwatch.StartNew();
        Sql(g.Db, """
            WITH RECURSIVE seq(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM seq WHERE i<1000000)
            INSERT INTO usage_logs(created,user_id,model,channel,status,duration_ms,input,output,cost,stream,hits,reference)
            SELECT unixepoch()-1000000+i,1,'model','mock',200,250,20,10,0,1,12,'sample-'||i FROM seq;
            """);
        Console.WriteLine($"Insert {timer.ElapsedMilliseconds}ms");
        await g.Start();
        foreach (var path in new[] { "logs", "logs?request=sample-1", "stats?group=model&from=0", "stats?scope=all&group=user&from=0" })
        {
            timer.Restart();
            var rows = g.Call("/api/workspace/" + path, g.Admin).AsArray();
            Console.WriteLine($"{path} {timer.ElapsedMilliseconds}ms");
            if (path == "logs") Assert.Equal(51, rows.Count);
            else if (path.StartsWith("stats")) Assert.Equal(1000000, Assert.Single(rows)!.Number("calls"));
            else Assert.Equal("sample-1", Assert.Single(rows)!.Text("reference"));
        }
        g.Stop();
        g.Cli("db", "rebuild-stats");
        Assert.Equal(12000000L, Sql(g.Db, "SELECT sum(hits) FROM activity"));
        Assert.Equal(1000000L, Sql(g.Db, "SELECT sum(requests) FROM daily"));
    }
}
