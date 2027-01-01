#:project ../tests/Infrastructure/Fixtures.csproj
#:property PublishAot=false
using System.Diagnostics;
using Fixtures;
using static Fixtures.Helpers;

if(args is not [var exe,var size] || !int.TryParse(size,out var n) || n<1 || n>1000000)
    throw new ArgumentException("dotnet eng/Scale.cs <published executable> <accounts: 1-1000000>");
using var g=new Gateway(Path.GetFullPath(exe));
g.Cli("db","migrate");
var clock=Stopwatch.StartNew();
using(var db=OpenDb(g.Db))
{
    using var cmd=db.CreateCommand();
    cmd.CommandTimeout=1800;
    void Run(string sql) {cmd.CommandText=sql;cmd.ExecuteNonQuery();}
    Run("PRAGMA cache_size=-131072;PRAGMA synchronous=NORMAL;CREATE TEMP TABLE seq(i INTEGER PRIMARY KEY);WITH RECURSIVE s(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM s WHERE i<10000) INSERT INTO seq SELECT * FROM s;");
    Run("""
        INSERT INTO channels(id,name,base_url,secret) SELECT i,'mock'||i,'http://127.0.0.1:1/v1','' FROM seq WHERE i<=1000;
        INSERT INTO models(id,name,input_price,output_price) SELECT i,'model'||i,1,1 FROM seq WHERE i<=1000;
        INSERT INTO channel_models(model_id,channel_id,upstream,priority) SELECT i,i,'mock',1 FROM seq WHERE i<=1000;
        """);
    for(int i=0;i<n;i+=10000)
    {
        using var tx=db.BeginTransaction();cmd.Transaction=tx;
        cmd.Parameters.Clear();cmd.Parameters.AddWithValue("$offset",i);cmd.Parameters.AddWithValue("$n",n);
        Run("""
            INSERT INTO users(id,name) SELECT i+$offset+1,'u'||(i+$offset) FROM seq WHERE i+$offset<=$n;
            INSERT INTO api_keys(user_id,name,prefix,digest) SELECT i+$offset+1,'test','dummy',printf('%064X',(i+$offset)*3+j)
                FROM seq CROSS JOIN (SELECT 1 j UNION ALL SELECT 2 UNION ALL SELECT 3) WHERE i+$offset<=$n;
            """);
        tx.Commit();cmd.Transaction=null;
    }
    Console.WriteLine($"accounts={n} keys={3*n} elapsed={clock.Elapsed}");
    for(int i=0;i<n*10;i+=10000)
    {
        cmd.Parameters.Clear();cmd.Parameters.AddWithValue("$offset",i);cmd.Parameters.AddWithValue("$n",n);
        Run("""
            INSERT INTO usage_logs(created,user_id,model,channel,status,duration_ms,input,output,cost,stream,reference)
            SELECT unixepoch()-3600+(i+$offset)%3600,2+((i+$offset-1)%$n),'m','c',200,12,10,1,0,1,'r'||(i+$offset) FROM seq WHERE i+$offset<=$n*10;
            """);
        if(i%1000000==0) Console.WriteLine($"usage {i} elapsed={clock.Elapsed}");
    }
}
Console.WriteLine($"database={new FileInfo(g.Db).Length} bytes elapsed={clock.Elapsed}");
using var server=g.Launch();
await Until(()=>server.Exited || server.Lines.Any(x=>x.Contains("Now listening")),300);
if(server.Exited)throw new Exception("startup failed");
var perf=g.Call("/api/performance",File.ReadAllText(Path.Combine(g.Data,"admin.key")).Trim());
Console.WriteLine($"models={perf.Number("models")} users={perf.Number("users")} keys={perf.Number("keys")} managed={perf.Number("managedBytes")}");
if(perf.Number("keys")!=3*n || perf.Number("models")!=1000 || (long)Sql(g.Db,"select count(*) from usage_logs")! !=10*n)throw new Exception("scale mismatch");
