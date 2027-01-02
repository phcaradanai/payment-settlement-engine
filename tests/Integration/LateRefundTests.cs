using System.Net;
using Pse.Ledger;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

/// <summary>ADR 0008: refunds of payments whose money the merchant already has.</summary>
public sealed class LateRefundTests(PseSystem system) : IClassFixture<PseSystem>, IAsyncLifetime
{
    /// <summary>The debts that one test leaves behind must not hold up the payouts of the next, so we bridge them with our own money, as a business would.</summary>
    public async Task InitializeAsync()
    {
        var topUp = (await system.Operator.Post("/v1/admin/ledger/adjustments", new
        {
            reason = "money of our own to bridge late refunds",
            postings = new[] { new { account_id = PlatformAccounts.BankClearing, side = "D", amount_minor = 100_000 }, new { account_id = PlatformAccounts.PlatformFunds, side = "C", amount_minor = 100_000 } },
        })).Expect(201);
        (await system.Approver.Post($"/v1/admin/ledger/adjustments/{topUp.Id}/approve")).Expect(200);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<long> OwedAsync(Guid merchant) => system.BalanceAsync($"merchant_receivable:{merchant}:THB");
    private async Task LimitAsync(Guid merchant, long limit) =>
        (await system.Approver.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{merchant}/receivable-limit", new { limit_minor = limit, reason = "known shop" })).Expect(204);

    private async Task<(Guid Id, ApiUser User, Guid[] Payments)> PaidOutAsync(long limit, params long[] amounts)
    {
        var (id, user) = await system.NewMerchantAsync("late", 300);
        if (limit > 0) await LimitAsync(id, limit);
        var payments = await Task.WhenAll(amounts.Select(a => user.CapturedAsync(a)));
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(id)).Id, "PAID");
        return (id, user, payments);
    }

    [Fact]
    public async Task The_merchant_owes_their_share_and_the_next_payout_is_smaller_by_it()
    {
        var (id, user, payments) = await PaidOutAsync(5_000, 10_000);
        var refund = (await user.Refund(payments[0], 4_000)).Expect(200);
        Assert.True(refund.Json.GetProperty("after_payout").GetBoolean());
        // 40% of the fee goes back with 40% of the money, exactly as before a payout.
        Assert.Equal((120, 3_880, 0), (refund.Long("fee_reversal_minor"), await OwedAsync(id), await system.PayableAsync(id)));
        await user.CapturedAsync(20_000);
        await system.ReconcileAsync();

        var preview = (await system.Auditor.Get($"/v1/admin/settlements/eligible?merchantId={id}")).Expect(200);
        Assert.Equal((19_400, 3_880, 15_520), (preview.Long("gross_minor"), preview.Long("recovered_minor"), preview.Long("amount_minor")));
        var batch = await system.SettleAsync(id);
        Assert.Equal((19_400, 3_880, 15_520), (batch.GrossMinor, batch.RecoveredMinor, batch.AmountMinor));
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Equal((0, 0), (await OwedAsync(id), await system.PayableAsync(id)));
        var lines = await system.Db.App.QueryAsync<string>("""
            select p.side || ' ' || split_part(a.code, ':', 1) || ' ' || p.amount_minor from ledger.posting p join ledger.journal j on j.id = p.journal_id join ledger.account a on a.id = p.account_id
            where j.settlement_batch_id = @Id order by p.line_no
            """, new { batch.Id });
        Assert.Equal(["D merchant_payable 19400", "C merchant_receivable 3880", "C bank_clearing 15520"], lines);
        Assert.Equal(15_520, Assert.Single(await system.ProviderOperationsAsync(batch.Id, "PAYOUT")).GetProperty("amount_minor").GetInt64());
        // The rest of the first payment, in another late refund, gives back the rest of its fee to the satang.
        Assert.Equal("refund_not_covered", (await user.Refund(payments[0])).Expect(409).Code);
        await LimitAsync(id, 6_000);
        Assert.Equal(180, (await user.Refund(payments[0])).Expect(200).Long("fee_reversal_minor"));
        await system.Db.AssertInvariantsAsync();
    }

    [Fact]
    public async Task A_refund_that_later_payouts_cannot_cover_is_refused()
    {
        var (id, user, payments) = await PaidOutAsync(0, 10_000);
        Assert.Equal("refund_not_covered", (await user.Refund(payments[0], 1)).Expect(409).Code);
        await user.CapturedAsync(5_000); // 48.50 is owed to them again
        // Only their share counts. The fee that goes back with it was ours.
        Assert.Equal("refund_not_covered", (await user.Refund(payments[0], 5_001)).Expect(409).Code);
        (await user.Refund(payments[0], 3_000)).Expect(200);
        Assert.Equal("refund_not_covered", (await user.Refund(payments[0], 2_001)).Expect(409).Code);
        (await user.Refund(payments[0], 2_000)).Expect(200);
        Assert.Equal(4_850, await OwedAsync(id));
        Assert.Equal(1, await system.ScalarAsync("select (count(*) = 2)::int from pay.refund where merchant_id = @id and after_payout", new { id }));
    }

    [Fact]
    public async Task Refunds_at_the_same_moment_cannot_together_exceed_what_covers_them()
    {
        var (id, user, payments) = await PaidOutAsync(10_000, [.. Enumerable.Repeat(4_000L, 12)]);
        var answers = await Task.WhenAll(payments.Select(p => user.Refund(p, 4_000)));
        Assert.All(answers.Where(a => a.Status != HttpStatusCode.OK), a => Assert.Equal("refund_not_covered", a.Code));
        // The share of each is 38.80, whether it is under way or done: two fit, a third does not.
        Assert.Equal(2, answers.Count(a => a.Status == HttpStatusCode.OK));
        Assert.Equal(2 * 3_880, await OwedAsync(id));
    }

    /// <summary>Money we hold for a merchant who owes us is what covers the debt. Giving it back to customers would leave the debt without cover.</summary>
    [Fact]
    public async Task An_ordinary_refund_cannot_take_away_what_covers_a_late_one()
    {
        var (id, user, payments) = await PaidOutAsync(0, 10_000);
        var second = await user.CapturedAsync(10_000);
        (await user.Refund(payments[0])).Expect(200);
        Assert.Equal((9_700, 9_700), (await OwedAsync(id), await system.PayableAsync(id)));
        Assert.Equal("refund_not_covered", (await user.Refund(second, 1_000)).Expect(409).Code);
        await LimitAsync(id, 970); // Somebody decided to lend it. The fee of this payment goes back with it, so 970 are enough for 1,000.
        (await user.Refund(second, 1_000)).Expect(200);
        Assert.Equal("refund_not_covered", (await user.Refund(second, 100)).Expect(409).Code);
        await system.Db.AssertInvariantsAsync();
    }

    [Fact]
    public async Task Late_and_ordinary_refunds_at_the_same_moment_cannot_count_on_the_same_money()
    {
        for (var round = 0; round < 5; round++)
        {
            var (id, user, payments) = await PaidOutAsync(0, 10_000);
            var second = await user.CapturedAsync(10_000);
            var answers = await Task.WhenAll(user.Refund(payments[0]), user.Refund(second));
            Assert.Equal("refund_not_covered", Assert.Single(answers, a => a.Status != HttpStatusCode.OK).Code);
            Assert.True(await OwedAsync(id) <= await system.PayableAsync(id));
        }
    }

    [Fact]
    public async Task Nothing_is_paid_out_that_a_refund_without_an_answer_still_counts_on()
    {
        var (id, user) = await system.NewMerchantAsync("late", 300);
        var first = await user.CapturedAsync(10_000, "refund:timeout,refund:no_webhook");
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(id)).Id, "PAID");
        await user.CapturedAsync(10_000);
        await system.ReconcileAsync();
        var refund = user.Refund(first);
        await using (var c = await system.Db.Owner.OpenAsync())
        {
            // The answer cannot be booked while this row is locked. Locked while the provider is still being asked: once the caller
            // has its 202, the worker needs only a moment to find the answer.
            await using var hold = await c.BeginTransactionAsync();
            await using (var command = new Npgsql.NpgsqlCommand($"select 1 from pay.attempt where merchant_id = '{id}' and operation = 'REFUND' and status in ('PENDING', 'UNKNOWN') for update", c, hold))
                await PseSystem.WaitAsync("the refund to be written down", async () => await command.ExecuteScalarAsync() is not null);
            Assert.Equal("refund_unconfirmed", (await system.Operator.Post("/v1/admin/settlements", new { merchant_id = id })).Expect(409).Code);
            await hold.RollbackAsync();
        }
        (await refund).Expect(202);
        await PseSystem.WaitAsync("the refund to be booked", async () => await OwedAsync(id) == 9_700);
        Assert.Equal("owed_by_merchant", (await system.Operator.Post("/v1/admin/settlements", new { merchant_id = id })).Expect(422).Code);
        await user.CapturedAsync(20_000);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(id)).Id, "PAID");
        Assert.Equal((0, 0), (await OwedAsync(id), await system.PayableAsync(id)));
    }

    /// <summary>Both would be right alone. Together the payout would take back a debt that is gone, and its journal could never be booked.</summary>
    [Fact]
    public async Task A_debt_cannot_be_given_up_and_taken_back_at_the_same_moment()
    {
        var (id, user, payments) = await PaidOutAsync(20_000, 10_000);
        (await user.Refund(payments[0], 5_000)).Expect(200);
        await user.CapturedAsync(20_000);
        await system.ReconcileAsync();
        var receivable = await system.Db.App.SingleOrDefaultAsync<Guid>("select id from ledger.account where code = @Code", new { Code = $"merchant_receivable:{id}:THB" });
        var proposed = (await system.Operator.Post("/v1/admin/ledger/adjustments", new
        {
            reason = "the shop closed for good",
            postings = new[] { new { account_id = PlatformAccounts.PlatformFunds, side = "D", amount_minor = 4_850 }, new { account_id = receivable, side = "C", amount_minor = 4_850 } },
        })).Expect(201);
        Task<ApiResult> approval, creation;
        await using (var c = await system.Db.Owner.OpenAsync())
        {
            // Both write to the audit trail last, so this holds them just before they commit.
            await using var hold = await c.BeginTransactionAsync();
            await using (var command = new Npgsql.NpgsqlCommand("lock table ops.audit in share mode", c, hold)) await command.ExecuteNonQueryAsync();
            approval = system.Approver.Post($"/v1/admin/ledger/adjustments/{proposed.Id}/approve");
            await Task.Delay(700);
            creation = system.Operator.Post("/v1/admin/settlements", new { merchant_id = id });
            await Task.Delay(700);
            await hold.RollbackAsync();
        }
        (await approval).Expect(200);
        Assert.Equal((0, 19_400), ((await creation).Expect(201).Long("recovered_minor"), (await creation).Long("amount_minor")));
        Assert.Equal(0, await OwedAsync(id));
        await system.Db.AssertInvariantsAsync();
    }

    /// <summary>A copy of the release before ADR 0008 may still have created a merchant after the migration ran.</summary>
    [Fact]
    public async Task A_merchant_without_a_receivable_account_gets_one_when_it_is_needed()
    {
        await using var c = await system.Db.App.OpenAsync();
        await using var undo = await c.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await using (var old = new Npgsql.NpgsqlCommand($"""
            insert into pay.merchant (id, name, fee_bps) values ('{id}', 'from an old copy', 300);
            insert into ledger.account (id, code, type, normal_side, currency, merchant_id, allow_negative) values (gen_random_uuid(), 'merchant_payable:{id}:THB', 'MERCHANT_PAYABLE', 'C', 'THB', '{id}', false);
            """, c, undo)) await old.ExecuteNonQueryAsync();
        var account = await LedgerService.ReceivableAccountAsync(c, id);
        Assert.Equal(account, await LedgerService.ReceivableAccountAsync(c, id));
        Assert.DoesNotContain(await Invariants.VerifyAsync(c), r => r.Violations > 0);
        await undo.RollbackAsync();
    }

    [Fact]
    public async Task Nothing_is_paid_out_while_the_merchant_owes_more_than_their_new_payments_are_worth()
    {
        var (id, user, payments) = await PaidOutAsync(20_000, 10_000);
        (await user.Refund(payments[0])).Expect(200);
        await user.CapturedAsync(8_000);
        await system.ReconcileAsync();
        Assert.Equal(0, (await system.Auditor.Get($"/v1/admin/settlements/eligible?merchantId={id}")).Expect(200).Long("amount_minor"));
        Assert.Equal("owed_by_merchant", (await system.Operator.Post("/v1/admin/settlements", new { merchant_id = id })).Expect(422).Code);
        await user.CapturedAsync(8_000);
        await system.ReconcileAsync();
        var batch = await system.SettleAsync(id);
        Assert.Equal((2, 15_520 - 9_700), (batch.ItemCount, batch.AmountMinor));
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Equal(0, await OwedAsync(id));
    }

    /// <summary>A debt is taken back once, also when the first batch never pays.</summary>
    [Fact]
    public async Task A_batch_that_is_cancelled_or_refused_leaves_the_debt_to_the_next_one()
    {
        var (id, user, payments) = await PaidOutAsync(20_000, 10_000);
        (await user.Refund(payments[0], 5_000)).Expect(200);
        await user.CapturedAsync(20_000);
        await system.ReconcileAsync();
        var cancelled = await system.SettleAsync(id, approve: false);
        (await system.Operator.Post($"/v1/admin/settlements/{cancelled.Id}/cancel", new { reason = "wrong day" })).Expect(200);
        var refused = await system.SettleAsync(id, "payout:decline");
        await system.WaitForBatchAsync(refused.Id, "FAILED");
        Assert.Equal(4_850, await OwedAsync(id));
        var paid = await system.SettleAsync(id, "payout:timeout,payout:no_webhook");
        Assert.All([cancelled, refused, paid], b => Assert.Equal((4_850, 19_400 - 4_850), (b.RecoveredMinor, b.AmountMinor)));
        await system.WaitForBatchAsync(paid.Id, "PAID");
        Assert.Equal(0, await OwedAsync(id));
    }

    [Fact]
    public async Task Two_batches_of_one_merchant_do_not_take_the_same_debt_back_twice()
    {
        var (id, user, payments) = await PaidOutAsync(20_000, 10_000);
        (await user.Refund(payments[0], 5_000)).Expect(200);
        await user.CapturedAsync(20_000);
        await system.ReconcileAsync();
        var middle = DateTime.UtcNow;
        await user.CapturedAsync(30_000);
        await system.ReconcileAsync();
        var created = await Task.WhenAll(system.Operator.Post("/v1/admin/settlements", new { merchant_id = id, cutoff = middle }), Task.Run(async () => { await Task.Delay(5); return await system.Operator.Post("/v1/admin/settlements", new { merchant_id = id }); }));
        Assert.Equal(4_850, created.Where(r => r.Status == HttpStatusCode.Created).Sum(r => r.Long("recovered_minor")));
        await system.Db.AssertInvariantsAsync();
    }

    [Theory]
    [InlineData("refund:timeout,refund:no_webhook")]
    [InlineData("refund:lost")]
    public async Task A_late_refund_whose_answer_is_lost_is_booked_once(string scenario)
    {
        var (id, user) = await system.NewMerchantAsync("late", 300);
        await LimitAsync(id, 20_000);
        var payment = await user.CapturedAsync(10_000, scenario);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(id)).Id, "PAID");
        var key = Guid.NewGuid().ToString();
        (await user.Refund(payment, 10_000, key)).Expect(202);
        Assert.Equal(0, await OwedAsync(id));
        await PseSystem.WaitAsync("the refund to be confirmed", async () => (await user.Refund(payment, 10_000, key)).Status == HttpStatusCode.OK);
        Assert.Equal(9_700, await OwedAsync(id));
        Assert.Single(await system.ProviderOperationsAsync(payment, "REFUND"));
    }

    [Fact]
    public async Task A_correction_can_write_off_a_debt_but_not_one_that_a_payout_is_taking_back()
    {
        var (id, user, payments) = await PaidOutAsync(20_000, 10_000);
        (await user.Refund(payments[0], 5_000)).Expect(200);
        var receivable = await system.Db.App.SingleOrDefaultAsync<Guid>("select id from ledger.account where code = @Code", new { Code = $"merchant_receivable:{id}:THB" });
        object WriteOff(long amount) => new { reason = "the shop closed for good", postings = new[] { new { account_id = PlatformAccounts.FeeRevenue, side = "D", amount_minor = amount }, new { account_id = receivable, side = "C", amount_minor = amount } } };
        await user.CapturedAsync(20_000);
        await system.ReconcileAsync();
        var batch = await system.SettleAsync(id, approve: false);
        Assert.Equal("needed_by_payments", (await system.Operator.Post("/v1/admin/ledger/adjustments", WriteOff(1))).Expect(409).Code);
        (await system.Operator.Post($"/v1/admin/settlements/{batch.Id}/cancel", new { reason = "written off instead" })).Expect(200);
        var proposed = (await system.Operator.Post("/v1/admin/ledger/adjustments", WriteOff(150))).Expect(201);
        (await system.Approver.Post($"/v1/admin/ledger/adjustments/{proposed.Id}/approve")).Expect(200);
        Assert.Equal(4_700, await OwedAsync(id));
        Assert.Equal(19_400 - 4_700, (await system.SettleAsync(id, approve: false)).AmountMinor);
    }

    [Fact]
    public async Task Only_an_approver_decides_how_much_a_merchant_may_owe_and_it_is_audited()
    {
        var (id, user) = await system.NewMerchantAsync("late", 300);
        var body = new { limit_minor = 5_000, reason = "known shop" };
        foreach (var other in new[] { system.Operator, system.Auditor, user }) (await other.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{id}/receivable-limit", body)).Expect(403);
        Assert.Equal("reason_required", (await system.Approver.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{id}/receivable-limit", new { limit_minor = 1, reason = " " })).Expect(422).Code);
        Assert.Equal("invalid_limit", (await system.Approver.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{id}/receivable-limit", new { limit_minor = -1, reason = "x" })).Expect(422).Code);
        (await system.Approver.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{Guid.NewGuid()}/receivable-limit", body)).Expect(404);
        await LimitAsync(id, 5_000);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where action = 'merchant.receivable_limit' and resource = @r and details ->> 'now' = '5000' and details ->> 'old' = '0'", new { r = $"merchant:{id}" }));
    }

    [Fact]
    public async Task Verify_reports_a_late_refund_without_a_payout_and_a_recovery_without_a_debt()
    {
        var (_, user) = await system.NewMerchantAsync("late", 300);
        await user.Refund(await user.CapturedAsync(4_000), 1_000);
        var (id, _) = await system.NewMerchantAsync("late", 300);
        await using var c = await system.Db.Owner.OpenAsync();
        foreach (var (sql, check) in new[]
        {
            ("update pay.refund set after_payout = true", "late_refund_was_paid_out"),
            ($"insert into settle.batch (id, merchant_id, currency, cutoff, status, item_count, amount_minor, recovered_minor, payout_ref, created_by) values (gen_random_uuid(), '{id}', 'THB', now(), 'OPEN', 1, 1, 5, 'x', 'x')", "recovery_is_owed"),
        })
        {
            await using var undo = await c.BeginTransactionAsync();
            await using (var damage = new Npgsql.NpgsqlCommand(sql, c, undo)) await damage.ExecuteNonQueryAsync();
            Assert.True((await Invariants.VerifyAsync(c)).Single(r => r.Check == check).Violations > 0, check);
            await undo.RollbackAsync();
        }
    }
}

/// <summary>Alone in its system, because it needs a bank account that nobody else fills.</summary>
public sealed class PayoutFundingTests(PseSystem system) : IClassFixture<PseSystem>
{
    [Fact]
    public async Task A_payout_waits_until_the_bank_account_holds_enough_for_it()
    {
        // One shop has its money and gives all of it back to the customer. The provider takes that from us, out of the money of the other shop.
        var (first, one) = await system.NewMerchantAsync("first", 300);
        (await system.Approver.SendAsync(HttpMethod.Put, $"/v1/admin/merchants/{first}/receivable-limit", new { limit_minor = 10_000, reason = "known shop" })).Expect(204);
        var payment = await one.CapturedAsync(10_000);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(first)).Id, "PAID");
        (await one.Refund(payment)).Expect(200);
        var (second, other) = await system.NewMerchantAsync("second", 300);
        await other.CapturedAsync(10_000);
        await system.ReconcileAsync();
        Assert.Equal(300, await system.BalanceAsync("bank_clearing:THB"));

        var batch = await system.SettleAsync(second);
        await PseSystem.WaitAsync("the shortage to be reported", async () => (await system.Auditor.Get("/v1/admin/ops/summary")).Expect(200).Long("settlements_unfunded") == 1);
        await Task.Delay(500);
        Assert.Equal("LOCKED", await system.BatchStatusAsync(batch.Id));
        Assert.Empty(await system.ProviderOperationsAsync(batch.Id, "PAYOUT"));
        var forced = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => system.Db.App.ExecuteAsync("update settle.batch set status = 'PROCESSING' where id = @Id", new { batch.Id }));
        Assert.Equal("payout_is_funded", forced.ConstraintName);

        // We put in our own money, with two people as for every correction, and the payout goes on by itself.
        var topUp = (await system.Operator.Post("/v1/admin/ledger/adjustments", new
        {
            reason = "transfer from our operating account", postings = new[] { new { account_id = PlatformAccounts.BankClearing, side = "D", amount_minor = 9_400 }, new { account_id = PlatformAccounts.PlatformFunds, side = "C", amount_minor = 9_400 } },
        })).Expect(201);
        (await system.Approver.Post($"/v1/admin/ledger/adjustments/{topUp.Id}/approve")).Expect(200);
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Equal((0, 9_700), (await system.BalanceAsync("bank_clearing:THB"), await system.BalanceAsync($"merchant_receivable:{first}:THB")));
        // And it cannot be taken out again while the bank account needs it.
        Assert.Equal("needed_by_payments", (await system.Operator.Post("/v1/admin/ledger/adjustments", new
        {
            reason = "transfer back to our operating account", postings = new[] { new { account_id = PlatformAccounts.PlatformFunds, side = "D", amount_minor = 1 }, new { account_id = PlatformAccounts.BankClearing, side = "C", amount_minor = 1 } },
        })).Expect(409).Code);
    }
}
