using System.Net;
using System.Text.Json;
using Pse.Settlement;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

public sealed class SettlementTests(PseSystem system) : IClassFixture<PseSystem>
{
    private async Task<(Guid Id, ApiUser User)> FundedMerchantAsync(params long[] amounts)
    {
        var (id, user) = await system.NewMerchantAsync("shop", 300);
        foreach (var amount in amounts) await user.CapturedAsync(amount);
        await system.ReconcileAsync();
        return (id, user);
    }

    [Fact]
    public async Task Payments_become_eligible_only_after_the_provider_statement_confirms_them()
    {
        var (id, user) = await system.NewMerchantAsync("shop", 300);
        await user.CapturedAsync(10_000);
        Assert.Equal("nothing_to_settle", (await system.Operator.Post("/v1/admin/settlements", new { merchant_id = id })).Expect(422).Code);
        await system.ReconcileAsync();
        var preview = (await system.Auditor.Get($"/v1/admin/settlements/eligible?merchantId={id}")).Expect(200);
        Assert.Equal((1, 9_700), (preview.Long("item_count"), preview.Long("amount_minor")));
    }

    [Fact]
    public async Task A_payout_clears_the_payable_and_leaves_the_fee()
    {
        var (id, user) = await FundedMerchantAsync(10_000, 5_555);
        var refunded = await user.CapturedAsync(2_000);
        await user.Refund(refunded, 500);
        await system.ReconcileAsync();
        var payable = await system.PayableAsync(id);
        var batch = await system.SettleAsync(id);
        Assert.Equal((3, payable), (batch.ItemCount, batch.AmountMinor));
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Equal(0, await system.PayableAsync(id));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where settlement_batch_id = @Id and purpose = 'PAYOUT'", new { batch.Id }));
        Assert.Single(await system.ProviderOperationsAsync(batch.Id, "PAYOUT"));
    }

    [Fact]
    public async Task Creator_cannot_approve_and_the_approver_must_confirm_the_amount()
    {
        var (id, _) = await FundedMerchantAsync(10_000);
        var batch = await system.SettleAsync(id, approve: false);
        // Same person, even holding an approver credential.
        var sameName = await system.StaffAsync("approver", "olivia");
        Assert.Equal("four_eyes", (await sameName.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.AmountMinor })).Expect(403).Code);
        (await system.Operator.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.AmountMinor })).Expect(403);
        Assert.Equal("amount_changed", (await system.Approver.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.AmountMinor + 1 })).Expect(409).Code);
        await Task.Delay(300);
        Assert.Equal("OPEN", await system.BatchStatusAsync(batch.Id));
        Assert.Empty(await system.ProviderOperationsAsync(batch.Id, "PAYOUT"));
    }

    [Fact]
    public async Task A_payment_in_a_batch_cannot_be_refunded_until_the_batch_is_cancelled()
    {
        var (id, user) = await system.NewMerchantAsync("shop", 300);
        var payment = await user.CapturedAsync(10_000);
        await system.ReconcileAsync();
        var batch = await system.SettleAsync(id, approve: false);
        Assert.Equal("payment_in_settlement", (await user.Refund(payment)).Expect(409).Code);
        (await system.Operator.Post($"/v1/admin/settlements/{batch.Id}/cancel", new { reason = "customer wants a refund" })).Expect(200);
        (await user.Refund(payment)).Expect(200);
        Assert.Equal(0, await system.PayableAsync(id));
    }

    [Fact]
    public async Task After_payout_a_refund_is_refused_explicitly()
    {
        var (id, user) = await system.NewMerchantAsync("shop", 300);
        var payment = await user.CapturedAsync(10_000);
        await system.ReconcileAsync();
        var batch = await system.SettleAsync(id);
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Equal("payment_in_settlement", (await user.Refund(payment)).Expect(409).Code);
    }

    /// <summary>A merchant asks when the money comes, so a payment says which payout it is part of. A cancelled batch lets go of it.</summary>
    [Fact]
    public async Task A_payment_says_how_far_its_payout_has_come_and_only_to_its_own_merchant()
    {
        var (id, user) = await system.NewMerchantAsync("shop", 300);
        var (_, stranger) = await system.NewMerchantAsync("other shop", 300);
        var payment = await user.CapturedAsync(10_000);
        async Task<JsonElement> Payout() => (await user.PaymentAsync(payment)).GetProperty("payout");
        Assert.Equal(JsonValueKind.Null, (await Payout()).ValueKind);
        await system.ReconcileAsync();

        var first = await system.SettleAsync(id, approve: false);
        var open = await Payout();
        Assert.Equal((first.Id, "OPEN", 9_700L, JsonValueKind.Null), (open.GetProperty("batch_id").GetGuid(), open.GetProperty("status").GetString(), open.GetProperty("net_minor").GetInt64(), open.GetProperty("completed_at").ValueKind));
        (await system.Operator.Post($"/v1/admin/settlements/{first.Id}/cancel", new { reason = "wrong day" })).Expect(200);
        Assert.Equal(JsonValueKind.Null, (await Payout()).ValueKind);

        var second = await system.SettleAsync(id);
        await system.WaitForBatchAsync(second.Id, "PAID");
        var paid = await Payout();
        Assert.Equal((second.Id, "PAID"), (paid.GetProperty("batch_id").GetGuid(), paid.GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.String, paid.GetProperty("completed_at").ValueKind);
        (await stranger.Get($"/v1/payment-intents/{payment}")).Expect(404);
    }

    /// <summary>Fault matrix: "Two workers attempt same settlement", plus two operators creating it.</summary>
    [Fact]
    public async Task Concurrent_creation_and_two_workers_pay_once()
    {
        var (id, _) = await FundedMerchantAsync(10_000, 20_000, 30_000);
        var created = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => system.Operator.Post("/v1/admin/settlements", new { merchant_id = id })));
        var batch = Shared.Json.Read<Batch>(Assert.Single(created, r => r.Status == HttpStatusCode.Created).Raw);
        Assert.All(created.Where(r => r.Status != HttpStatusCode.Created), r => Assert.Equal("nothing_to_settle", r.Code));

        await using var second = Pse.Worker.WorkerApp.Build([], b => { foreach (var (k, v) in system.Settings("http://127.0.0.1:0")) b.Configuration[k] = v; b.WebHost.UseSetting("urls", "http://127.0.0.1:0"); });
        await second.StartAsync();
        (await system.Approver.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.AmountMinor })).Expect(200);
        await system.WaitForBatchAsync(batch.Id, "PAID");
        await second.StopAsync();
        Assert.Equal(1, Assert.Single(await system.ProviderOperationsAsync(batch.Id, "PAYOUT")).GetProperty("requests").GetInt32());
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where settlement_batch_id = @Id", new { batch.Id }));
    }

    [Theory]
    [InlineData("payout:timeout,payout:no_webhook")]
    [InlineData("payout:lost")]
    [InlineData("payout:pending")]
    [InlineData("payout:unavailable")]
    public async Task An_unknown_payout_posts_nothing_until_it_is_confirmed(string scenario)
    {
        var (id, _) = await FundedMerchantAsync(10_000);
        var batch = await system.SettleAsync(id, scenario);
        var sawUnresolved = false;
        await PseSystem.WaitAsync("the payout to be confirmed", async () =>
        {
            // One statement, one snapshot: the payout journal and the PAID status may only ever appear together.
            var consistent = await system.ScalarAsync("select count(*) from settle.batch b where b.id = @Id and (b.status = 'PAID') = exists (select 1 from ledger.journal j where j.settlement_batch_id = b.id)", new { batch.Id });
            Assert.Equal(1, consistent);
            var status = await system.BatchStatusAsync(batch.Id);
            sawUnresolved |= status is "PROCESSING" or "UNKNOWN";
            return status == "PAID";
        });
        Assert.True(sawUnresolved);
        Assert.Single(await system.ProviderOperationsAsync(batch.Id, "PAYOUT"));
        Assert.Equal(0, await system.PayableAsync(id));
    }

    [Fact]
    public async Task A_declined_payout_posts_nothing_and_its_payments_go_into_a_new_batch()
    {
        var (id, _) = await FundedMerchantAsync(10_000, 4_000);
        var payable = await system.PayableAsync(id);
        var failed = await system.SettleAsync(id, "payout:decline");
        await system.WaitForBatchAsync(failed.Id, "FAILED");
        Assert.Equal(payable, await system.PayableAsync(id));
        var retry = await system.SettleAsync(id);
        Assert.NotEqual(failed.PayoutRef, retry.PayoutRef);
        Assert.Equal(failed.AmountMinor, retry.AmountMinor);
        await system.WaitForBatchAsync(retry.Id, "PAID");
        Assert.Equal(0, await system.PayableAsync(id));
    }

    /// <summary>The race ADR 0003 is about: a refund and a batch reach for the same payment at the same moment.</summary>
    [Fact]
    public async Task Refund_and_settlement_never_both_win()
    {
        var (id, user) = await system.NewMerchantAsync("race", 300);
        var payments = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => user.CapturedAsync(10_000)));
        await system.ReconcileAsync();
        var refunds = payments.Select(async p => { await Task.Delay(Random.Shared.Next(0, 25)); return await user.Refund(p, 4_000); }).ToArray();
        var batches = Enumerable.Range(0, 3).Select(async i => { await Task.Delay(i * 8); return await system.Operator.Post("/v1/admin/settlements", new { merchant_id = id }); }).ToArray();
        await Task.WhenAll(Task.WhenAll(refunds), Task.WhenAll(batches));
        for (var i = 0; i < payments.Length; i++)
        {
            var refunded = (await refunds[i]).Status == HttpStatusCode.OK;
            if (!refunded) Assert.Equal("payment_in_settlement", (await refunds[i]).Code);
            // If it is in a batch, the frozen net must include exactly the refunds that succeeded.
            var net = await system.Db.App.SingleOrDefaultAsync<long?>("select net_minor from settle.item where intent_id = @Id and released_at is null", new { Id = payments[i] });
            if (net is not null) Assert.Equal(refunded ? 10_000 - 4_000 - (300 - 120) : 9_700, net);
        }
        await system.Db.AssertInvariantsAsync();
    }

    [Fact]
    public async Task The_frozen_batch_cannot_be_edited_even_with_sql()
    {
        var (id, _) = await FundedMerchantAsync(10_000);
        var batch = await system.SettleAsync(id, approve: false);
        foreach (var sql in new[] { "update settle.batch set amount_minor = 1 where id = @Id", "update settle.batch set status = 'PAID', approved_by = 'x' where id = @Id", "update settle.item set net_minor = 1 where batch_id = @Id", "delete from settle.item where batch_id = @Id" })
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => system.Db.App.ExecuteAsync(sql, new { batch.Id }));
    }

    [Fact]
    public async Task No_payment_can_be_added_to_a_batch_or_leave_it_before_the_batch_has_failed()
    {
        var (id, user) = await FundedMerchantAsync(10_000);
        var batch = await system.SettleAsync(id, approve: false);
        await user.CapturedAsync(5_000);
        await system.ReconcileAsync();
        const string add = """
            insert into settle.item (batch_id, merchant_id, intent_id, captured_minor, refunded_minor, fee_minor, net_minor)
            select @Id, i.merchant_id, i.id, i.captured_minor, 0, i.fee_minor, i.captured_minor - i.fee_minor
            from pay.payment_intent i join settle.batch b on b.id = @Id and b.merchant_id = i.merchant_id where i.captured_minor = 5000
            """;
        const string release = "update settle.item set released_at = now() where batch_id = @Id";
        async Task RefusedAsync(string sql) => Assert.Equal("23001", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => system.Db.App.ExecuteAsync(sql, new { batch.Id }))).SqlState);
        await RefusedAsync(add);
        await RefusedAsync(release);
        (await system.Approver.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.AmountMinor })).Expect(200);
        await system.WaitForBatchAsync(batch.Id, "PAID");
        await RefusedAsync(add);
        await RefusedAsync(release); // it would make a paid payment eligible again
        Assert.Equal(5_000 - 150, (await system.SettleAsync(id)).AmountMinor);
    }

    /// <summary>Each kind of damage is reported by the check made for it. Every one is undone, so the next starts from sound books.</summary>
    [Fact]
    public async Task Verify_names_the_check_for_each_kind_of_damage()
    {
        var (id, user) = await FundedMerchantAsync(10_000, 20_000);
        await user.Refund(await user.CapturedAsync(4_000), 1_000);
        await system.ReconcileAsync();
        await system.WaitForBatchAsync((await system.SettleAsync(id)).Id, "PAID");
        var post = $"select ledger.post_journal('t', 'ADJUSTMENT', 'THB', '[{{\"account_id\":\"{Ledger.PlatformAccounts.BankClearing}\",\"side\":\"D\",\"amount_minor\":1}},{{\"account_id\":\"{Ledger.PlatformAccounts.FeeRevenue}\",\"side\":\"C\",\"amount_minor\":1}}]')";
        await using var c = await system.Db.Owner.OpenAsync();
        foreach (var (sql, check) in new[]
        {
            ("update pay.payment_intent set fee_bps = 1", "fee_matches_rate"),
            ("update pay.payment_intent set provider_settled_at = null", "received_from_one_source"),
            ("update pay.refund set provider_settled_at = null", "received_from_one_source"),
            ("update recon.statement_line set status = 'EXCEPTION', attempt_id = null", "received_from_one_source"),
            ("delete from pay.attempt where operation = 'REFUND'", "refund_has_successful_attempt"),
            ("delete from pay.attempt where operation = 'PAYOUT'", "payout_has_successful_attempt"),
            ("alter table settle.batch disable trigger user; update settle.batch set status = 'UNKNOWN' where status = 'PAID'", "pending_has_open_attempt"),
            ("alter table settle.batch disable trigger user; update settle.batch set status = 'FAILED' where status = 'PAID'", "closed_batch_holds_nothing"),
            ("alter table settle.item disable trigger user; update settle.item set released_at = now()", "payment_paid_out_once"),
            (post, "adjustment_is_approved"),
            (post, "control_account_matches_business"),
        })
        {
            await using var undo = await c.BeginTransactionAsync();
            if (sql.StartsWith("delete", StringComparison.Ordinal) || sql.Contains("attempt_id = null", StringComparison.Ordinal))
                await using (var free = new Npgsql.NpgsqlCommand("alter table recon.statement_line drop constraint statement_line_attempt_id_fkey; delete from recon.reconciliation_case", c, undo)) await free.ExecuteNonQueryAsync();
            await using (var damage = new Npgsql.NpgsqlCommand(sql, c, undo)) await damage.ExecuteNonQueryAsync();
            var found = await Ledger.Invariants.VerifyAsync(c);
            Assert.True(found.Single(r => r.Check == check).Violations > 0, $"{check} did not report: {sql}");
            await undo.RollbackAsync();
        }
    }
}
