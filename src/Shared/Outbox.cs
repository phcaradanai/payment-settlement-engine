using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Pse.Shared;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
    };
    public static string Write(object value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new JsonException($"Expected {typeof(T).Name}, got null.");
}

public static class Outbox
{
    /// <summary>Call inside the transaction that changes state, so the event exists exactly when the change does.</summary>
    public static Task EnqueueAsync(NpgsqlConnection c, string eventType, Guid merchantId, Guid aggregateId, object payload) =>
        c.ExecuteAsync("""
            insert into ops.outbox (event_id, event_type, merchant_id, aggregate_id, payload, trace_parent)
            values (@EventId, @eventType, @merchantId, @aggregateId, @Payload::jsonb, @TraceParent)
            """, new { EventId = Guid.CreateVersion7(), eventType, merchantId, aggregateId, Payload = Json.Write(payload), TraceParent = Activity.Current?.Id });
}

public sealed record Actor(string Name, string Role, Guid? MerchantId = null, string? RequestId = null)
{
    public static readonly Actor System = new("system", "system");

    /// <summary>For the four-eyes rules. API keys can be named with capital letters, and names from the company's sign-in never have any.</summary>
    public bool Is(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
}

public static class Audit
{
    public static Task WriteAsync(NpgsqlConnection c, Actor actor, string action, string resource, Guid? merchantId = null,
        string outcome = "OK", string? reason = null, object? details = null) =>
        c.ExecuteAsync("""
            insert into ops.audit (actor, role, action, resource, merchant_id, outcome, reason, request_id, details)
            values (@Name, @Role, @action, @resource, @merchantId, @outcome, @reason, @RequestId, @Details::jsonb)
            """, new { actor.Name, actor.Role, action, resource, merchantId, outcome, reason, actor.RequestId, Details = details is null ? null : Json.Write(details) });
}
