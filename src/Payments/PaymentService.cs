using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Payments;

public sealed record CreateIntentRequest(string? Reference, long? AmountMinor, string? Currency, string? SandboxScenario = null);
public sealed record CaptureRequest(long? AmountMinor = null);
public sealed record RefundRequest(long? AmountMinor = null, string? Reason = null);

/// <summary>Lets the settlement module judge a refund without the payment module knowing its tables.</summary>
public interface IRefundGuard
{
    /// <summary>Called while the intent row is locked. Throws if the refund has to wait or nobody could cover it.</summary>
    /// <returns>Whether the payment was already paid out, so that the merchant owes us their share of the refund. See ADR 0008.</returns>
    Task<bool> RequireCoverAsync(NpgsqlConnection c, Intent intent, long amountMinor);
}

public sealed class PaymentService(Db db, AttemptEngine attempts, IRefundGuard refundGuard, ProviderOptions provider)
{
    /// <summary>THB 10 million. Keeps every sum in this lab far away from the 64-bit limit.</summary>
    public const long MaxAmountMinor = 1_000_000_000;

    public Task<StoredResponse> CreateAsync(Actor merchant, string key, CreateIntentRequest request)
    {
        var merchantId = merchant.MerchantId!.Value;
        provider.RequireEnabled();
        if (request.AmountMinor is not (> 0 and <= MaxAmountMinor))
            throw DomainException.Invalid("invalid_amount", $"amount_minor must be an integer from 1 to {MaxAmountMinor}.");
        if (request.Currency != LedgerService.Currency) throw DomainException.Invalid("unsupported_currency", "Only THB is supported.");
        if (string.IsNullOrWhiteSpace(request.Reference) || request.Reference.Length > 100) throw DomainException.Invalid("invalid_reference", "reference must be 1 to 100 characters.");
        if (request.SandboxScenario is { Length: > 200 }) throw DomainException.Invalid("invalid_scenario", "sandbox_scenario is too long.");

        return db.InTransactionAsync(async c =>
        {
            var id = Guid.CreateVersion7();
            var existing = await Idempotency.BeginAsync(c, merchantId, "create", key, Idempotency.Hash("create", Guid.Empty, request), id);
            if (existing is not null) return new StoredResponse(existing.ResponseCode!.Value, existing.ResponseBody!, true);
            var intent = await InsertIntentAsync(c, id, merchantId, request.Reference, request.AmountMinor.Value, request.SandboxScenario);
            var body = Json.Write(intent);
            await Idempotency.CompleteAsync(c, merchantId, "create", key, 201, body);
            return new StoredResponse(201, body, false);
        });
    }

    internal Task<Intent> InsertIntentAsync(NpgsqlConnection c, Guid id, Guid merchantId, string reference, long amountMinor, string? scenario) => c.QuerySingleAsync<Intent>("""
        insert into pay.payment_intent (id, merchant_id, reference, amount_minor, currency, status, fee_bps, sandbox_scenario)
        select @id, m.id, @reference, @amountMinor, @Currency, 'CREATED', m.fee_bps, @scenario from pay.merchant m where m.id = @merchantId
        returning *
        """, new { id, merchantId, reference, amountMinor, LedgerService.Currency, scenario });

    public Task<StoredResponse> AuthorizeAsync(Actor merchant, Guid intentId, string key) =>
        StartAsync(merchant, intentId, "authorize", key, new { }, async (c, intent) =>
        {
            await MoveAsync(c, intent, IntentTrigger.AuthorizeRequested, "authorized");
            return NewAttempt(intent, Operation.Authorize, intent.AmountMinor, null);
        });

    public Task<StoredResponse> CaptureAsync(Actor merchant, Guid intentId, string key, CaptureRequest request) =>
        StartAsync(merchant, intentId, "capture", key, request, async (c, intent) =>
        {
            var next = IntentStateMachine.Next(intent.Status, IntentTrigger.CaptureRequested);
            if (next is not null && (request.AmountMinor ?? intent.AuthorizedMinor) is var amount && (amount <= 0 || amount > intent.AuthorizedMinor))
                throw DomainException.Invalid("capture_exceeds_authorized", $"amount_minor must be from 1 to {intent.AuthorizedMinor}.");
            await MoveAsync(c, intent, IntentTrigger.CaptureRequested, "captured");
            return NewAttempt(intent, Operation.Capture, request.AmountMinor ?? intent.AuthorizedMinor, intent.ProviderAuthRef);
        });

    public Task<StoredResponse> VoidAsync(Actor merchant, Guid intentId, string key) =>
        StartAsync(merchant, intentId, "void", key, new { }, async (c, intent) =>
        {
            await MoveAsync(c, intent, IntentTrigger.VoidRequested, "voided");
            // Nothing was reserved at the provider yet, so there is nothing to ask it.
            return intent.Status == IntentStatus.Created ? null : NewAttempt(intent, Operation.Void, intent.AuthorizedMinor, intent.ProviderAuthRef);
        });

    public Task<StoredResponse> RefundAsync(Actor merchant, Guid intentId, string key, RefundRequest request)
    {
        if (request.Reason is { Length: > 200 }) throw DomainException.Invalid("invalid_reason", "reason is limited to 200 characters.");
        return StartAsync(merchant, intentId, "refund", key, request, async (c, intent) =>
        {
            if (intent.Status != IntentStatus.Captured) throw DomainException.Conflict("illegal_transition", $"A {intent.Status} payment cannot be refunded.");
            var available = intent.CapturedMinor - intent.RefundedMinor - intent.RefundPendingMinor;
            var amount = request.AmountMinor ?? available;
            if (amount <= 0 || amount > available) throw DomainException.Invalid("refund_exceeds_captured", $"At most {available} can still be refunded.");
            // The intent row is locked. Creating a settlement batch takes the same lock, so exactly one of the two sees the other.
            var afterPayout = await refundGuard.RequireCoverAsync(c, intent, amount);

            var refundId = Guid.CreateVersion7();
            await c.ExecuteAsync("""
                insert into pay.refund (id, intent_id, merchant_id, amount_minor, status, reason, idempotency_key, after_payout)
                values (@refundId, @Id, @MerchantId, @amount, 'PENDING', @Reason, @key, @afterPayout);
                update pay.payment_intent set refund_pending_minor = refund_pending_minor + @amount, version = version + 1, updated_at = clock_timestamp() where id = @Id
                """, new { refundId, intent.Id, intent.MerchantId, amount, request.Reason, key, afterPayout });
            var captureRef = await c.QuerySingleAsync<string>("select provider_ref from pay.attempt where intent_id = @Id and operation = 'CAPTURE' and status = 'SUCCEEDED'", new { intent.Id });
            return NewAttempt(intent, Operation.Refund, amount, captureRef, refundId);
        });
    }

    /// <summary>The three steps of ADR 0002: write the attempt and commit, call the provider, apply the outcome.</summary>
    private async Task<StoredResponse> StartAsync(Actor merchant, Guid intentId, string operation, string key, object request,
        Func<NpgsqlConnection, Intent, Task<Attempt?>> prepare)
    {
        var merchantId = merchant.MerchantId!.Value;
        provider.RequireEnabled(); // Otherwise it would stay without an answer forever.
        var (attempt, done) = await db.InTransactionAsync(async c =>
        {
            var existing = await Idempotency.BeginAsync(c, merchantId, operation, key, Idempotency.Hash(operation, intentId, request), intentId);
            if (existing is { Status: "COMPLETED" }) return ((Attempt?)null, (StoredResponse?)new StoredResponse(existing.ResponseCode!.Value, existing.ResponseBody!, true));
            if (existing is not null) return (null, null);

            var intent = await c.QuerySingleOrDefaultAsync<Intent>("select * from pay.payment_intent where id = @intentId and merchant_id = @merchantId for update", new { intentId, merchantId })
                ?? throw DomainException.NotFound("Payment intent");
            var prepared = await prepare(c, intent);
            if (prepared is null)
            {
                var body = Json.Write(await c.QuerySingleAsync<Intent>("select * from pay.payment_intent where id = @intentId", new { intentId }));
                await Outbox.EnqueueAsync(c, "payment.voided", merchantId, intentId, new { id = intentId, status = IntentStatus.Voided });
                await Idempotency.CompleteAsync(c, merchantId, operation, key, 200, body);
                return (null, new StoredResponse(200, body, false));
            }
            var owned = new Attempt
            {
                Id = prepared.Id, Operation = prepared.Operation, ExternalId = prepared.ExternalId, MerchantId = prepared.MerchantId, IntentId = prepared.IntentId,
                RefundId = prepared.RefundId, AmountMinor = prepared.AmountMinor, Currency = prepared.Currency, ParentRef = prepared.ParentRef,
                Scenario = prepared.Scenario, IdemOperation = operation, IdemKey = key,
            };
            await attempts.InsertAsync(c, owned);
            return (owned, null);
        });
        if (done is not null) return done;
        if (attempt is not null) await attempts.ExecuteAsync(attempt);
        return await CurrentAsync(merchantId, intentId, operation, key, replayed: attempt is null);
    }

    /// <summary>The stored final response, or 202 with the current state while the outcome is not known.</summary>
    private async Task<StoredResponse> CurrentAsync(Guid merchantId, Guid intentId, string operation, string key, bool replayed)
    {
        await using var c = await db.OpenAsync();
        var record = await Idempotency.GetAsync(c, merchantId, operation, key);
        if (record is { Status: "COMPLETED" }) return new StoredResponse(record.ResponseCode!.Value, record.ResponseBody!, replayed);
        object? view = operation == "refund"
            ? await c.QuerySingleOrDefaultAsync<Refund>("select * from pay.refund where merchant_id = @merchantId and intent_id = @intentId and idempotency_key = @key", new { merchantId, intentId, key })
            : await c.QuerySingleOrDefaultAsync<Intent>("select * from pay.payment_intent where id = @intentId and merchant_id = @merchantId", new { intentId, merchantId });
        return new StoredResponse(202, Json.Write(view ?? throw DomainException.NotFound("Payment intent")), replayed);
    }

    private static async Task MoveAsync(NpgsqlConnection c, Intent intent, IntentTrigger trigger, string verb)
    {
        var next = IntentStateMachine.Next(intent.Status, trigger)
            ?? throw DomainException.Conflict("illegal_transition", $"A {intent.Status} payment cannot be {verb}.");
        await c.ExecuteAsync("update pay.payment_intent set status = @next, last_error = null, version = version + 1, updated_at = clock_timestamp() where id = @Id", new { intent.Id, next });
    }

    private static Attempt NewAttempt(Intent intent, string operation, long amount, string? parentRef, Guid? refundId = null)
    {
        var id = Guid.CreateVersion7();
        return new Attempt
        {
            Id = id, Operation = operation, ExternalId = $"{operation.ToLowerInvariant()}_{id:N}", MerchantId = intent.MerchantId, IntentId = intent.Id,
            RefundId = refundId, AmountMinor = amount, Currency = intent.Currency, ParentRef = parentRef, Scenario = intent.SandboxScenario,
        };
    }
}
