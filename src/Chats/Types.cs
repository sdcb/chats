using System.Text.Json.Serialization;

namespace Chats;

record Channel(long Id, string Name, string BaseUrl, bool Enabled, bool HasSecret);
record Model(long Id, string Name, long InputPrice, long OutputPrice, bool Enabled);
record Binding(long ModelId, long ChannelId, string Upstream, int Priority);
record Account(long Id, string Name, long Balance, bool Unlimited, bool Enabled,bool Admin=false,string? Email=null);
record KeyInfo(long Id, long UserId, string Name, string Prefix, bool Enabled,long? Expires=null);
record Hour(long HourStart, long Requests, long Errors, long Input, long Output, long Cost, long DurationMs);
record Entry(long Id, long Created, string User, string Model, string Channel, int Status, long DurationMs,
    long? TtftMs, long? Input, long? Output, long Cost, bool Stream);
record Movement(long Created, string User, long Delta, long Balance, string Reason, long? UsageId);
record Overview(Channel[] Channels, Model[] Models, Binding[] Bindings, Account[] Users, KeyInfo[] Keys,
    Hour[] Hours, Entry[] Logs, Movement[] Ledger) { public Profile? Me {get;init;} }
record Change(long Id, string? Name, string? BaseUrl, string? Secret, bool Enabled, long InputPrice,
    long OutputPrice, long ModelId, long ChannelId, string? Upstream, int Priority,
    long UserId, bool Unlimited, long Amount,string? Password,string? Email,bool Admin,long? Expires);
record Result(long Id, string? Key = null);
record Problem(string Message, string Type);
record Failure(Problem Error);
record Health(string Status, string Version, bool Embedded);
record ModelItem(string Id, string Object = "model", long Created = 0, string Owned_by = "chats");
record ModelList(ModelItem[] Data, string Object = "list");
record Identity(long UserId, long? KeyId, bool CanSpend,bool Admin=false);
record Destination(string Channel, string BaseUrl, string Secret, string Upstream, long InputPrice, long OutputPrice);
sealed class Meter
{
    public long? Input, Output, Ttft;
    public bool Stream;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Login))]
[JsonSerializable(typeof(Report))]
[JsonSerializable(typeof(Overview))]
[JsonSerializable(typeof(Change))]
[JsonSerializable(typeof(Result))]
[JsonSerializable(typeof(Failure))]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(ModelList))]
internal partial class Wire : JsonSerializerContext;
