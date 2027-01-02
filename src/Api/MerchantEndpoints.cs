using System.Text;
using Microsoft.AspNetCore.Mvc;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

/// <summary>The settlement that pays a payment out. Absent until someone prepares one, and again after that one was cancelled or refused.</summary>
public sealed record Payout(Guid BatchId, string Status, long NetMinor, DateTime? CompletedAt);
public sealed record PaymentDetail(Intent Payment, IReadOnlyList<Refund> Refunds, IReadOnlyList<Attempt> Attempts, Payout? Payout);
public sealed record Page<T>(IReadOnlyList<T> Items, Guid? NextBefore);
/// <param name="PreviousSecret">Set while a secret is being replaced: notifications are signed with both until then.</param>
public sealed record WebhookSettings(string? Url, string Secret, int SecretVersion, string? PreviousSecret, DateTime? PreviousUntil);
public sealed record WebhookTest(Guid EventId);
public sealed record MerchantDelivery(Guid EventId, string EventType, string Status, int Tries, int? LastStatus, string? LastError, DateTime CreatedAt, DateTime? DeliveredAt);
public sealed record WebhookUrlRequest(string? Url);
public sealed record RotateRequest(int? OverlapMinutes = null);
/// <param name="YourPassword">Of whoever asks, if it is a person of the shop and not a key.</param>
public sealed record RotateKeyRequest(int? OverlapMinutes = null, string? YourPassword = null);
public sealed record Caller(string Name, string Role, Guid? MerchantId);

public static class MerchantEndpoints
{
    public static void Map(WebApplication app)
    {
        var payments = app.MapGroup("/v1/payment-intents").WithTags("Payments").Roles(Roles.Merchant);
        payments.MapPost("/", (CreateIntentRequest body, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, PaymentService s, ProviderOptions provider) =>
            {
                provider.RequireSandboxFor(body.SandboxScenario);
                return Send(h, s.CreateAsync(h.Actor(), Key(key), body));
            })
            .Produces<Intent>(201).ProducesProblem(409).ProducesProblem(422).WithSummary("Create a payment intent");
        payments.MapPost("/{id:guid}/authorize", (Guid id, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, PaymentService s) => Send(h, s.AuthorizeAsync(h.Actor(), id, Key(key))))
            .Produces<Intent>().Produces<Intent>(202).ProducesProblem(409).WithSummary("Reserve the amount at the provider").WithDescription("202 means the outcome is not known yet. Poll the payment or repeat the request with the same key.");
        payments.MapPost("/{id:guid}/capture", (Guid id, CaptureRequest? body, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, PaymentService s) => Send(h, s.CaptureAsync(h.Actor(), id, Key(key), body ?? new(null))))
            .Produces<Intent>().Produces<Intent>(202).ProducesProblem(409).ProducesProblem(422).WithSummary("Capture up to the authorized amount, once");
        payments.MapPost("/{id:guid}/void", (Guid id, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, PaymentService s) => Send(h, s.VoidAsync(h.Actor(), id, Key(key))))
            .Produces<Intent>().Produces<Intent>(202).ProducesProblem(409).WithSummary("Release an uncaptured payment");
        payments.MapPost("/{id:guid}/refunds", (Guid id, RefundRequest? body, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, PaymentService s) => Send(h, s.RefundAsync(h.Actor(), id, Key(key), body ?? new(null, null))))
            .Produces<Refund>().Produces<Refund>(202).ProducesProblem(409).ProducesProblem(422).WithSummary("Refund all or part of a captured payment");

        payments.MapGet("/{id:guid}", async (Guid id, HttpContext h, Db db, AccessService access, CancellationToken ct) =>
        {
            var actor = h.Actor();
            var detail = await ReadAsync(db, id, ct);
            if (detail is not null && detail.Payment.MerchantId == actor.MerchantId) return Results.Ok(detail);
            // Same 404 either way, so an ID from another merchant is not confirmed to exist. The attempt itself is recorded.
            if (detail is not null) await access.DenyAsync(actor, "auth.cross_tenant", $"payment:{id}", "belongs to another merchant");
            throw DomainException.NotFound("Payment intent");
        }).Produces<PaymentDetail>().ProducesProblem(404).WithSummary("Read a payment with its refunds and provider attempts");

        payments.MapGet("/", (string? status, string? reference, Guid? before, int? limit, HttpContext h, Db db, CancellationToken ct) => ListAsync(db, h.Actor().MerchantId, status, reference, before, limit, ct))
            .WithSummary("List payments, newest first").WithDescription("reference finds payments whose order reference starts with this text, ignoring case.");

        app.MapGet("/v1/me", (HttpContext h) => new Caller(h.Actor().Name, h.Actor().Role, h.Actor().MerchantId)).Roles(Roles.Merchant, Roles.Cashier, Roles.Operator, Roles.Approver, Roles.Auditor)
            .WithTags("Access").WithSummary("Read who an API key belongs to and what it may do");

        var self = app.MapGroup("/v1/merchant").WithTags("Merchant").Roles(Roles.Merchant);
        self.MapGet("/webhook", (HttpContext h, Db db, NotificationOptions options, CancellationToken ct) => SettingsAsync(h, db, options, ct)).WithSummary("Read the notification URL and signing secret");
        self.MapPost("/webhook/secret/rotate", async (RotateRequest? body, HttpContext h, AccessService access, Db db, NotificationOptions options, CancellationToken ct) =>
        {
            await access.RotateWebhookSecretAsync(h.Actor(), h.Actor().MerchantId!.Value, Overlap(body?.OverlapMinutes, 1440));
            return await SettingsAsync(h, db, options, ct);
        }).ProducesProblem(422).WithSummary("Replace the signing secret").WithDescription("Until the overlap is over (a day, unless overlap_minutes says otherwise), every notification is signed with both secrets.");
        self.MapPost("/webhook/test", async (HttpContext h, Db db) =>
        {
            var test = new WebhookTest(Guid.CreateVersion7());
            if (await db.SingleOrDefaultAsync<int>("select count(*)::int from ops.notification_delivery where merchant_id = @MerchantId and event_type = 'webhook.test' and created_at > clock_timestamp() - interval '1 minute'", new { h.Actor().MerchantId }) >= 10)
                throw new DomainException(429, "too_many_tests", "That is ten tests within a minute. Look at the results of those first.");
            var queued = await db.ExecuteAsync("""
                insert into ops.notification_delivery (id, event_id, merchant_id, event_type, payload, status)
                select gen_random_uuid(), @EventId, id, 'webhook.test', '{"message":"This is a test. Nothing happened."}', 'PENDING' from pay.merchant where id = @MerchantId and webhook_url is not null
                """, new { test.EventId, h.Actor().MerchantId });
            return queued == 1 ? Results.Json(test, statusCode: 202) : throw DomainException.Conflict("no_webhook_url", "Set a notification URL first.");
        }).Produces<WebhookTest>(202).ProducesProblem(409).ProducesProblem(429).WithSummary("Send a test notification").WithDescription("At most ten a minute.");
        self.MapGet("/webhook/deliveries", (int? limit, HttpContext h, Db db, CancellationToken ct) => db.QueryAsync<MerchantDelivery>("""
            select event_id, event_type, status, tries, last_status, last_error, created_at, delivered_at from ops.notification_delivery where merchant_id = @MerchantId order by created_at desc limit @Size
            """, new { h.Actor().MerchantId, Size = Math.Clamp(limit ?? 50, 1, 500) }, ct)).WithSummary("List recent notifications and what your receiver answered");
        self.MapPut("/webhook", async (WebhookUrlRequest body, HttpContext h, AccessService access) => { await access.SetWebhookUrlAsync(h.Actor(), h.Actor().MerchantId!.Value, body.Url); return Results.NoContent(); })
            .ProducesProblem(422).WithSummary("Change the notification URL").WithDescription("Which addresses are allowed depends on the installation: a fixed list, or any https address on the public internet.");
        self.MapPost("/api-keys/rotate", async (RotateKeyRequest? body, HttpContext h, AccessService access, ShopAccounts accounts) =>
        {
            if (!await accounts.ConfirmAsync(ShopEndpoints.OwnToken(h), body?.YourPassword, ShopEndpoints.From(h))) throw ShopAccounts.NotConfirmed();
            return await access.RotateKeyAsync(h.Actor(), h.Actor().MerchantId!.Value, Overlap(body?.OverlapMinutes, 60));
        }).ProducesProblem(403).ProducesProblem(422).ProducesProblem(429).WithSummary("Issue a new API key and let the old ones expire").WithDescription("The new token is shown once. A person of the shop has to give your_password.");

        app.MapPost("/v1/webhooks/mock", async (HttpRequest request, WebhookInbox inbox) =>
        {
            const int limit = 64 * 1024;
            if (request.ContentLength > limit) return Results.StatusCode(413);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            for (int n; (n = await request.Body.ReadAsync(chunk)) > 0;)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > limit) return Results.StatusCode(413);
            }
            var result = await inbox.ReceiveAsync(buffer.ToArray(), request.Headers[Signatures.Header]);
            return Results.Ok(new { received = true, duplicate = result == IntakeResult.Duplicate });
        }).Open().WithTags("Webhooks").Produces(200).ProducesProblem(401).ProducesProblem(409).ProducesProblem(422)
          .WithSummary("Receive a provider event").WithDescription("Signed with HMAC-SHA256 over the raw body in the Pse-Signature header. Acknowledged once stored.");
    }

    private static TimeSpan Overlap(int? wanted, int standard) => (wanted ?? standard) is >= 0 and <= 10_080 and var minutes ? TimeSpan.FromMinutes(minutes)
        : throw DomainException.Invalid("invalid_overlap", "overlap_minutes must be from 0 to 10080.");

    private static async Task<WebhookSettings> SettingsAsync(HttpContext h, Db db, NotificationOptions options, CancellationToken ct)
    {
        var id = h.Actor().MerchantId!.Value;
        var (url, version, until) = await db.SingleOrDefaultAsync<(string?, int, DateTime?)>("select webhook_url, webhook_secret_version, webhook_previous_until from pay.merchant where id = @id", new { id }, ct);
        var secrets = options.SecretsOf(id, version, until);
        return new WebhookSettings(url, secrets[0], version, secrets.ElementAtOrDefault(1), secrets.Length > 1 ? until : null);
    }

    public static async Task<PaymentDetail?> ReadAsync(Db db, Guid id, CancellationToken ct)
    {
        var payment = await db.SingleOrDefaultAsync<Intent>("select * from pay.payment_intent where id = @id", new { id }, ct);
        if (payment is null) return null;
        return new PaymentDetail(payment, await db.QueryAsync<Refund>("select * from pay.refund where intent_id = @id order by id", new { id }, ct),
            await db.QueryAsync<Attempt>("select * from pay.attempt where intent_id = @id order by id", new { id }, ct),
            await db.SingleOrDefaultAsync<Payout>("select b.id as batch_id, b.status, t.net_minor, b.completed_at from settle.item t join settle.batch b on b.id = t.batch_id where t.intent_id = @id and t.released_at is null", new { id }, ct));
    }

    public static async Task<Page<Intent>> ListAsync(Db db, Guid? merchantId, string? status, string? reference, Guid? before, int? limit, CancellationToken ct)
    {
        var size = Math.Clamp(limit ?? 50, 1, 500);
        if (string.IsNullOrWhiteSpace(reference)) reference = null;
        // Built from constants only. Optional filters are left out rather than written as "x is null or", which would defeat the index.
        var where = string.Join(" and ", new[]
        {
            merchantId is null ? null : "merchant_id = @merchantId", status is null ? null : "status = @status", before is null ? null : "id < @before",
            // From the prefix up to the prefix followed by the last character there is.
            reference is null ? null : "lower(reference) collate \"C\" >= lower(@reference) and lower(reference) collate \"C\" < lower(@reference) || chr(1114111)",
        }.Where(x => x is not null).DefaultIfEmpty("true"));
        var rows = await db.QueryAsync<Intent>($"select * from pay.payment_intent where {where} order by id desc limit @size", new { merchantId, status, reference = reference?.Trim(), before, size }, ct);
        return new Page<Intent>(rows, rows.Count == size ? rows[^1].Id : null);
    }

    internal static string Key(string? key) => key is { Length: > 0 and <= 200 } && key.All(c => c is > ' ' and < (char)127) ? key
        : throw new DomainException(400, "idempotency_key_required", "Send an Idempotency-Key header of 1 to 200 visible ASCII characters.");

    private static async Task<IResult> Send(HttpContext context, Task<StoredResponse> work)
    {
        var r = await work;
        if (r.Replayed) context.Response.Headers["Idempotent-Replayed"] = "true";
        if (r.StatusCode == 202) context.Response.Headers.RetryAfter = "1";
        return Results.Text(r.Body, "application/json", Encoding.UTF8, r.StatusCode);
    }
}
