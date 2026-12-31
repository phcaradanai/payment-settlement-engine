using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Reconciliation;
using Pse.Shared;

namespace Pse.Composition;

/// <summary>
/// ADR 0007. A correction is the one journal that no payment stands behind, so nothing else stops it from taking money that a payment
/// still needs, or from booking money that a statement books as well.
/// </summary>
public sealed class CorrectionRules : ICorrectionRules
{
    private sealed class Operation
    {
        public Guid AttemptId { get; init; }
        public Guid IntentId { get; init; }
        public Guid? RefundId { get; init; }
        public string Status { get; init; } = "";
        public long AmountMinor { get; init; }
        public bool Received { get; init; }
        public bool CaptureReceived { get; init; }
    }

    public async Task CheckProposalAsync(NpgsqlConnection c, Guid? caseId, IReadOnlyList<Posting> postings)
    {
        await FindReceivedAsync(c, caseId, postings, forUpdate: false);
        await RequireReservesAsync(c, postings, posted: false);
    }

    public async Task<Guid?> BeginAsync(NpgsqlConnection c, Guid? caseId, IReadOnlyList<Posting> postings)
    {
        // An import decides about the same operations, and another approval about the same reserves. Whoever comes second sees what the first did.
        await ReconciliationService.LockAsync(c);
        var operation = await FindReceivedAsync(c, caseId, postings, forUpdate: true);
        // A new batch takes a debt back and a refund counts on what we owe. Both lock the merchant first, so that nobody gives up the same money meanwhile.
        await c.ExecuteAsync("""
            select 1 from pay.merchant where id in (select merchant_id from ledger.account where id = any(@Accounts)) order by id for no key update
            """, new { Accounts = postings.Select(p => p.AccountId).ToArray() });
        if (operation is null) return null;
        await c.ExecuteAsync(operation.RefundId is null
            ? "update pay.payment_intent set provider_settled_at = clock_timestamp(), version = version + 1, updated_at = clock_timestamp() where id = @IntentId"
            : "update pay.refund set provider_settled_at = clock_timestamp() where id = @RefundId", new { operation.IntentId, operation.RefundId });
        return operation.AttemptId;
    }

    public Task FinishAsync(NpgsqlConnection c, IReadOnlyList<Posting> postings) => RequireReservesAsync(c, postings, posted: true);

    /// <summary>
    /// Provider clearing holds what the provider still owes for each payment. Taking something out of it says that one payment's money arrived,
    /// so it has to be the whole amount, once, and for a payment somebody can name.
    /// </summary>
    private static async Task<Operation?> FindReceivedAsync(NpgsqlConnection c, Guid? caseId, IReadOnlyList<Posting> postings, bool forUpdate)
    {
        var credit = Credit(postings, PlatformAccounts.ProviderClearing);
        if (credit == 0) return null;
        if (caseId is null) throw DomainException.Invalid("case_required", "Provider clearing only changes when a payment's money arrives. Propose this from the reconciliation case of that payment.");
        var o = await c.QuerySingleOrDefaultAsync<Operation>($"""
            select a.id as attempt_id, a.intent_id, a.refund_id, a.status, a.amount_minor, i.provider_settled_at is not null as capture_received,
                   case when a.refund_id is null then i.provider_settled_at else r.provider_settled_at end is not null as received
            from recon.reconciliation_case k join pay.attempt a on a.id = k.attempt_id join pay.payment_intent i on i.id = a.intent_id left join pay.refund r on r.id = a.refund_id
            where k.id = @caseId {(forUpdate ? "for update of i" : "")}
            """, new { caseId })
            ?? throw DomainException.Invalid("no_payment_behind_case", "None of our payments belongs to this case, so provider clearing holds nothing for it.");
        if (o.Status != "SUCCEEDED") throw DomainException.Conflict("payment_unresolved", "The provider has not confirmed this operation to us yet. Wait for that, then match the open lines again.");
        if (o.Received) throw DomainException.Conflict("already_received", "This money is already booked as received. A correction would book it twice.");
        if (o.RefundId is not null && !o.CaptureReceived) throw DomainException.Conflict("capture_not_received", "The payment behind this refund has not been received yet. Settle that first.");
        if (credit != (o.RefundId is null ? o.AmountMinor : -o.AmountMinor))
            throw DomainException.Invalid("amount_must_match", $"Provider clearing needs a {(o.RefundId is null ? "credit" : "debit")} of exactly {o.AmountMinor} satang, the full amount of this {(o.RefundId is null ? "payment" : "refund")}. Book any difference on the other side.");
        return o;
    }

    /// <summary>
    /// What an account holds beyond the needs of payments that are not finished: a merchant is still owed the net of everything not paid out,
    /// fees can still go back with a refund, and the bank must still cover both. A payout under way still takes back part of a merchant's debt.
    /// Only a correction can eat into that, and then a payout or refund the provider has already made could not be booked any more.
    /// One statement, because two would judge the balance of one moment by the payments of another.
    /// </summary>
    private const string Spare = """
        with captured as materialized (
            select i.merchant_id, i.captured_minor, i.refunded_minor, i.fee_minor - i.fee_reversed_minor as fee_minor, i.provider_settled_at is not null as received,
                   coalesce(r.received_minor, 0) as refunds_received_minor, p.intent_id is not null as paid_out
            from pay.payment_intent i
            left join (select intent_id, sum(amount_minor) as received_minor from pay.refund where provider_settled_at is not null group by intent_id) r on r.intent_id = i.id
            left join (select t.intent_id from settle.item t join settle.batch b on b.id = t.batch_id where b.status = 'PAID' and t.released_at is null) p on p.intent_id = i.id
            where i.status = 'CAPTURED')
        select a.id, a.code, a.normal_side = 'D' as is_debit, b.balance_minor - case a.type
            when 'MERCHANT_PAYABLE' then (select coalesce(sum(captured_minor - refunded_minor - fee_minor), 0) from captured where merchant_id = a.merchant_id and not paid_out)
            when 'FEE_REVENUE' then (select coalesce(sum(fee_minor), 0) from captured where not paid_out)
            when 'MERCHANT_RECEIVABLE' then (select coalesce(sum(recovered_minor), 0) from settle.batch where merchant_id = a.merchant_id and status in ('OPEN', 'LOCKED', 'PROCESSING', 'UNKNOWN'))
            when 'PLATFORM_FUNDS' then 0
            else (select coalesce(sum(case when paid_out then refunded_minor else captured_minor end - refunds_received_minor), 0) from captured where received)
            end as spare, b.balance_minor::numeric as balance
        from ledger.account a join ledger.account_balance b on b.account_id = a.id where a.id = any(@accounts) order by a.code
        """;

    /// <param name="posted">Whether the balances already contain this correction.</param>
    private static async Task RequireReservesAsync(NpgsqlConnection c, IReadOnlyList<Posting> postings, bool posted)
    {
        var accounts = postings.Select(p => p.AccountId).Where(id => id != PlatformAccounts.ProviderClearing).Append(PlatformAccounts.BankClearing).Distinct().ToArray();
        foreach (var (id, code, isDebit, spare, balance) in await c.QueryAsync<(Guid, string, bool, decimal, decimal)>(Spare, new { accounts }))
        {
            var moved = isDebit ? -Credit(postings, id) : Credit(postings, id);
            // How much the spare amount changes. Money received by a correction raises what the bank must cover by the same amount.
            var change = moved - (id == PlatformAccounts.BankClearing ? Credit(postings, PlatformAccounts.ProviderClearing) : 0);
            var available = posted ? spare - change : spare;
            if (change < 0 && available + change < 0)
                throw DomainException.Conflict("needed_by_payments", $"Open payments still need what is in {code}. A correction can take at most {Math.Max(0, available)} satang from it, and this one takes {-change}.");
            // The ledger refuses this when it is posted. Whoever proposes it should hear it now.
            if (!posted && moved < 0 && balance + moved < 0)
                throw DomainException.Conflict("balance_would_be_negative", $"{code} holds {balance} satang, and this correction takes {-moved}. If the money is missing, first book what we put in ourselves.");
        }
    }

    /// <summary>Credits minus debits of one account. Decimal, so that no amount a client sends can overflow it.</summary>
    private static decimal Credit(IReadOnlyList<Posting> postings, Guid account) => postings.Where(p => p.AccountId == account).Sum(p => p.Side == Side.Credit ? p.AmountMinor : -(decimal)p.AmountMinor);
}
