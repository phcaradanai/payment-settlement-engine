using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Settlement;

public sealed class Batch
{
    public Guid Id { get; init; }
    public Guid MerchantId { get; init; }
    public string Currency { get; init; } = "";
    public DateTime Cutoff { get; init; }
    public string Status { get; init; } = "";
    public int ItemCount { get; init; }
    /// <summary>What the bank is asked to pay: the payments' net less what is taken back.</summary>
    public long AmountMinor { get; init; }
    /// <summary>Taken back for refunds of payments that had already been paid out. ADR 0008.</summary>
    public long RecoveredMinor { get; init; }
    /// <summary>The net of all payments in the batch.</summary>
    public long GrossMinor { get; init; }
    public string PayoutRef { get; init; } = "";
    public string? SandboxScenario { get; init; }
    public string? ProviderRef { get; init; }
    public string CreatedBy { get; init; } = "";
    public string? ApprovedBy { get; init; }
    public string? FailureReason { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ApprovedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
}

public sealed class BatchItem
{
    public Guid IntentId { get; init; }
    public string? Reference { get; init; }
    public DateTime? CapturedAt { get; init; }
    public long CapturedMinor { get; init; }
    public long RefundedMinor { get; init; }
    public long FeeMinor { get; init; }
    public long NetMinor { get; init; }
    public DateTime? ReleasedAt { get; init; }
}

/// <summary>What a merchant owes us and no unfinished batch has taken back yet, and what we owe them and no batch is about to pay.</summary>
public sealed class Standing
{
    public long ReceivableMinor { get; init; }
    /// <summary>What refunds of paid out money will add to it once the provider confirms them.</summary>
    public long PendingDebtMinor { get; init; }
    public long PayableMinor { get; init; }
    /// <summary>What refunds of other payments will take out of it once the provider confirms them.</summary>
    public long PendingRefundsMinor { get; init; }
    public long LimitMinor { get; init; }

    /// <summary>What is left to cover another refund. Below zero, a debt has lost its cover.</summary>
    public long CoverMinor => PayableMinor - PendingRefundsMinor + LimitMinor - ReceivableMinor - PendingDebtMinor;
}

public sealed class SettlementService(Db db, AttemptEngine attempts) : IRefundGuard
{
    // ADR 0003, "Settlement eligibility". Used for the preview, the lock and the re-check, so they cannot drift apart.
    private const string Eligible = """
        i.merchant_id = @merchantId and i.status = 'CAPTURED' and i.captured_at <= @cutoff and i.provider_settled_at is not null
        and i.refund_pending_minor = 0 and i.captured_minor - i.refunded_minor - (i.fee_minor - i.fee_reversed_minor) > 0
        and not exists (select 1 from settle.item t where t.intent_id = i.id and t.released_at is null)
        """;
    private const string ItemColumns = """
        i.id as intent_id, i.reference, i.captured_at, i.captured_minor, i.refunded_minor, i.fee_minor - i.fee_reversed_minor as fee_minor,
        i.captured_minor - i.refunded_minor - (i.fee_minor - i.fee_reversed_minor) as net_minor
        """;

    public Task<List<BatchItem>> PreviewAsync(Guid merchantId, DateTime cutoff, CancellationToken ct = default) =>
        db.QueryAsync<BatchItem>($"select {ItemColumns} from pay.payment_intent i where {Eligible} order by i.captured_at, i.id", new { merchantId, cutoff }, ct);

    public Task<Batch> CreateAsync(Actor by, Guid merchantId, DateTime cutoff, string? scenario)
    {
        if (cutoff > DateTime.UtcNow) throw DomainException.Invalid("cutoff_in_future", "The cutoff must be in the past, so the set of payments is final.");
        return db.InTransactionAsync(async c =>
        {
            // Lock first, then decide with a fresh snapshot. One statement would judge "not in another batch" by a snapshot
            // taken before the wait, and miss a batch that committed meanwhile.
            var candidates = (await c.QueryAsync<Guid>($"select i.id from pay.payment_intent i where {Eligible} order by i.id for update of i", new { merchantId, cutoff })).ToArray();
            var items = (await c.QueryAsync<BatchItem>($"select {ItemColumns} from pay.payment_intent i where i.id = any(@candidates) and {Eligible} order by i.id",
                new { candidates, merchantId, cutoff })).AsList();
            if (items.Count == 0) throw DomainException.Invalid("nothing_to_settle", "No payment is eligible at this cutoff.");

            var gross = checked(items.Sum(i => i.NetMinor));
            var standing = await StandingAsync(c, merchantId, forUpdate: true);
            var recovered = standing.ReceivableMinor;
            // A payout of nothing cannot be sent, and taking back only a part would hide how much is still open.
            if (recovered >= gross) throw DomainException.Invalid("owed_by_merchant", $"The merchant still owes {recovered} satang for refunds of money already paid out, and these payments are worth {gross}. There is nothing to pay out until more payments have arrived.");
            // The batch takes the booked debt back and its payments out, so what remains has to cover the refunds that nobody has answered yet.
            if (standing.PendingDebtMinor > 0 && standing.CoverMinor + recovered - gross < 0)
                throw DomainException.Conflict("refund_unconfirmed", "The provider has not confirmed a refund of money that was already paid out, and it has to come out of these payments. Try again once it has.");

            var id = Guid.CreateVersion7();
            var batch = await c.QuerySingleAsync<Batch>("""
                insert into settle.batch (id, merchant_id, currency, cutoff, status, item_count, amount_minor, recovered_minor, payout_ref, sandbox_scenario, created_by)
                values (@id, @merchantId, @Currency, @cutoff, 'OPEN', @Count, @Amount, @recovered, @PayoutRef, @scenario, @Name) returning *
                """, new { id, merchantId, LedgerService.Currency, cutoff, items.Count, Amount = gross - recovered, recovered, PayoutRef = $"payout_{id:N}", scenario, by.Name });
            await c.ExecuteAsync("""
                insert into settle.item (batch_id, merchant_id, intent_id, captured_minor, refunded_minor, fee_minor, net_minor)
                select @id, @merchantId, * from unnest(@Ids, @Captured, @Refunded, @Fees, @Nets)
                """, new
            {
                id, merchantId, Ids = items.Select(i => i.IntentId).ToArray(), Captured = items.Select(i => i.CapturedMinor).ToArray(),
                Refunded = items.Select(i => i.RefundedMinor).ToArray(), Fees = items.Select(i => i.FeeMinor).ToArray(), Nets = items.Select(i => i.NetMinor).ToArray(),
            });
            await Audit.WriteAsync(c, by, "settlement.create", $"settlement:{id}", merchantId, details: new { batch.ItemCount, batch.AmountMinor, batch.RecoveredMinor, batch.Cutoff });
            return batch;
        });
    }

    /// <param name="expectedAmountMinor">What the approver saw. Approval is refused if it is not what the batch holds.</param>
    public Task<Batch> ApproveAsync(Actor by, Guid id, long expectedAmountMinor) => db.InTransactionAsync(async c =>
    {
        var batch = await LockAsync(c, id);
        if (by.Is(batch.CreatedBy)) throw new DomainException(403, "four_eyes", "The person who created a batch cannot approve it.");
        if (batch.Status != "OPEN") throw DomainException.Conflict("illegal_transition", $"A {batch.Status} batch cannot be approved.");
        if (batch.AmountMinor != expectedAmountMinor) throw DomainException.Conflict("amount_changed", $"The batch amount is {batch.AmountMinor}, not {expectedAmountMinor}.");
        await Audit.WriteAsync(c, by, "settlement.approve", $"settlement:{id}", batch.MerchantId, details: new { batch.AmountMinor });
        return await c.QuerySingleAsync<Batch>("update settle.batch set status = 'LOCKED', approved_by = @Name, approved_at = clock_timestamp() where id = @id returning *", new { by.Name, id });
    });

    public Task<Batch> CancelAsync(Actor by, Guid id, string reason) => db.InTransactionAsync(async c =>
    {
        if (string.IsNullOrWhiteSpace(reason)) throw DomainException.Invalid("reason_required", "A reason is required.");
        var batch = await LockAsync(c, id);
        if (batch.Status != "OPEN") throw DomainException.Conflict("illegal_transition", $"A {batch.Status} batch cannot be cancelled.");
        await ReleaseItemsAsync(c, id);
        await Audit.WriteAsync(c, by, "settlement.cancel", $"settlement:{id}", batch.MerchantId, reason: reason);
        return await c.QuerySingleAsync<Batch>("update settle.batch set status = 'CANCELLED', failure_reason = @reason, completed_at = clock_timestamp() where id = @id returning *", new { reason, id });
    });

    /// <summary>Moves one approved batch to PROCESSING together with its durable payout attempt, then calls the provider.</summary>
    public async Task<bool> ExecuteNextAsync(CancellationToken ct)
    {
        var attempt = await db.InTransactionAsync(async c =>
        {
            if (!await c.ExecuteScalarAsync<bool>("select exists (select 1 from settle.batch where status = 'LOCKED')")) return null;
            // One at a time, so that two payouts are never promised the same money. The database checks it again.
            await c.ExecuteAsync("select pg_advisory_xact_lock(727200)");
            var batch = await c.QuerySingleOrDefaultAsync<Batch>("""
                select * from settle.batch where status = 'LOCKED' and amount_minor <= settle.unreserved_minor(currency) order by approved_at limit 1 for update skip locked
                """);
            if (batch is null) return null;
            await c.ExecuteAsync("update settle.batch set status = 'PROCESSING' where id = @Id", new { batch.Id });
            var a = new Attempt
            {
                Id = Guid.CreateVersion7(), Operation = Operation.Payout, ExternalId = batch.PayoutRef, MerchantId = batch.MerchantId, BatchId = batch.Id,
                AmountMinor = batch.AmountMinor, Currency = batch.Currency, Scenario = batch.SandboxScenario,
            };
            await attempts.InsertAsync(c, a);
            return a;
        }, ct);
        if (attempt is null) return false;
        await attempts.ExecuteAsync(attempt);
        return true;
    }

    public async Task<bool> RequireCoverAsync(NpgsqlConnection c, Intent intent, long amountMinor)
    {
        var status = await c.QuerySingleOrDefaultAsync<string>("select b.status from settle.item t join settle.batch b on b.id = t.batch_id where t.intent_id = @Id and t.released_at is null", new { intent.Id });
        if (status is not (null or "PAID")) throw DomainException.Conflict("payment_in_settlement", "This payment is in a settlement that is not finished. Refund it once the settlement is paid or cancelled.");
        // The provider takes the money from us at once. If the merchant already has it, we get it back from later payouts, so there have to be
        // some, or somebody has to have decided how much this merchant may owe. For a payment that is not paid out, what we still owe for it is
        // always enough, unless that already covers a debt.
        var cover = (await StandingAsync(c, intent.MerchantId, forUpdate: true)).CoverMinor;
        var share = Fees.ShareOfRefund(intent, amountMinor);
        if (share > cover)
            throw DomainException.Conflict("refund_not_covered", status is null
                ? $"The merchant owes us money for refunds of payments that were already paid out, and this payment covers that. {Math.Max(0, cover)} satang are not needed for it, and this refund takes {share}."
                : $"This payment was already paid out, so the refund comes out of later payouts. Those cover {Math.Max(0, cover)} satang at the moment, and this refund needs {share}.");
        return status == "PAID";
    }

    /// <summary>
    /// Locks the merchant row, so that two batches or two refunds of one merchant do not count on the same money.
    /// One statement, because a refund that is confirmed between two would be in neither.
    /// </summary>
    private static async Task<Standing> StandingAsync(NpgsqlConnection c, Guid merchantId, bool forUpdate)
    {
        if (forUpdate) await c.ExecuteAsync("select 1 from pay.merchant where id = @merchantId for no key update", new { merchantId });
        return await c.QuerySingleAsync<Standing>("""
            select coalesce(sum(b.balance_minor) filter (where a.type = 'MERCHANT_RECEIVABLE'), 0)::bigint - max(u.recovered) as receivable_minor,
                   coalesce(sum(b.balance_minor) filter (where a.type = 'MERCHANT_PAYABLE'), 0)::bigint - max(u.gross) as payable_minor, max(m.receivable_limit_minor) as limit_minor,
                   max(w.late) as pending_debt_minor, max(w.ordinary) as pending_refunds_minor
            from pay.merchant m join ledger.account a on a.merchant_id = m.id and a.currency = @Currency join ledger.account_balance b on b.account_id = a.id
            cross join (select coalesce(sum(recovered_minor), 0)::bigint as recovered, coalesce(sum(gross_minor), 0)::bigint as gross
                          from settle.batch where merchant_id = @merchantId and status in ('OPEN', 'LOCKED', 'PROCESSING', 'UNKNOWN')) u
            -- The merchant's share of everything that waits for an answer, payment by payment as in Fees.ShareOfRefund. All open refunds of one payment are of one kind.
            cross join (select coalesce(sum(share) filter (where late), 0)::bigint as late, coalesce(sum(share) filter (where not late), 0)::bigint as ordinary from (
                          select p.late, i.refund_pending_minor - (div(i.fee_minor::numeric * (i.refunded_minor + i.refund_pending_minor), i.captured_minor) - i.fee_reversed_minor) as share
                          from (select intent_id, bool_or(after_payout) as late from pay.refund where merchant_id = @merchantId and status = 'PENDING' group by intent_id) p
                          join pay.payment_intent i on i.id = p.intent_id) waiting) w
            where m.id = @merchantId
            """, new { merchantId, LedgerService.Currency });
    }

    public async Task<Standing> StandingAsync(Guid merchantId, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await StandingAsync(c, merchantId, forUpdate: false);
    }

    public Task<Batch?> GetAsync(Guid id, CancellationToken ct) => db.SingleOrDefaultAsync<Batch>("select * from settle.batch where id = @id", new { id }, ct);

    /// <summary>The first 500. A console that shows a batch asks again every second, and the batch itself says how many there are.</summary>
    public Task<List<BatchItem>> ItemsAsync(Guid id, CancellationToken ct) => db.QueryAsync<BatchItem>("""
        select t.*, i.reference, i.captured_at from settle.item t join pay.payment_intent i on i.id = t.intent_id where t.batch_id = @id order by i.captured_at, i.id limit 500
        """, new { id }, ct);

    internal static Task ReleaseItemsAsync(NpgsqlConnection c, Guid batchId) =>
        c.ExecuteAsync("update settle.item set released_at = clock_timestamp() where batch_id = @batchId and released_at is null", new { batchId });

    internal static async Task<Batch> LockAsync(NpgsqlConnection c, Guid id) =>
        await c.QuerySingleOrDefaultAsync<Batch>("select * from settle.batch where id = @id for update", new { id }) ?? throw DomainException.NotFound("Settlement batch");
}

/// <summary>A payout journal exists only once the provider has confirmed the payout.</summary>
public sealed class PayoutOutcomes : IOutcomeHandler
{
    public bool Handles(string operation) => operation == Operation.Payout;

    public async Task SucceededAsync(NpgsqlConnection c, Attempt a, ProviderOutcome outcome)
    {
        var batch = await SettlementService.LockAsync(c, a.BatchId!.Value);
        await c.ExecuteAsync("update settle.batch set status = 'PAID', provider_ref = @ProviderRef, completed_at = clock_timestamp() where id = @Id", new { batch.Id, outcome.ProviderRef });
        await Outbox.EnqueueAsync(c, "settlement.paid", batch.MerchantId, batch.Id, new { batch.Id, batch.AmountMinor, batch.GrossMinor, batch.RecoveredMinor, batch.Currency, batch.ItemCount, batch.PayoutRef, Status = "PAID" });
        await LedgerService.PostAsync(c, $"payout:{batch.Id}", "PAYOUT",
        [
            Posting.Debit(await LedgerService.PayableAccountAsync(c, batch.MerchantId), batch.GrossMinor),
            Posting.Credit(await LedgerService.ReceivableAccountAsync(c, batch.MerchantId), batch.RecoveredMinor),
            Posting.Credit(PlatformAccounts.BankClearing, batch.AmountMinor),
        ], new JournalLinks(BatchId: batch.Id));
    }

    public async Task DeclinedAsync(NpgsqlConnection c, Attempt a, ProviderOutcome outcome)
    {
        var batch = await SettlementService.LockAsync(c, a.BatchId!.Value);
        await c.ExecuteAsync("update settle.batch set status = 'FAILED', provider_ref = @ProviderRef, failure_reason = @Reason, completed_at = clock_timestamp() where id = @Id",
            new { batch.Id, outcome.ProviderRef, Reason = outcome.Reason ?? "declined" });
        await SettlementService.ReleaseItemsAsync(c, batch.Id);
        await Outbox.EnqueueAsync(c, "settlement.failed", batch.MerchantId, batch.Id, new { batch.Id, batch.AmountMinor, batch.Currency, batch.PayoutRef, Status = "FAILED", outcome.Reason });
    }

    public Task UnknownAsync(NpgsqlConnection c, Attempt a) =>
        c.ExecuteAsync("update settle.batch set status = 'UNKNOWN' where id = @BatchId and status = 'PROCESSING'", new { a.BatchId });
}
