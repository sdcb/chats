using System.Text.Json.Serialization;

namespace Chats;

record Channel(long Id, string Name, string BaseUrl, bool Enabled, bool HasSecret, string Protocols, int Timeout, bool Retry, string? HealthPath, long Revision, string[] ReviewedModels, long? LastProbeMs);
record Model(long Id, string Name, long InputPrice, long OutputPrice, bool Enabled, Rates? Rates = null, int Context = 0, string? Display = null, long[]? Grants = null, string? Description = null, bool? Listed = null);
record Binding(long ModelId, long ChannelId, string Upstream, int Priority, int Weight, string Protocols, Rates? Rates, string[] Effective);
record RouteLoad(long Channel, int Active, int? Capacity);
enum UserRole { User = 1, Admin = 10, Root = 100 }
record Account(long Id, string Name, long Balance, bool Unlimited, bool Enabled, UserRole Role, string? Email = null)
{
    public bool Admin => Role is UserRole.Admin or UserRole.Root;
}
record KeyInfo(long Id, long UserId, string Name, string Prefix, bool Enabled, long? Expires, long? Budget, string? Models, string? Suffix, long? Created, bool Copyable, bool Restricted, long Spent, long? LastUsed);
record Hour(long HourStart, long Requests, long Errors, long Input, long Output, long Cost, long DurationMs);
record Entry(long Id, long Created, string User, string Model, string Channel, int Status, long DurationMs,
    long? TtftMs, long? Input, long? Output, long Cost, bool Stream, string? Request, string? Protocol, long Cached, long Expense, long Retries, long QueueMs, string? State, string? Evidence);
record Movement(long Created, string User, long Delta, long Balance, string Reason, long? UsageId);
record Overview(Channel[] Channels, Model[] Models, Binding[] Bindings, Account[] Users, KeyInfo[] Keys,
    Hour[] Hours, Entry[] Logs, Movement[] Ledger)
{
    public string Currency { get; init; } = "$";
    public int Decimals { get; init; } = 6;
    public ModelItem[] Available { get; init; } = [];
    public Profile? Me { get; init; }
}
record Change(long Id, string? Name, string? BaseUrl, string? Secret, bool Enabled, long InputPrice,
    long OutputPrice, long ModelId, long ChannelId, string? Upstream, int Priority,
    long UserId, bool Unlimited, long Amount, string? Password, string? Email, bool? Admin, long? Expires,
    string? Protocols, int? Timeout, bool Retry, int? Weight, Rates? Rates, int Context, string? Display, long[]? Grants, string? Scope, long Target, int Capacity, bool Fair, string? Mode, long? Budget, string[]? AllowedModels, string? HealthPath, string[]? CapabilityList, long? Revision, ModelReview[]? Reviews, long? PreviousBudget, string? Description = null, bool? Listed = null, UserRole? Role = null);
record Result(long Id, string? Key = null);
record Problem(string Message, string Type);
record AnthropicFailure(string Type, Problem Error);
record Failure(Problem Error);
record Health(string Status, string Version, bool Embedded);
record Settlement(long? Amount);
record ModelItem(string Id, string[] Capabilities, string[] Allowed, string Object = "model", long Created = 0, string Owned_by = "chats")
{
    public string[] Protocols => Allowed.Where(x => x is "chat" or "responses" or "messages").ToArray();
}
record ModelList(ModelItem[] Data, string Object = "list");
record Identity(long UserId, long? KeyId, bool CanSpend, UserRole Role = UserRole.User, string Name = "Admin")
{
    public bool Admin => Role is UserRole.Admin or UserRole.Root;
    public bool Root => Role == UserRole.Root;
}
sealed class Meter
{
    public long? Input, Output, Ttft, Charge, TotalInput;
    public int Active;
    public Pool[] Pools = [];
    public string ModelName = "";
    public bool Stream;
    public readonly HashSet<string> Counted = [];
    public required string Request, Protocol;
    public long Cached, Written, Retries, QueueMs = 0;
    public bool Uncertain, Incomplete, FinalUsage;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
[JsonSerializable(typeof(CapabilityReport))]
[JsonSerializable(typeof(CapabilityRequest))]
[JsonSerializable(typeof(DraftRequest))]
[JsonSerializable(typeof(DraftEvent))]
[JsonSerializable(typeof(LogRow))]
[JsonSerializable(typeof(LogRow[]))]
[JsonSerializable(typeof(LogReport))]
[JsonSerializable(typeof(LogGroup[]))]
[JsonSerializable(typeof(CapabilityDefinition[]))]
[JsonSerializable(typeof(ProbeDiagnostic))]
[JsonSerializable(typeof(Probe[]))]
[JsonSerializable(typeof(ProbeInput))]
[JsonSerializable(typeof(Entry[]))]
[JsonSerializable(typeof(Metrics))]
[JsonSerializable(typeof(AttemptInfo[]))]
[JsonSerializable(typeof(Pool))]
[JsonSerializable(typeof(SocketError))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(AnthropicFailure))]
[JsonSerializable(typeof(RouteLoad[]))]
[JsonSerializable(typeof(PoolBucket))]
[JsonSerializable(typeof(Dictionary<long, PoolBucket>))]
[JsonSerializable(typeof(PoolReport))]
[JsonSerializable(typeof(Dashboard))]
[JsonSerializable(typeof(Conversation))]
[JsonSerializable(typeof(Conversation[]))]
[JsonSerializable(typeof(ThreadView))]
[JsonSerializable(typeof(EditThread))]
[JsonSerializable(typeof(EditMessage))]
[JsonSerializable(typeof(Message))]
[JsonSerializable(typeof(Receipt))]

[JsonSerializable(typeof(Completion))]
[JsonSerializable(typeof(Settlement))]
[JsonSerializable(typeof(Pending[]))]
[JsonSerializable(typeof(Rates))]
[JsonSerializable(typeof(Login))]
[JsonSerializable(typeof(Report))]
[JsonSerializable(typeof(Product[]))]
[JsonSerializable(typeof(UsageRow[]))]
[JsonSerializable(typeof(Bill[]))]
[JsonSerializable(typeof(Summary[]))]
[JsonSerializable(typeof(Overview))]
[JsonSerializable(typeof(Change))]
[JsonSerializable(typeof(Result))]
[JsonSerializable(typeof(Failure))]
[JsonSerializable(typeof(Site))]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(ModelList))]
internal partial class Wire : JsonSerializerContext;
