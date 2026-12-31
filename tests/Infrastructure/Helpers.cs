using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Fixtures;

public static class Helpers
{
    public const string Secret = "fixture-upstream-only";
    public static void CheckRedaction(string text, params string[] sensitive)
    {
        if (sensitive.Any(text.Contains)) throw new InvalidDataException("Sensitive fixture value appeared in output.");
    }
    public static JsonObject Obj(params (string Key, JsonNode? Value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in fields) obj[key] = value?.DeepClone();
        return obj;
    }
    public static JsonObject With(this JsonNode node, params (string Key, JsonNode? Value)[] changes)
    {
        var obj = node.DeepClone().AsObject();
        foreach (var (key, value) in changes) obj[key] = value?.DeepClone();
        return obj;
    }
    public static string Text(this JsonNode n, string key) => n[key]!.GetValue<string>();
    public static long Number(this JsonNode n, string key) => n[key]!.GetValue<long>();
    public static bool Flag(this JsonNode n, string key) => n[key]!.GetValue<bool>();
    public static JsonArray Items(this JsonNode n, string key) => n[key]!.AsArray();
    public static async Task Until(Func<bool> condition, int seconds = 10,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? description = null)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed.TotalSeconds > seconds) throw new TimeoutException(description);
            await Task.Delay(50);
        }
    }
    public static SqliteConnection OpenDb(string path, bool create = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        db.Open();
        return db;
    }
    public static object? Sql(string path, string sql, bool create = false)
    {
        using var db = OpenDb(path, create);
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
