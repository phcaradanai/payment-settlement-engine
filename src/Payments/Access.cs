using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Payments;

public static class Roles
{
    /// <summary>A cashier belongs to a shop like a merchant does, and may sell and nothing else.</summary>
    public const string Cashier = "cashier";
    public const string Merchant = "merchant", Operator = "operator", Approver = "approver", Auditor = "auditor";
}

public sealed record IssuedKey(Guid Id, string Token);

public sealed class ApiKeyRow
{
    public Guid Id { get; init; }
    public string Prefix { get; init; } = "";
    public string Role { get; init; } = "";
    public Guid? MerchantId { get; init; }
    public string Actor { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public DateTime? RevokedAt { get; init; }
}

public sealed class NotificationOptions
{
    /// <summary>host:port pairs that may receive merchant notifications, wherever they are. Everything else is refused, unless the next setting is on.</summary>
    public string[] AllowedHosts { get; set; } = [];
    /// <summary>
    /// Merchants may also name any https address on the public internet. Our own network stays out of reach: see <see cref="PublicInternet"/>.
    /// Off by default, so that a demo sends nothing to strangers.
    /// </summary>
    public bool AllowPublicHosts { get; set; }
    public string MasterSecret { get; set; } = "";
    public int MaxTries { get; set; } = 6;
    public int BaseDelayMs { get; set; } = 1000;
    /// <summary>The wait doubles after every failure up to this. Six tries one second apart suit a demo. In production, 20 tries from 5 seconds up to 6 hours last almost two days.</summary>
    public int MaxDelayMinutes { get; set; } = 360;

    /// <summary>Checked when a URL is registered and again right before every delivery. Where a public name leads is checked at every connection.</summary>
    public bool IsAllowed(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.OriginalString.Length <= 2000 &&
        (IsListed(uri.IdnHost, uri.Port) || (AllowPublicHosts && PublicInternet.MayBeAt(uri)));
    public bool IsListed(string host, int port) => AllowedHosts.Contains($"{host}:{port}", StringComparer.OrdinalIgnoreCase);

    /// <summary>The secrets that sign a notification now. While one is being replaced, the old one comes second.</summary>
    public string[] SecretsOf(Guid merchantId, int version, DateTime? previousUntil) =>
        [.. Enumerable.Range(0, version > 1 && previousUntil > DateTime.UtcNow ? 2 : 1).Select(i => Signatures.DeriveMerchantSecret(MasterSecret, merchantId, version - i))];
}

/// <summary>
/// Tokens look like pse_{prefix}_{secret}. Only the SHA-256 is stored; the secret has 256 random bits, so a slow hash adds nothing.
/// Every request reads the row, which is what makes revocation immediate.
/// </summary>
public sealed class AccessService(Db db, NotificationOptions notifications, AccessOptions options)
{
    public enum Failure { None, Unknown, Revoked, Expired, StaffKey }

    // When each rejected key was last written to the audit trail. Only keys that once worked get this far, so it cannot grow without limit.
    private readonly ConcurrentDictionary<string, long> rejected = new();

    public async Task<(Actor? Actor, Failure Failure)> AuthenticateAsync(string? token, string? requestId, CancellationToken ct)
    {
        if (token is not { Length: > 0 and <= 200 } || token.Split('_') is not ["pse", { Length: > 0 } prefix, { Length: > 0 }]) return (null, Failure.Unknown);
        var row = await db.SingleOrDefaultAsync<(string? Actor, byte[] Hash, string Role, Guid? MerchantId, DateTime? ExpiresAt, DateTime? RevokedAt)>("""
            select k.actor, k.secret_hash, k.role, k.merchant_id, k.expires_at, k.revoked_at from pay.api_key k
            left join pay.merchant m on m.id = k.merchant_id where k.prefix = @prefix and coalesce(m.active, true)
            """, new { prefix }, ct);
        if (row.Actor is null || !CryptographicOperations.FixedTimeEquals(row.Hash, Hash(token))) return (null, Failure.Unknown);
        var actor = new Actor(row.Actor, row.Role, row.MerchantId, requestId);
        var isRefused = row.Role != Roles.Merchant && !options.StaffKeys;
        if (row.RevokedAt is not null || row.ExpiresAt < DateTime.UtcNow || isRefused)
        {
            var failure = row.RevokedAt is not null ? Failure.Revoked : isRefused ? Failure.StaffKey : Failure.Expired;
            var reason = failure switch { Failure.Revoked => "revoked", Failure.StaffKey => "staff keys are off", _ => "expired" };
            // The audit trail is never deleted. A client that keeps using an old key gets one row a minute; the metric counts every request.
            if (IsFirstThisMinute($"{prefix} {reason}")) await DenyAsync(actor, "auth.key_rejected", $"api_key:{prefix}", reason);
            else CountFailure(reason);
            return (null, failure);
        }
        return (actor, Failure.None);
    }

    public async Task DenyAsync(Actor actor, string action, string resource, string reason)
    {
        CountFailure(reason);
        await using var c = await db.OpenAsync();
        await Audit.WriteAsync(c, actor, action, resource, actor.MerchantId, "DENIED", reason);
    }

    private static void CountFailure(string reason) => Telemetry.AuthFailures.Add(1, new KeyValuePair<string, object?>("reason", reason));

    private bool IsFirstThisMinute(string key)
    {
        var now = Environment.TickCount64;
        while (true)
        {
            if (rejected.TryAdd(key, now)) return true;
            if (!rejected.TryGetValue(key, out var last)) continue;
            if (now - last < 60_000) return false;
            if (rejected.TryUpdate(key, now, last)) return true;
        }
    }

    /// <param name="fixedToken">Only for seeded demo keys. Everything else is random.</param>
    public static async Task<IssuedKey> IssueAsync(NpgsqlConnection c, string role, Guid? merchantId, string actorName, string? fixedToken = null)
    {
        var token = fixedToken ?? $"pse_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))}";
        var id = Guid.CreateVersion7();
        await c.ExecuteAsync("insert into pay.api_key (id, prefix, secret_hash, role, merchant_id, actor) values (@id, @Prefix, @Hash, @role, @merchantId, @actorName)",
            new { id, Prefix = token.Split('_')[1], Hash = Hash(token), role, merchantId, actorName });
        return new IssuedKey(id, token);
    }

    public Task<Guid> CreateMerchantAsync(Actor by, string name, int feeBps, string? webhookUrl, Guid? id = null, long receivableLimitMinor = 0, string category = "other")
    {
        RequireAllowed(webhookUrl);
        return db.InTransactionAsync(c => InsertMerchantAsync(c, by, id ?? Guid.CreateVersion7(), name, category, feeBps, webhookUrl, receivableLimitMinor));
    }

    internal static async Task<Guid> InsertMerchantAsync(NpgsqlConnection c, Actor by, Guid merchantId, string name, string category, int feeBps, string? webhookUrl, long receivableLimitMinor)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120) throw DomainException.Invalid("invalid_name", "name must be 1 to 120 characters.");
        if (feeBps is < 0 or > 5000) throw DomainException.Invalid("invalid_fee", "fee_bps must be from 0 to 5000.");
        if (!ShopCategory.All.Contains(category)) throw DomainException.Invalid("invalid_category", $"category must be one of: {string.Join(", ", ShopCategory.All)}.");
        RequireLimit(receivableLimitMinor);
        await c.ExecuteAsync("insert into pay.merchant (id, name, category, fee_bps, webhook_url, receivable_limit_minor) values (@merchantId, @name, @category, @feeBps, @webhookUrl, @receivableLimitMinor)", new { merchantId, name, category, feeBps, webhookUrl, receivableLimitMinor });
        await LedgerService.OpenMerchantAccountsAsync(c, merchantId);
        await Audit.WriteAsync(c, by, "merchant.create", $"merchant:{merchantId}", merchantId);
        return merchantId;
    }

    /// <summary>How far a merchant may go into debt with us, for refunds of money they already have. A credit decision, so it needs a reason.</summary>
    public Task SetReceivableLimitAsync(Actor by, Guid merchantId, long limitMinor, string? reason)
    {
        RequireLimit(limitMinor);
        if (string.IsNullOrWhiteSpace(reason)) throw DomainException.Invalid("reason_required", "A reason is required.");
        return db.InTransactionAsync(async c =>
        {
            var old = await c.QuerySingleOrDefaultAsync<long?>("select receivable_limit_minor from pay.merchant where id = @merchantId for no key update", new { merchantId }) ?? throw DomainException.NotFound("Merchant");
            await c.ExecuteAsync("update pay.merchant set receivable_limit_minor = @limitMinor where id = @merchantId", new { merchantId, limitMinor });
            await Audit.WriteAsync(c, by, "merchant.receivable_limit", $"merchant:{merchantId}", merchantId, reason: reason, details: new { old, now = limitMinor });
        });
    }

    private static void RequireLimit(long limitMinor)
    {
        if (limitMinor is < 0 or > 1_000_000_000_000) throw DomainException.Invalid("invalid_limit", "receivable_limit_minor must be from 0 to 1000000000000.");
    }

    public Task SetWebhookUrlAsync(Actor by, Guid merchantId, string? url)
    {
        RequireAllowed(url);
        return db.InTransactionAsync(async c =>
        {
            if (await c.ExecuteAsync("update pay.merchant set webhook_url = @url where id = @merchantId", new { url, merchantId }) == 0) throw DomainException.NotFound("Merchant");
            await Audit.WriteAsync(c, by, "merchant.webhook_url", $"merchant:{merchantId}", merchantId, details: new { url });
        });
    }

    /// <summary>A new signing secret. For the overlap, notifications carry a signature for the old one too, so the merchant can change over without a gap.</summary>
    public Task RotateWebhookSecretAsync(Actor by, Guid merchantId, TimeSpan overlap) => db.InTransactionAsync(async c =>
    {
        var version = await c.QuerySingleOrDefaultAsync<int?>("""
            update pay.merchant set webhook_secret_version = webhook_secret_version + 1, webhook_previous_until = now() + @overlap where id = @merchantId returning webhook_secret_version
            """, new { merchantId, overlap }) ?? throw DomainException.NotFound("Merchant");
        await Audit.WriteAsync(c, by, "merchant.webhook_secret", $"merchant:{merchantId}", merchantId, details: new { version, overlap_minutes = (int)overlap.TotalMinutes });
    });

    public Task<IssuedKey> RotateKeyAsync(Actor by, Guid merchantId, TimeSpan overlap) => db.InTransactionAsync(async c =>
    {
        // The old keys keep working for the overlap, so a merchant can deploy the new one without downtime.
        await c.ExecuteAsync("""
            update pay.api_key set expires_at = least(coalesce(expires_at, 'infinity'), now() + @overlap)
            where merchant_id = @merchantId and revoked_at is null
            """, new { merchantId, overlap });
        var actorName = await c.QuerySingleOrDefaultAsync<string>("select name from pay.merchant where id = @merchantId", new { merchantId }) ?? throw DomainException.NotFound("Merchant");
        var key = await IssueAsync(c, Roles.Merchant, merchantId, actorName);
        await Audit.WriteAsync(c, by, "api_key.rotate", $"api_key:{key.Id}", merchantId, details: new { overlap_minutes = (int)overlap.TotalMinutes });
        return key;
    });

    public Task RevokeKeyAsync(Actor by, Guid keyId, string reason) => db.InTransactionAsync(async c =>
    {
        if (string.IsNullOrWhiteSpace(reason)) throw DomainException.Invalid("reason_required", "A reason is required.");
        var key = await c.QuerySingleOrDefaultAsync<ApiKeyRow>("update pay.api_key set revoked_at = now() where id = @keyId and revoked_at is null returning *", new { keyId })
            ?? throw DomainException.NotFound("Active API key");
        await Audit.WriteAsync(c, by, "api_key.revoke", $"api_key:{key.Prefix}", key.MerchantId, reason: reason);
    });

    private void RequireAllowed(string? url)
    {
        if (url is not null && !notifications.IsAllowed(url))
            throw DomainException.Invalid("webhook_destination_not_allowed", notifications.AllowPublicHosts ? "Give an https address on port 443 with a public host name." : "Notifications may only be sent to allowlisted destinations.");
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
