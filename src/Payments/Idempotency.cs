using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;
using Pse.Shared;

namespace Pse.Payments;

public sealed class IdempotencyRecord
{
    public byte[] RequestHash { get; init; } = [];
    public string Status { get; init; } = "";
    public Guid ResourceId { get; init; }
    public int? ResponseCode { get; init; }
    public string? ResponseBody { get; init; }
}

/// <summary>
/// Key scope: merchant + operation. The record is written in the same transaction as the work it protects, so a request
/// that is rejected leaves no record and the key can be used again.
/// </summary>
public static class Idempotency
{
    public static byte[] Hash(string operation, Guid resource, object request) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{operation}\n{resource}\n{Json.Write(request)}"));

    /// <returns>Null when this caller owns the key; otherwise the existing record.</returns>
    public static async Task<IdempotencyRecord?> BeginAsync(NpgsqlConnection c, Guid merchantId, string operation, string key, byte[] hash, Guid resourceId)
    {
        // If another transaction is inserting the same key, this waits for it to commit or roll back.
        var inserted = await c.ExecuteAsync("""
            insert into pay.idempotency (merchant_id, operation, key, request_hash, status, resource_id)
            values (@merchantId, @operation, @key, @hash, 'IN_PROGRESS', @resourceId)
            on conflict do nothing
            """, new { merchantId, operation, key, hash, resourceId });
        if (inserted == 1) return null;

        var existing = await GetAsync(c, merchantId, operation, key)
            ?? throw DomainException.Conflict("idempotency_retry", "The first request with this key was rejected while this one waited. Retry.");
        if (!CryptographicOperations.FixedTimeEquals(existing.RequestHash, hash))
            throw DomainException.Conflict("idempotency_key_reused", "This Idempotency-Key was already used with a different request.");
        return existing;
    }

    public static Task<IdempotencyRecord?> GetAsync(NpgsqlConnection c, Guid merchantId, string operation, string key) =>
        c.QuerySingleOrDefaultAsync<IdempotencyRecord>("""
            select request_hash, status, resource_id, response_code, response_body from pay.idempotency
            where merchant_id = @merchantId and operation = @operation and key = @key
            """, new { merchantId, operation, key });

    public static Task CompleteAsync(NpgsqlConnection c, Guid merchantId, string operation, string key, int code, string body) =>
        c.ExecuteAsync("""
            update pay.idempotency set status = 'COMPLETED', response_code = @code, response_body = @body, completed_at = clock_timestamp()
            where merchant_id = @merchantId and operation = @operation and key = @key and status = 'IN_PROGRESS'
            """, new { merchantId, operation, key, code, body });

    /// <summary>
    /// Only finished records expire, counted from when they finished. A request can stay unresolved for longer than the retention,
    /// and its answer has to be there for the merchant who repeats it afterwards.
    /// </summary>
    public static Task<int> PurgeAsync(Db db, TimeSpan retention, CancellationToken ct) =>
        db.ExecuteAsync("""
            delete from pay.idempotency where (merchant_id, operation, key) in (
                select merchant_id, operation, key from pay.idempotency
                where status = 'COMPLETED' and completed_at < now() - @retention limit 1000)
            """, new { retention }, ct);
}
