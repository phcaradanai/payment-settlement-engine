using System.Net;
using Pse.Ledger;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

/// <summary>ADR 0007: what a manual correction may take, and when it says that a payment's money arrived.</summary>
public abstract class CorrectionTestBase : ReconciliationTestBase
{
    protected static readonly Guid Bank = PlatformAccounts.BankClearing, Provider = PlatformAccounts.ProviderClearing, Fees = PlatformAccounts.FeeRevenue;

    protected async Task<Guid> PayableAccountAsync(Guid merchant) =>
        await system.Db.App.SingleOrDefaultAsync<Guid>("select id from ledger.account where merchant_id = @merchant and type = 'MERCHANT_PAYABLE'", new { merchant });

    protected Task<ApiResult> ProposeAsync(Guid? caseId, params (Guid Account, string Side, long Amount)[] lines) => system.Operator.Post("/v1/admin/ledger/adjustments",
        new { reason = "written for this test", case_id = caseId, postings = lines.Select(l => new { account_id = l.Account, side = l.Side, amount_minor = l.Amount }) });

    protected Task<ApiResult> ApproveAsync(Guid id) => system.Approver.Post($"/v1/admin/ledger/adjustments/{id}/approve");

    protected async Task CorrectAsync(Guid? caseId, params (Guid, string, long)[] lines) => (await ApproveAsync((await ProposeAsync(caseId, lines)).Expect(201).Id)).Expect(200);

    protected async Task<Guid> OnlyOpenCaseAsync() => Assert.Single((await system.Operator.Get("/v1/admin/reconciliation/cases?status=OPEN")).Expect(200).Json.EnumerateArray()).GetProperty("id").GetGuid();

    /// <summary>Fees that no refund can take back any more, because their payments are paid out. Leaves 3% of the amount in fees and in the bank.</summary>
    protected async Task EarnFeesAsync(long captured)
    {
        var (id, user) = await system.NewMerchantAsync("earlier", 300);
        await user.CapturedAsync(captured);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(id)).Id, "PAID");
    }

    /// <summary>Imports the provider's next statement after changing its text.</summary>
    protected async Task<ApiResult> ImportChangedAsync(SimStatement s, string from, string to)
    {
        Assert.Contains(from, s.Csv, StringComparison.Ordinal);
        return (await ImportAsync(s.Csv.Replace(from, to, StringComparison.Ordinal), s.CoverageThrough)).Expect(201);
    }
}

public sealed class CorrectionReserveTests : CorrectionTestBase
{
    /// <summary>
    /// The provider pays out what the approver saw. If a correction took part of it meanwhile, the confirmed payout could never be booked.
    /// </summary>
    [Fact]
    public async Task A_correction_cannot_take_what_a_payout_under_way_needs()
    {
        await EarnFeesAsync(100_000);
        await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        var payable = await PayableAccountAsync(system.MerchantId);
        await CorrectAsync(null, (Fees, "D", 100), (payable, "C", 100)); // a goodwill credit, which a later correction may undo
        var undo = (await ProposeAsync(null, (payable, "D", 100), (Fees, "C", 100))).Expect(201).Id;
        var twice = (await ProposeAsync(null, (payable, "D", 100), (Fees, "C", 100))).Expect(201).Id;

        var batch = await system.SettleAsync(system.MerchantId, "payout:timeout,payout:no_webhook");
        await PseSystem.WaitAsync("the payout to be under way", async () => (await system.ProviderOperationsAsync(batch.Id, "PAYOUT")).Length == 1);
        var refused = (await ProposeAsync(null, (payable, "D", 101), (Fees, "C", 101))).Expect(409);
        Assert.Equal("needed_by_payments", refused.Code);
        Assert.Contains("at most 100 satang", refused.Text("detail"), StringComparison.Ordinal);
        (await ApproveAsync(undo)).Expect(200);
        Assert.Equal("needed_by_payments", (await ApproveAsync(twice)).Expect(409).Code);
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Equal(0, await system.PayableAsync(system.MerchantId));
    }

    [Fact]
    public async Task A_correction_cannot_give_away_a_fee_that_a_refund_may_return()
    {
        var payment = await system.Merchant.CapturedAsync(10_000);
        var payable = await PayableAccountAsync(system.MerchantId);
        Assert.Equal("needed_by_payments", (await ProposeAsync(null, (Fees, "D", 300), (payable, "C", 300))).Expect(409).Code);
        (await system.Merchant.Refund(payment)).Expect(200);
        Assert.Equal((0, 0), (await system.BalanceAsync("fee_revenue:THB"), await system.PayableAsync(system.MerchantId)));
    }

    [Fact]
    public async Task A_correction_cannot_take_bank_money_that_payouts_and_refunds_need()
    {
        await EarnFeesAsync(100_000);
        await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        Assert.Equal(3_000 + 10_000, await system.BalanceAsync("bank_clearing:THB"));
        Assert.Equal("needed_by_payments", (await ProposeAsync(null, (Fees, "D", 3_001), (Bank, "C", 3_001))).Expect(409).Code);
        await CorrectAsync(null, (Fees, "D", 3_000), (Bank, "C", 3_000)); // the platform takes out what it earned
        await system.WaitForBatchAsync((await system.SettleAsync(system.MerchantId)).Id, "PAID");
        Assert.Equal((300, 300), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync("fee_revenue:THB")));
    }

    [Fact]
    public async Task Corrections_approved_at_the_same_moment_share_one_reserve()
    {
        await EarnFeesAsync(100_000);
        await system.Merchant.CapturedAsync(10_000);
        var payable = await PayableAccountAsync(system.MerchantId);
        await CorrectAsync(null, (Fees, "D", 300), (payable, "C", 300));
        var proposals = new List<Guid>();
        for (var i = 0; i < 8; i++) proposals.Add((await ProposeAsync(null, (payable, "D", 100), (Fees, "C", 100))).Expect(201).Id);
        var results = await Task.WhenAll(proposals.Select(ApproveAsync));
        Assert.Equal(3, results.Count(r => r.Status == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.Status != HttpStatusCode.OK), r => Assert.Equal("needed_by_payments", r.Expect(409).Code));
        Assert.Equal(9_700, await system.PayableAsync(system.MerchantId));
    }

    [Fact]
    public async Task Postings_that_make_no_sense_are_refused_with_a_reason()
    {
        foreach (var postings in new[] { "[null]", "[]", "null", """[{"account_id":"00000000-0000-0000-0000-000000000002","side":"X","amount_minor":1},{"account_id":"00000000-0000-0000-0000-000000000003","side":"C","amount_minor":1}]""" })
            Assert.Equal("invalid_postings", (await system.Operator.SendAsync(HttpMethod.Post, "/v1/admin/ledger/adjustments", $$"""{"reason":"written for this test","postings":{{postings}}}""")).Expect(422).Code);
    }
}

public sealed class CorrectionReceiptTests : CorrectionTestBase
{
    [Fact]
    public async Task A_correction_books_the_money_of_a_mismatched_payment_once_and_lets_it_be_paid_out()
    {
        var payment = await system.Merchant.CapturedAsync(10_000);
        var statement = await system.CutStatementAsync();
        await ImportChangedAsync(statement, ",10000,0,10000,", ",9000,0,9000,");
        var id = await OnlyOpenCaseAsync();

        Assert.Equal("case_required", (await ProposeAsync(null, (Bank, "D", 10_000), (Provider, "C", 10_000))).Expect(422).Code);
        Assert.Equal("amount_must_match", (await ProposeAsync(id, (Bank, "D", 9_000), (Provider, "C", 9_000))).Expect(422).Code);
        Assert.Equal("amount_must_match", (await ProposeAsync(id, (Provider, "D", 10_000), (Bank, "C", 10_000))).Expect(422).Code);
        var second = (await ProposeAsync(id, (Bank, "D", 10_000), (Provider, "C", 10_000))).Expect(201).Id;
        await CorrectAsync(id, (Bank, "D", 10_000), (Provider, "C", 10_000));
        Assert.Equal("already_received", (await ApproveAsync(second)).Expect(409).Code);
        Assert.Equal((10_000, 0), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync("provider_clearing:THB")));
        var shown = (await system.Auditor.Get($"/v1/admin/reconciliation/cases?id={id}")).Expect(200).Json[0];
        Assert.Equal(("POSTED", true, "CAPTURE", 10_000), (shown.GetProperty("correction_status").GetString(), shown.GetProperty("received").GetBoolean(), shown.GetProperty("operation").GetString(), shown.GetProperty("amount_minor").GetInt64()));

        // The provider's corrected line arrives after all. It is reported and not booked again.
        Assert.Equal((0, 1), await CountsAsync(ImportAsync(statement.Csv, statement.CoverageThrough)));
        Assert.Equal(10_000, await system.BalanceAsync("bank_clearing:THB"));
        Assert.Contains(("DUPLICATE", await ReferenceAsync(payment)), await CasesAsync());

        await system.WaitForBatchAsync((await system.SettleAsync(system.MerchantId)).Id, "PAID");
        Assert.Equal((300, 0), (await system.BalanceAsync("bank_clearing:THB"), await system.PayableAsync(system.MerchantId)));
    }

    [Fact]
    public async Task Money_that_arrived_only_in_part_is_booked_in_full_and_the_rest_is_ours_to_bear()
    {
        await EarnFeesAsync(100_000);
        await system.Merchant.CapturedAsync(10_000);
        await ImportChangedAsync(await system.CutStatementAsync(), ",10000,0,10000,", ",10000,0,9000,");
        var id = await OnlyOpenCaseAsync();
        await CorrectAsync(id, (Bank, "D", 9_000), (Fees, "D", 1_000), (Provider, "C", 10_000));
        await system.WaitForBatchAsync((await system.SettleAsync(system.MerchantId)).Id, "PAID");
        Assert.Equal((2_300, 2_300, 0), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync("fee_revenue:THB"), await system.BalanceAsync("provider_clearing:THB")));
    }

    [Fact]
    public async Task Writing_off_a_payment_needs_earned_fees_to_pay_for_it()
    {
        await system.Merchant.CapturedAsync(10_000);
        await system.Merchant.CapturedAsync(20_000);
        await ImportChangedAsync(await system.CutStatementAsync(), ",10000,0,10000,", ",10000,0,1,");
        Assert.Equal("needed_by_payments", (await ProposeAsync(await OnlyOpenCaseAsync(), (Fees, "D", 10_000), (Provider, "C", 10_000))).Expect(409).Code);
    }

    [Fact]
    public async Task A_refund_is_received_after_its_payment_and_in_the_other_direction()
    {
        var payment = await system.Merchant.CapturedAsync(10_000);
        await ImportChangedAsync(await system.CutStatementAsync(), ",10000,0,10000,", ",10001,0,10001,");
        var capture = await OnlyOpenCaseAsync();
        (await system.Merchant.Refund(payment, 4_000)).Expect(200);
        (await system.ImportAsync(await system.CutStatementAsync())).Expect(201); // a correct line, for a payment that has not been received
        var refund = (await system.Operator.Get("/v1/admin/reconciliation/cases?kind=UNRESOLVED_STATUS")).Expect(200).Json[0].GetProperty("id").GetGuid();

        Assert.Equal("capture_not_received", (await ProposeAsync(refund, (Provider, "D", 4_000), (Bank, "C", 4_000))).Expect(409).Code);
        await CorrectAsync(capture, (Bank, "D", 10_000), (Provider, "C", 10_000));
        await CorrectAsync(refund, (Provider, "D", 4_000), (Bank, "C", 4_000));
        Assert.Equal((6_000, 0), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync("provider_clearing:THB")));
        // That line could match now, but its money is booked.
        Assert.Equal((0, 0), await CountsAsync(system.Operator.Post("/v1/admin/reconciliation/rerun", new { source = "mock" })));
        Assert.Equal(6_000, await system.BalanceAsync("bank_clearing:THB"));
        await system.WaitForBatchAsync((await system.SettleAsync(system.MerchantId)).Id, "PAID");
    }

    /// <summary>The bank account of a late refund may hold less than the refund. Whoever proposes the correction hears that at once, and not the approver.</summary>
    [Fact]
    public async Task A_late_refund_can_be_corrected_once_the_bank_account_can_carry_it()
    {
        (await system.Approver.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{system.MerchantId}/receivable-limit", new { limit_minor = 10_000, reason = "known shop" })).Expect(204);
        var payment = await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(system.MerchantId)).Id, "PAID");
        (await system.Merchant.Refund(payment)).Expect(200);
        await ImportChangedAsync(await system.CutStatementAsync(), ",10000,0,10000,", ",9999,0,9999,");
        var id = await OnlyOpenCaseAsync();
        Assert.Equal("balance_would_be_negative", (await ProposeAsync(id, (Provider, "D", 10_000), (Bank, "C", 10_000))).Expect(409).Code);
        await CorrectAsync(null, (Bank, "D", 9_700), (PlatformAccounts.PlatformFunds, "C", 9_700));
        await CorrectAsync(id, (Provider, "D", 10_000), (Bank, "C", 10_000));
        Assert.Equal((0, 0), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync("provider_clearing:THB")));
    }

    [Fact]
    public async Task A_case_without_one_of_our_payments_cannot_touch_provider_clearing()
    {
        await system.Merchant.CapturedAsync(10_000);
        (await ImportAsync(Header + "\nl1,unknown,CAPTURE,prv_ghost,500,0,500,THB,2026-01-01T00:00:00Z,b1\n")).Expect(201);
        var id = await OnlyOpenCaseAsync();
        Assert.Equal("no_payment_behind_case", (await ProposeAsync(id, (Bank, "D", 500), (Provider, "C", 500))).Expect(422).Code);
        await CorrectAsync(id, (Bank, "D", 500), (Fees, "C", 500)); // booking it somewhere else is still possible
    }

    [Fact]
    public async Task A_payment_the_provider_has_not_confirmed_to_us_cannot_be_received()
    {
        var id = await system.Merchant.AuthorizedAsync(10_000, "capture:timeout,capture:no_webhook");
        await system.Worker.StopAsync(); // hold back the recovery
        (await system.Merchant.Post($"/v1/payment-intents/{id}/capture")).Expect(202);
        (await system.ImportAsync(await system.CutStatementAsync())).Expect(201);
        Assert.Equal("payment_unresolved", (await ProposeAsync(await OnlyOpenCaseAsync(), (Bank, "D", 10_000), (Provider, "C", 10_000))).Expect(409).Code);
    }

    /// <summary>A person approves corrections while the provider's corrected file is being imported. Every payment is booked by exactly one of the two.</summary>
    [Fact]
    public async Task An_approval_and_an_import_never_book_the_same_payment_twice()
    {
        const int payments = 12;
        await Task.WhenAll(Enumerable.Range(0, payments).Select(_ => system.Merchant.CapturedAsync(10_000)));
        var statement = await system.CutStatementAsync();
        await ImportChangedAsync(statement, ",10000,0,10000,", ",9000,0,9000,");
        var proposals = new List<Guid>();
        foreach (var k in (await system.Operator.Get("/v1/admin/reconciliation/cases?status=OPEN")).Expect(200).Json.EnumerateArray())
            proposals.Add((await ProposeAsync(k.GetProperty("id").GetGuid(), (Bank, "D", 10_000), (Provider, "C", 10_000))).Expect(201).Id);
        Assert.Equal(payments, proposals.Count);

        var import = Task.Run(async () => { await Task.Delay(15); return await ImportAsync(statement.Csv.Replace("stm_000001-", "corrected-", StringComparison.Ordinal), statement.CoverageThrough); });
        var approvals = new List<ApiResult>();
        foreach (var pair in proposals.Chunk(2)) approvals.AddRange(await Task.WhenAll(pair.Select(ApproveAsync)));
        var matched = (await import).Expect(201).Long("matched");
        Assert.Equal(payments, matched + approvals.Count(a => a.Status == HttpStatusCode.OK));
        Assert.All(approvals.Where(a => a.Status != HttpStatusCode.OK), a => Assert.Equal("already_received", a.Expect(409).Code));
        Assert.Equal((payments * 10_000, 0), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync("provider_clearing:THB")));
    }

    private static async Task<(long Matched, long Cases)> CountsAsync(Task<ApiResult> run) => ((await run).Long("matched"), (await run).Long("cases_opened"));
    private async Task<string> ReferenceAsync(Guid payment) => (await system.Db.App.SingleOrDefaultAsync<string>("select provider_ref from pay.attempt where intent_id = @payment and operation = 'CAPTURE'", new { payment }))!;
}
