using Pse.Ledger;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

public abstract class ReconciliationTestBase : IAsyncLifetime
{
    // A fresh system per test: every statement here covers "everything so far".
    protected readonly PseSystem system = new();
    protected const string Header = "line_ref,external_id,kind,provider_ref,gross_minor,fee_minor,net_minor,currency,occurred_at,batch_ref";
    public Task InitializeAsync() => system.InitializeAsync();
    public Task DisposeAsync() => system.DisposeAsync();

    protected Task<List<(string, string)>> CasesAsync() => system.Db.App.QueryAsync<(string, string)>("select kind, provider_ref from recon.reconciliation_case");
    protected Task<ApiResult> ImportAsync(string csv, DateTime? coverage = null, string? sha = null) =>
        system.Operator.Post("/v1/admin/reconciliation/import", new { source = "mock", csv, sha256 = sha, coverage_through = coverage ?? DateTime.UtcNow.AddDays(-1) });
}

public sealed class StatementMatchingTests : ReconciliationTestBase
{
    [Fact]
    public async Task A_clean_statement_matches_everything_and_moves_clearing_to_the_bank()
    {
        for (var i = 0; i < 5; i++) await system.Merchant.CapturedAsync(1_000 + i);
        var refunded = await system.Merchant.CapturedAsync(10_000);
        await system.Merchant.Refund(refunded, 2_500);
        var r = (await system.ImportAsync(await system.CutStatementAsync())).Expect(201);
        Assert.Equal((7, 7, 0), (r.Long("lines"), r.Long("matched"), r.Long("cases_opened")));
        Assert.Equal(0, await system.BalanceAsync("provider_clearing:THB"));
        Assert.Equal(5_010 + 7_500, await system.BalanceAsync("bank_clearing:THB"));
    }

    /// <summary>Every planted error is found with the right kind, and nothing else is reported.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Planted_errors_are_found_exactly_across_two_statements(int seed)
    {
        async Task ActivityAsync(int n, List<Guid> earlier)
        {
            var captured = await Task.WhenAll(Enumerable.Range(0, n).Select(i => system.Merchant.CapturedAsync(1_000 + 37 * i)));
            // Refund some of this statement's captures and some whose capture was reported last time.
            await Task.WhenAll(captured.Where((_, i) => i % 3 == 0).Concat(earlier).Select(id => system.Merchant.Refund(id, 300)));
            earlier.Clear();
            earlier.AddRange(captured.Where((_, i) => i % 3 == 1));
        }
        var truth = new List<(string, string)>();
        var earlier = new List<Guid>();
        for (var round = 0; round < 2; round++)
        {
            await ActivityAsync(24, earlier);
            var statement = await system.CutStatementAsync(errors: 12, seed: seed * 10 + round);
            truth.AddRange(statement.Truth.Select(t => (t.CaseKind, t.ProviderRef)));
            (await system.ImportAsync(statement)).Expect(201);
        }
        Assert.True(truth.Select(t => t.Item1).Distinct().Count() >= 6);
        Assert.Equal(truth.Order(), (await CasesAsync()).Order());
        await system.Db.AssertInvariantsAsync();
    }
}

public sealed class StatementImportTests : ReconciliationTestBase
{
    [Fact]
    public async Task The_same_file_twice_changes_nothing()
    {
        await system.Merchant.CapturedAsync();
        var statement = await system.CutStatementAsync();
        var first = (await system.ImportAsync(statement)).Expect(201);
        var again = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => system.ImportAsync(statement)));
        Assert.All(again, r => Assert.True(r.Expect(200).Json.GetProperty("duplicate").GetBoolean()));
        Assert.All(again, r => Assert.Equal(first.Text("import_id"), r.Text("import_id")));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where purpose = 'PROVIDER_SETTLEMENT'"));
    }

    [Fact]
    public async Task The_same_lines_in_a_different_file_are_flagged_and_do_not_pay_twice()
    {
        await system.Merchant.CapturedAsync(10_000);
        var statement = await system.CutStatementAsync();
        (await system.ImportAsync(statement)).Expect(201);
        var r = (await ImportAsync(statement.Csv.ReplaceLineEndings("\r\n"), statement.CoverageThrough)).Expect(201);
        Assert.Equal((0, 1), (r.Long("matched"), r.Long("cases_opened")));
        Assert.Equal("DUPLICATE", Assert.Single(await CasesAsync()).Item1);
        Assert.Equal(10_000, await system.BalanceAsync("bank_clearing:THB"));
        await system.SettleAsync(system.MerchantId);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from settle.item"));
    }

    [Fact]
    public async Task A_mismatch_posts_nothing_blocks_payout_and_a_corrected_line_later_matches()
    {
        await system.Merchant.CapturedAsync(10_000);
        var statement = await system.CutStatementAsync();
        (await ImportAsync(statement.Csv.Replace(",10000,0,10000,", ",9000,0,9000,", StringComparison.Ordinal), statement.CoverageThrough)).Expect(201);
        Assert.Equal("AMOUNT_MISMATCH", Assert.Single(await CasesAsync()).Item1);
        Assert.Equal(0, await system.BalanceAsync("bank_clearing:THB"));

        var id = (await system.Operator.Get("/v1/admin/reconciliation/cases?status=OPEN")).Expect(200).Json[0].GetProperty("id").GetGuid();
        Assert.Equal("reason_required", (await system.Operator.Post($"/v1/admin/reconciliation/cases/{id}/resolve", new { reason = "ok" })).Expect(422).Code);
        (await system.Auditor.Post($"/v1/admin/reconciliation/cases/{id}/resolve", new { reason = "looks fine to me" })).Expect(403);
        (await system.Operator.Post($"/v1/admin/reconciliation/cases/{id}/resolve", new { reason = "provider will send a corrected line" })).Expect(204);
        Assert.Equal("already_resolved", (await system.Operator.Post($"/v1/admin/reconciliation/cases/{id}/resolve", new { reason = "once more" })).Expect(409).Code);
        // A correction can name the case that caused it, and the case then shows what became of it.
        async Task<string?> CorrectionAsync() => (await system.Operator.Get($"/v1/admin/reconciliation/cases?id={id}")).Expect(200).Json.EnumerateArray().Single().GetProperty("correction_status").GetString();
        object Correction(Guid account, Guid caseId) => new { reason = "the bank received all of it", case_id = caseId, postings = new[] { new { account_id = PlatformAccounts.BankClearing, side = "D", amount_minor = 10_000 }, new { account_id = account, side = "C", amount_minor = 10_000 } } };
        Assert.Null(await CorrectionAsync());
        Assert.Equal("unknown_case", (await system.Operator.Post("/v1/admin/ledger/adjustments", Correction(PlatformAccounts.ProviderClearing, Guid.NewGuid()))).Expect(422).Code);
        Assert.Equal("unknown_account", (await system.Operator.Post("/v1/admin/ledger/adjustments", Correction(Guid.NewGuid(), id))).Expect(422).Code);
        var correction = (await system.Operator.Post("/v1/admin/ledger/adjustments", Correction(PlatformAccounts.ProviderClearing, id))).Expect(201).Id;
        Assert.Equal("PROPOSED", await CorrectionAsync());
        (await system.Approver.Post($"/v1/admin/ledger/adjustments/{correction}/reject")).Expect(200);
        Assert.Equal("REJECTED", await CorrectionAsync());

        // Resolving is a note, not a payment.
        Assert.Equal(0, await system.BalanceAsync("bank_clearing:THB"));
        Assert.Equal("nothing_to_settle", (await system.Operator.Post("/v1/admin/settlements", new { merchant_id = system.MerchantId })).Expect(422).Code);

        (await ImportAsync(statement.Csv.Replace("stm_000001-", "corrected-", StringComparison.Ordinal), statement.CoverageThrough)).Expect(201);
        Assert.Equal(10_000, await system.BalanceAsync("bank_clearing:THB"));
    }

    [Fact]
    public async Task A_corrected_line_may_keep_its_reference_and_the_same_wrong_line_again_is_a_duplicate()
    {
        await system.Merchant.CapturedAsync(10_000);
        var statement = await system.CutStatementAsync();
        var wrong = statement.Csv.Replace(",10000,0,10000,", ",9000,0,9000,", StringComparison.Ordinal);
        (await ImportAsync(wrong, statement.CoverageThrough)).Expect(201);
        (await ImportAsync(wrong.ReplaceLineEndings("\r\n"), statement.CoverageThrough)).Expect(201);
        Assert.Equal(["AMOUNT_MISMATCH", "DUPLICATE"], (await CasesAsync()).Select(c => c.Item1).Order());
        var corrected = (await ImportAsync(statement.Csv, statement.CoverageThrough)).Expect(201);
        Assert.Equal((1, 0), (corrected.Long("matched"), corrected.Long("cases_opened")));
        Assert.Equal(10_000, await system.BalanceAsync("bank_clearing:THB"));
        // And once more, now that it counted.
        Assert.Equal(1, (await ImportAsync(statement.Csv.ReplaceLineEndings("\r\n"), statement.CoverageThrough)).Expect(201).Long("cases_opened"));
        Assert.Equal(10_000, await system.BalanceAsync("bank_clearing:THB"));
    }

    [Fact]
    public async Task Only_a_known_provider_can_send_statements()
    {
        await system.Merchant.CapturedAsync(10_000);
        Assert.Equal("unknown_source", (await system.ImportAsync(await system.CutStatementAsync(), "mock2")).Expect(422).Code);
        Assert.Equal("unknown_source", (await system.Operator.Post("/v1/admin/reconciliation/rerun", new { source = "mock2" })).Expect(422).Code);
        Assert.Empty(await CasesAsync());
    }
}

public sealed class ReconciliationFollowUpTests : ReconciliationTestBase
{
    [Fact]
    public async Task A_line_ahead_of_our_own_state_waits_and_matches_on_a_rerun()
    {
        var id = await system.Merchant.AuthorizedAsync(10_000, "capture:timeout,capture:no_webhook");
        await system.Worker.StopAsync(); // hold back the recovery
        (await system.Merchant.Post($"/v1/payment-intents/{id}/capture")).Expect(202);
        (await system.ImportAsync(await system.CutStatementAsync())).Expect(201);
        Assert.Equal("UNRESOLVED_STATUS", Assert.Single(await CasesAsync()).Item1);
        Assert.Equal("CAPTURE_PENDING", await system.Merchant.StatusAsync(id)); // a statement does not capture a payment
        var engine = (Pse.Payments.AttemptEngine)system.Api.Services.GetService(typeof(Pse.Payments.AttemptEngine))!;
        await PseSystem.WaitAsync("recovery", async () => { await engine.RecoverAsync(10, default); return await system.Merchant.StatusAsync(id) == "CAPTURED"; });
        Assert.Equal(1, (await system.Operator.Post("/v1/admin/reconciliation/rerun", new { source = "mock" })).Expect(200).Long("matched"));
        Assert.Equal(10_000, await system.BalanceAsync("bank_clearing:THB"));
    }

    /// <summary>The line was wrong and early. Whoever closed the case knew only about "early".</summary>
    [Fact]
    public async Task A_closed_case_opens_again_when_its_line_fails_for_another_reason()
    {
        var id = await system.Merchant.AuthorizedAsync(10_000, "capture:timeout,capture:no_webhook");
        await system.Worker.StopAsync(); // hold back the recovery
        (await system.Merchant.Post($"/v1/payment-intents/{id}/capture")).Expect(202);
        var statement = await system.CutStatementAsync();
        (await ImportAsync(statement.Csv.Replace(",10000,0,10000,", ",9000,0,9000,", StringComparison.Ordinal), statement.CoverageThrough)).Expect(201);
        var before = (await system.Operator.Get("/v1/admin/reconciliation/cases")).Expect(200).Json[0];
        Assert.Equal("UNRESOLVED_STATUS", before.GetProperty("kind").GetString());
        (await system.Operator.Post($"/v1/admin/reconciliation/cases/{before.GetProperty("id")}/resolve", new { reason = "our side will catch up" })).Expect(204);
        var engine = (Pse.Payments.AttemptEngine)system.Api.Services.GetService(typeof(Pse.Payments.AttemptEngine))!;
        await PseSystem.WaitAsync("recovery", async () => { await engine.RecoverAsync(10, default); return await system.Merchant.StatusAsync(id) == "CAPTURED"; });

        var rerun = (await system.Operator.Post("/v1/admin/reconciliation/rerun", new { source = "mock" })).Expect(200);
        Assert.Equal((0, 1), (rerun.Long("matched"), rerun.Long("cases_opened")));
        var after = Assert.Single((await system.Operator.Get("/v1/admin/reconciliation/cases?status=OPEN")).Expect(200).Json.EnumerateArray());
        Assert.Equal((before.GetProperty("id").GetGuid(), "AMOUNT_MISMATCH"), (after.GetProperty("id").GetGuid(), after.GetProperty("kind").GetString()));
        Assert.Contains("9000", after.GetProperty("actual").GetString(), StringComparison.Ordinal);
        // The first resolution is not lost, and running once more changes nothing.
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where action = 'reconciliation.case_changed' and details ->> 'resolution' = 'our side will catch up' and details ->> 'resolved_by' = 'olivia'"));
        Assert.Equal(0, (await system.Operator.Post("/v1/admin/reconciliation/rerun", new { source = "mock" })).Expect(200).Long("cases_opened"));
    }

    [Fact]
    public async Task A_statement_of_refunds_only_moves_money_back()
    {
        var id = await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        (await system.Merchant.Refund(id, 4_000)).Expect(200);
        await system.ReconcileAsync();
        Assert.Equal(6_000, await system.BalanceAsync("bank_clearing:THB"));
        Assert.Equal(0, await system.BalanceAsync("provider_clearing:THB"));
    }

    [Fact]
    public async Task One_bad_line_rejects_the_whole_statement()
    {
        await system.Merchant.CapturedAsync();
        var statement = await system.CutStatementAsync();
        Assert.Equal("invalid_statement", (await ImportAsync(statement.Csv + "broken\n")).Expect(422).Code);
        Assert.Equal(0, await system.ScalarAsync("select (select count(*) from recon.statement_import) + (select count(*) from recon.statement_line)"));
    }

    [Fact]
    public async Task A_wrong_checksum_is_rejected() =>
        Assert.Equal("checksum_mismatch", (await ImportAsync(Header + "\nl1,e1,CAPTURE,p1,1,0,1,THB,2026-01-01T00:00:00Z,b1\n", sha: new string('0', 64))).Expect(422).Code);

    [Fact]
    public async Task A_manual_correction_needs_two_people_and_becomes_a_new_journal()
    {
        await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(system.MerchantId)).Id, "PAID"); // from here on the fee is earned
        var accounts = (await system.Auditor.Get("/v1/admin/ledger/accounts")).Expect(200).Json.EnumerateArray().ToDictionary(a => a.GetProperty("code").GetString()!, a => a.GetProperty("id").GetGuid());
        object Body(long amount) => new { reason = "fee waived after complaint 17", postings = new[] { new { account_id = accounts["fee_revenue:THB"], side = "D", amount_minor = amount }, new { account_id = accounts[$"merchant_payable:{system.MerchantId}:THB"], side = "C", amount_minor = amount } } };
        var id = (await system.Operator.Post("/v1/admin/ledger/adjustments", Body(300))).Expect(201).Id;
        Assert.Equal(300, await system.BalanceAsync("fee_revenue:THB"));
        (await system.Operator.Post($"/v1/admin/ledger/adjustments/{id}/approve")).Expect(403);
        Assert.Equal("four_eyes", (await (await system.StaffAsync("approver", "olivia")).Post($"/v1/admin/ledger/adjustments/{id}/approve")).Expect(403).Code);
        (await system.Approver.Post($"/v1/admin/ledger/adjustments/{id}/approve")).Expect(200);
        (await system.Approver.Post($"/v1/admin/ledger/adjustments/{id}/approve")).Expect(409);
        Assert.Equal((0, 300), (await system.BalanceAsync("fee_revenue:THB"), await system.PayableAsync(system.MerchantId)));
        // The account itself tells who was behind the entry. A capture has nobody behind it.
        var entries = (await system.Auditor.Get($"/v1/admin/ledger/accounts/{accounts["fee_revenue:THB"]}")).Expect(200).Json.GetProperty("entries");
        Assert.Equal(("olivia", "anan", "fee waived after complaint 17"), (entries[0].GetProperty("prepared_by").GetString(), entries[0].GetProperty("approved_by").GetString(), entries[0].GetProperty("reason").GetString()));
        Assert.Null(entries[1].GetProperty("prepared_by").GetString());
        Assert.Equal("needed_by_payments", (await system.Operator.Post("/v1/admin/ledger/adjustments", Body(1))).Expect(409).Code);
    }
}
