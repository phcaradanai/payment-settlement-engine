using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Payments;

/// <summary>What an approved or declined authorize, capture, void or refund does to the payment and the ledger.</summary>
public sealed class IntentOutcomes : IOutcomeHandler
{
    public bool Handles(string operation) => operation is Operation.Authorize or Operation.Capture or Operation.Void or Operation.Refund;

    /// <summary>
    /// The journal is always the last statement. Posting locks balance rows that many payments share, and everything written
    /// after it would make all of them wait longer.
    /// </summary>
    public async Task SucceededAsync(NpgsqlConnection c, Attempt a, ProviderOutcome outcome)
    {
        var intent = await LockAsync(c, a.IntentId!.Value);
        switch (a.Operation)
        {
            case Operation.Authorize:
                await FinishAsync(c, a, "payment.authorized", await c.QuerySingleAsync<Intent>("""
                    update pay.payment_intent set status = @Next, authorized_minor = @AmountMinor, provider_auth_ref = @ProviderRef,
                           last_error = null, version = version + 1, updated_at = clock_timestamp() where id = @Id returning *
                    """, new { intent.Id, Next = Next(intent, IntentTrigger.AuthorizeApproved), a.AmountMinor, outcome.ProviderRef }));
                break;

            case Operation.Capture:
                var fee = Fees.Calculate(a.AmountMinor, intent.FeeBps);
                var payable = await LedgerService.PayableAccountAsync(c, a.MerchantId);
                await FinishAsync(c, a, "payment.captured", await c.QuerySingleAsync<Intent>("""
                    update pay.payment_intent set status = @Next, captured_minor = @AmountMinor, fee_minor = @fee, captured_at = clock_timestamp(),
                           last_error = null, version = version + 1, updated_at = clock_timestamp() where id = @Id returning *
                    """, new { intent.Id, Next = Next(intent, IntentTrigger.CaptureApproved), a.AmountMinor, fee }));
                await LedgerService.PostAsync(c, $"capture:{a.Id}", "CAPTURE",
                [
                    Posting.Debit(PlatformAccounts.ProviderClearing, a.AmountMinor),
                    Posting.Credit(payable, a.AmountMinor - fee),
                    Posting.Credit(PlatformAccounts.FeeRevenue, fee),
                ], new JournalLinks(IntentId: intent.Id));
                break;

            case Operation.Void:
                await FinishAsync(c, a, "payment.voided", await SetStatusAsync(c, intent, IntentTrigger.VoidApproved, null));
                break;

            case Operation.Refund:
                var reversal = Fees.Reversal(intent.FeeMinor, intent.CapturedMinor, checked(intent.RefundedMinor + a.AmountMinor), intent.FeeReversedMinor);
                // The merchant's share comes out of what we owe them. If that was already paid out, they owe it to us instead.
                var share = await c.QuerySingleAsync<bool>("select after_payout from pay.refund where id = @RefundId", new { a.RefundId })
                    ? await LedgerService.ReceivableAccountAsync(c, a.MerchantId) : await LedgerService.PayableAccountAsync(c, a.MerchantId);
                await FinishAsync(c, a, "refund.succeeded", await c.QuerySingleAsync<Refund>("""
                    update pay.payment_intent set refunded_minor = refunded_minor + @AmountMinor, refund_pending_minor = refund_pending_minor - @AmountMinor,
                           fee_reversed_minor = fee_reversed_minor + @reversal, version = version + 1, updated_at = clock_timestamp() where id = @Id;
                    update pay.refund set status = 'SUCCEEDED', fee_reversal_minor = @reversal, provider_ref = @ProviderRef, completed_at = clock_timestamp()
                     where id = @RefundId returning *
                    """, new { intent.Id, a.AmountMinor, reversal, outcome.ProviderRef, a.RefundId }));
                await LedgerService.PostAsync(c, $"refund:{a.RefundId}", "REFUND",
                [
                    Posting.Debit(share, a.AmountMinor - reversal),
                    Posting.Debit(PlatformAccounts.FeeRevenue, reversal),
                    Posting.Credit(PlatformAccounts.ProviderClearing, a.AmountMinor),
                ], new JournalLinks(IntentId: intent.Id, RefundId: a.RefundId));
                break;
        }
    }

    public async Task DeclinedAsync(NpgsqlConnection c, Attempt a, ProviderOutcome outcome)
    {
        var intent = await LockAsync(c, a.IntentId!.Value);
        var error = $"{a.Operation.ToLowerInvariant()}_declined: {outcome.Reason ?? "no reason given"}";
        var (eventType, view) = a.Operation switch
        {
            Operation.Authorize => ("payment.failed", (object)await SetStatusAsync(c, intent, IntentTrigger.AuthorizeDeclined, error)),
            Operation.Capture => ("payment.capture_declined", await SetStatusAsync(c, intent, IntentTrigger.CaptureDeclined, error)),
            Operation.Void => ("payment.void_declined", await SetStatusAsync(c, intent, IntentTrigger.VoidDeclined, error)),
            _ => ("refund.failed", await c.QuerySingleAsync<Refund>("""
                update pay.payment_intent set refund_pending_minor = refund_pending_minor - @AmountMinor, last_error = @error,
                       version = version + 1, updated_at = clock_timestamp() where id = @Id;
                update pay.refund set status = 'FAILED', provider_ref = @ProviderRef, completed_at = clock_timestamp() where id = @RefundId returning *
                """, new { intent.Id, a.AmountMinor, error, outcome.ProviderRef, a.RefundId })),
        };
        await FinishAsync(c, a, eventType, view);
    }

    /// <summary>Nothing has been decided, so the payment does not move.</summary>
    public Task UnknownAsync(NpgsqlConnection c, Attempt a) => Task.CompletedTask;

    private static async Task FinishAsync(NpgsqlConnection c, Attempt a, string eventType, object view)
    {
        await Outbox.EnqueueAsync(c, eventType, a.MerchantId, a.IntentId!.Value, view);
        if (a.IdemKey is not null) await Idempotency.CompleteAsync(c, a.MerchantId, a.IdemOperation!, a.IdemKey, 200, Json.Write(view));
    }

    private static Task<Intent> SetStatusAsync(NpgsqlConnection c, Intent intent, IntentTrigger trigger, string? error) =>
        c.QuerySingleAsync<Intent>("update pay.payment_intent set status = @Next, last_error = @error, version = version + 1, updated_at = clock_timestamp() where id = @Id returning *",
            new { intent.Id, Next = Next(intent, trigger), error });

    private static string Next(Intent intent, IntentTrigger trigger) => IntentStateMachine.Next(intent.Status, trigger)
        ?? throw new InvalidOperationException($"Intent {intent.Id} is {intent.Status}; {trigger} is not legal.");

    private static Task<Intent> LockAsync(NpgsqlConnection c, Guid id) =>
        c.QuerySingleAsync<Intent>("select * from pay.payment_intent where id = @id for update", new { id });
}
