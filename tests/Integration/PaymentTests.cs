using System.Net;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

public sealed class PaymentLifecycleTests(PseSystem system) : IClassFixture<PseSystem>
{
    private readonly ApiUser merchant = system.Merchant;

    [Fact]
    public async Task Authorize_posts_nothing_and_capture_posts_the_documented_journal()
    {
        var (id, user) = await system.NewMerchantAsync("doc example", 300);
        var payment = await user.AuthorizedAsync(10_000);
        Assert.Equal(0, await system.PayableAsync(id));
        var r = (await user.Post($"/v1/payment-intents/{payment}/capture")).Expect(200);
        Assert.Equal(("CAPTURED", 10_000, 300, 9_700), (r.Text("status"), r.Long("captured_minor"), r.Long("fee_minor"), r.Long("merchant_net_minor")));
        Assert.Equal(9_700, await system.PayableAsync(id));
        var journal = (await system.Auditor.Get($"/v1/admin/ledger/journals?paymentId={payment}")).Expect(200).Json[0];
        Assert.Equal(["D provider_clearing:THB 10000", "C fee_revenue:THB 300", $"C merchant_payable:{id}:THB 9700"],
            journal.GetProperty("postings").EnumerateArray().Select(p => $"{p.GetProperty("side")} {p.GetProperty("code")} {p.GetProperty("amount_minor")}").OrderByDescending(x => x[0]).ThenBy(x => x));
    }

    [Fact]
    public async Task Three_partial_refunds_return_the_whole_fee()
    {
        var (id, user) = await system.NewMerchantAsync("refund example", 300);
        var payment = await user.CapturedAsync(9_999);
        var reversals = new List<long>();
        for (var i = 0; i < 3; i++) reversals.Add((await user.Refund(payment, 3_333)).Expect(200).Long("fee_reversal_minor"));
        Assert.Equal([99, 100, 100], reversals);
        Assert.Equal(0, await system.PayableAsync(id));
        Assert.Equal("REFUNDED", (await user.PaymentAsync(payment)).GetProperty("payment").GetProperty("refund_status").GetString());
        Assert.Equal("refund_exceeds_captured", (await user.Refund(payment, 1)).Expect(422).Code);
    }

    [Fact]
    public async Task Partial_capture_works_once_and_never_above_the_authorization()
    {
        var id = await merchant.AuthorizedAsync(5_000);
        Assert.Equal("capture_exceeds_authorized", (await merchant.Post($"/v1/payment-intents/{id}/capture", new { amount_minor = 5_001 })).Expect(422).Code);
        Assert.Equal("capture_exceeds_authorized", (await merchant.Post($"/v1/payment-intents/{id}/capture", new { amount_minor = 0 })).Expect(422).Code);
        Assert.Equal(4_000, (await merchant.Post($"/v1/payment-intents/{id}/capture", new { amount_minor = 4_000 })).Expect(200).Long("captured_minor"));
        Assert.Equal("illegal_transition", (await merchant.Post($"/v1/payment-intents/{id}/capture", new { amount_minor = 1_000 })).Expect(409).Code);
    }

    [Fact]
    public async Task Void_is_legal_only_before_capture()
    {
        var created = await merchant.CreateAsync();
        Assert.Equal("VOIDED", (await merchant.Post($"/v1/payment-intents/{created}/void")).Expect(200).Text("status"));
        Assert.Empty(await system.ProviderOperationsAsync(created, "VOID"));
        var authorized = await merchant.AuthorizedAsync();
        Assert.Equal("VOIDED", (await merchant.Post($"/v1/payment-intents/{authorized}/void")).Expect(200).Text("status"));
        Assert.Single(await system.ProviderOperationsAsync(authorized, "VOID"));
        Assert.Equal("illegal_transition", (await merchant.Post($"/v1/payment-intents/{authorized}/capture")).Expect(409).Code);
        var captured = await merchant.CapturedAsync();
        Assert.Equal("illegal_transition", (await merchant.Post($"/v1/payment-intents/{captured}/void")).Expect(409).Code);
        Assert.Equal("illegal_transition", (await merchant.Refund(authorized)).Expect(409).Code);
    }

    [Fact]
    public async Task Declines_end_where_the_decision_record_says()
    {
        var auth = await merchant.CreateAsync(scenario: "authorize:decline");
        var declined = (await merchant.Post($"/v1/payment-intents/{auth}/authorize")).Expect(200);
        Assert.Equal(("FAILED", "authorize_declined: declined_by_scenario"), (declined.Text("status"), declined.Text("last_error")));

        var capture = await merchant.AuthorizedAsync(scenario: "capture:decline");
        Assert.Equal("AUTHORIZED", (await merchant.Post($"/v1/payment-intents/{capture}/capture")).Expect(200).Text("status"));
        Assert.Equal("VOIDED", (await merchant.Post($"/v1/payment-intents/{capture}/void")).Expect(200).Text("status"));

        var refund = await merchant.CapturedAsync(scenario: "refund:decline");
        Assert.Equal("FAILED", (await merchant.Refund(refund, 10_000)).Expect(200).Text("status"));
        var payment = (await merchant.PaymentAsync(refund)).GetProperty("payment");
        Assert.Equal((0, 0), (payment.GetProperty("refunded_minor").GetInt64(), payment.GetProperty("refund_pending_minor").GetInt64()));
        Assert.Equal(0, await system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @refund and purpose = 'REFUND'", new { refund }));
    }

    [Theory]
    [InlineData("""{"reference":"r","amount_minor":0,"currency":"THB"}""", 422)]
    [InlineData("""{"reference":"r","amount_minor":-5,"currency":"THB"}""", 422)]
    [InlineData("""{"reference":"r","amount_minor":1000000001,"currency":"THB"}""", 422)]
    [InlineData("""{"reference":"r","amount_minor":100,"currency":"USD"}""", 422)]
    [InlineData("""{"reference":"","amount_minor":100,"currency":"THB"}""", 422)]
    [InlineData("""{"reference":"r","amount_minor":10.5,"currency":"THB"}""", 400)]
    [InlineData("""{"reference":"r","amount_minor":"100","currency":"THB"}""", 400)]
    [InlineData("""{"reference":"r","amount_minor":99999999999999999999,"currency":"THB"}""", 400)]
    [InlineData("""{"reference":"r","amount":100,"amount_minor":100,"currency":"THB"}""", 400)]
    [InlineData("""not json""", 400)]
    public async Task Bad_input_is_refused(string body, int status) => (await merchant.Post("/v1/payment-intents", body)).Expect(status);
}

public sealed class IdempotencyTests(PseSystem system) : IClassFixture<PseSystem>
{
    private readonly ApiUser merchant = system.Merchant;

    [Fact]
    public async Task A_retry_gets_the_same_bytes_and_does_nothing_new()
    {
        var body = new { reference = "o-1", amount_minor = 500, currency = "THB" };
        var first = (await merchant.Post("/v1/payment-intents", body, "create-1")).Expect(201);
        var second = (await merchant.Post("/v1/payment-intents", body, "create-1")).Expect(201);
        Assert.Equal(first.Raw, second.Raw);
        Assert.False(first.Headers.Contains("Idempotent-Replayed"));
        Assert.True(second.Headers.Contains("Idempotent-Replayed"));

        await merchant.Post($"/v1/payment-intents/{first.Id}/authorize");
        var capture = (await merchant.Post($"/v1/payment-intents/{first.Id}/capture", new { amount_minor = 400 }, "cap-1")).Expect(200);
        await merchant.Refund(first.Id, 100);
        // The payment has moved on since. The retry still answers what the first call answered.
        Assert.Equal(capture.Raw, (await merchant.Post($"/v1/payment-intents/{first.Id}/capture", new { amount_minor = 400 }, "cap-1")).Expect(200).Raw);
        Assert.Single(await system.ProviderOperationsAsync(first.Id, "CAPTURE"));
    }

    [Fact]
    public async Task The_same_key_with_another_body_or_payment_is_refused_and_changes_nothing()
    {
        await merchant.Post("/v1/payment-intents", new { reference = "a", amount_minor = 500, currency = "THB" }, "reuse");
        Assert.Equal("idempotency_key_reused", (await merchant.Post("/v1/payment-intents", new { reference = "a", amount_minor = 501, currency = "THB" }, "reuse")).Expect(409).Code);

        var (a, b) = (await merchant.AuthorizedAsync(), await merchant.AuthorizedAsync());
        var original = (await merchant.Post($"/v1/payment-intents/{a}/capture", new { amount_minor = 100 }, "cap-x")).Expect(200);
        Assert.Equal("idempotency_key_reused", (await merchant.Post($"/v1/payment-intents/{a}/capture", new { amount_minor = 200 }, "cap-x")).Expect(409).Code);
        Assert.Equal("idempotency_key_reused", (await merchant.Post($"/v1/payment-intents/{b}/capture", new { amount_minor = 100 }, "cap-x")).Expect(409).Code);
        Assert.Equal(original.Long("captured_minor"), (await merchant.PaymentAsync(a)).GetProperty("payment").GetProperty("captured_minor").GetInt64());
        Assert.Equal("AUTHORIZED", await merchant.StatusAsync(b));
    }

    [Fact]
    public async Task Keys_belong_to_one_merchant()
    {
        var body = new { reference = "a", amount_minor = 500, currency = "THB" };
        Assert.NotEqual((await merchant.Post("/v1/payment-intents", body, "shared")).Expect(201).Id, (await system.OtherMerchant.Post("/v1/payment-intents", body, "shared")).Expect(201).Id);
    }

    [Fact]
    public async Task A_refused_request_does_not_burn_the_key()
    {
        var id = await merchant.CreateAsync();
        (await merchant.Post($"/v1/payment-intents/{id}/capture", null, "early")).Expect(409);
        (await merchant.Post($"/v1/payment-intents/{id}/authorize")).Expect(200);
        (await merchant.Post($"/v1/payment-intents/{id}/capture", null, "early")).Expect(200);
    }

    [Fact]
    public async Task A_missing_key_is_refused()
    {
        var r = await merchant.SendAsync(HttpMethod.Post, "/v1/payment-intents", new { reference = "a", amount_minor = 500, currency = "THB" });
        Assert.Equal("idempotency_key_required", r.Expect(400).Code);
    }

    /// <summary>Fault matrix: "Same capture key repeated 100 times concurrently".</summary>
    [Fact]
    public async Task One_hundred_concurrent_captures_with_one_key_have_one_effect()
    {
        var id = await merchant.AuthorizedAsync(10_000);
        var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => merchant.Post($"/v1/payment-intents/{id}/capture", null, "storm")));
        Assert.All(results, r => Assert.True(r.Status is HttpStatusCode.OK or HttpStatusCode.Accepted, r.Raw));
        var operation = Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        Assert.Equal(1, operation.GetProperty("requests").GetInt32()); // not even a deduplicated second call
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @id", new { id }));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from pay.attempt where intent_id = @id and operation = 'CAPTURE'", new { id }));
    }

    [Fact]
    public async Task Concurrent_captures_with_different_keys_have_one_effect()
    {
        var id = await merchant.AuthorizedAsync(10_000);
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => merchant.Post($"/v1/payment-intents/{id}/capture")));
        Assert.Single(results, r => r.Status == HttpStatusCode.OK);
        Assert.Equal(39, results.Count(r => r.Status == HttpStatusCode.Conflict));
        Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @id", new { id }));
    }

    /// <summary>Fault matrix: "Two concurrent refunds exceeding capture".</summary>
    [Fact]
    public async Task Concurrent_refunds_cannot_exceed_the_capture()
    {
        var id = await merchant.CapturedAsync(10_000);
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => merchant.Refund(id, 3_000)));
        Assert.Equal(3, results.Count(r => r.Status == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.Status != HttpStatusCode.OK), r => Assert.Equal("refund_exceeds_captured", r.Expect(422).Code));
        Assert.Equal(3, (await system.ProviderOperationsAsync(id, "REFUND")).Length);
        Assert.Equal(9_000, (await merchant.PaymentAsync(id)).GetProperty("payment").GetProperty("refunded_minor").GetInt64());
    }
}

/// <summary>Timeouts, lost replies, webhooks in every order. In each case: no invented result and no second operation.</summary>
public sealed class ProviderUncertaintyTests(PseSystem system) : IClassFixture<PseSystem>
{
    private readonly ApiUser merchant = system.Merchant;

    [Theory]
    [InlineData("capture:timeout,capture:no_webhook")]   // only the lookup can resolve it
    [InlineData("capture:lost,capture:no_webhook")]      // connection dropped after acceptance
    [InlineData("capture:pending")]                      // accepted, finished later
    [InlineData("capture:pending,capture:no_webhook")]
    [InlineData("capture:unavailable")]                  // 503 and nothing performed; sent again with the same ID
    public async Task An_unknown_capture_is_reported_as_pending_and_resolved_exactly_once(string scenario)
    {
        var id = await merchant.AuthorizedAsync(10_000, scenario);
        var first = (await merchant.Post($"/v1/payment-intents/{id}/capture", null, $"k-{scenario}")).Expect(202);
        Assert.Equal("CAPTURE_PENDING", first.Text("status"));
        Assert.Equal(0, first.Long("captured_minor"));
        // An impatient second click with a new key must not reach the provider.
        (await merchant.Post($"/v1/payment-intents/{id}/capture")).Expect(409);
        await system.WaitForStatusAsync(merchant, id, "CAPTURED");
        Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @id", new { id }));
        Assert.Equal("CAPTURED", (await merchant.Post($"/v1/payment-intents/{id}/capture", null, $"k-{scenario}")).Expect(200).Text("status"));
    }

    [Fact]
    public async Task A_webhook_that_beats_the_timeout_gives_the_caller_the_real_answer()
    {
        var id = await merchant.AuthorizedAsync(10_000, "capture:timeout");
        Assert.Equal("CAPTURED", (await merchant.Post($"/v1/payment-intents/{id}/capture")).Expect(200).Text("status"));
        Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @id", new { id }));
    }

    [Theory]
    [InlineData("authorize:timeout,authorize:no_webhook", "authorize", "AUTHORIZED")]
    [InlineData("void:timeout,void:no_webhook", "void", "VOIDED")]
    public async Task Authorize_and_void_recover_too(string scenario, string operation, string expected)
    {
        var id = operation == "authorize" ? await merchant.CreateAsync(scenario: scenario) : await merchant.AuthorizedAsync(scenario: scenario);
        (await merchant.Post($"/v1/payment-intents/{id}/{operation}")).Expect(202);
        await system.WaitForStatusAsync(merchant, id, expected);
        Assert.Single(await system.ProviderOperationsAsync(id, operation.ToUpperInvariant()));
    }

    [Fact]
    public async Task An_unresolved_refund_keeps_its_share_reserved()
    {
        var id = await merchant.CapturedAsync(10_000, "refund:timeout,refund:no_webhook");
        Assert.Equal("PENDING", (await merchant.Refund(id, 7_000, "r")).Expect(202).Text("status"));
        Assert.Equal("refund_exceeds_captured", (await merchant.Refund(id, 7_000)).Expect(422).Code);
        await PseSystem.WaitAsync("refund to finish", async () => (await merchant.PaymentAsync(id)).GetProperty("payment").GetProperty("refunded_minor").GetInt64() == 7_000);
        Assert.Single(await system.ProviderOperationsAsync(id, "REFUND"));
        Assert.Equal("SUCCEEDED", (await merchant.Refund(id, 7_000, "r")).Expect(200).Text("status"));
    }

    [Theory]
    [InlineData("capture:duplicate_webhook")]
    [InlineData("authorize:late_webhook")] // arrives long after the capture
    public async Task Duplicate_and_late_webhooks_change_nothing(string scenario)
    {
        var id = await merchant.CapturedAsync(10_000, scenario);
        var kind = scenario.Split(':')[0].ToUpperInvariant();
        await PseSystem.WaitAsync("the event to be processed", async () => await system.ScalarAsync(
            "select count(*) from pay.webhook_event w join pay.attempt a on a.external_id = w.payload ->> 'external_id' where a.intent_id = @id and a.operation = @kind and w.status in ('IGNORED', 'PROCESSED') and w.deliveries >= @Min",
            new { id, kind, Min = scenario.Contains("duplicate", StringComparison.Ordinal) ? 3 : 1 }) == 1, 25);
        Assert.Equal("CAPTURED", await merchant.StatusAsync(id));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @id", new { id }));
    }

    private async Task<object> EventForAsync(Guid id, string status, long? amount = null, string eventId = "evt-forged")
    {
        var operation = Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        string S(string p) => operation.GetProperty(p).GetString()!;
        return new { event_id = eventId, external_id = S("external_id"), kind = "CAPTURE", status, provider_ref = S("provider_ref"), amount_minor = amount ?? operation.GetProperty("amount_minor").GetInt64(), currency = "THB", processed_at = DateTime.UtcNow };
    }

    [Fact]
    public async Task A_signed_event_that_contradicts_the_record_changes_nothing_and_is_kept_for_people()
    {
        var id = await merchant.CapturedAsync(10_000);
        (await system.SendWebhookAsync(await EventForAsync(id, "DECLINED", eventId: "evt-contradiction"))).Expect(200);
        (await system.SendWebhookAsync(await EventForAsync(id, "SUCCEEDED", 99, "evt-wrong-amount"))).Expect(200);
        await PseSystem.WaitAsync("both events to be flagged", async () => await system.ScalarAsync("select count(*) from pay.webhook_event where event_id in ('evt-contradiction', 'evt-wrong-amount') and status = 'CONFLICT'") == 2);
        Assert.Equal("CAPTURED", await merchant.StatusAsync(id));
        Assert.Equal(2, await system.ScalarAsync("select count(*) from ops.audit where action = 'provider.outcome_conflict' and merchant_id = @MerchantId", new { system.MerchantId }));
    }

    [Fact]
    public async Task Payments_are_found_by_the_start_of_their_reference_and_only_ones_own()
    {
        foreach (var reference in new[] { "Find-Me 1", "find-me 2", "find-you", "FIND_ME 3", "\u0e02\u0e49\u0e32\u0e27 1" })
            (await merchant.Post("/v1/payment-intents", new { amount_minor = 100, currency = "THB", reference })).Expect(201);
        (await system.OtherMerchant.Post("/v1/payment-intents", new { amount_minor = 100, currency = "THB", reference = "find-me theirs" })).Expect(201);
        async Task<string[]> Find(ApiUser user, string path, string text) => [.. (await user.Get($"{path}?reference={Uri.EscapeDataString(text)}")).Expect(200).Json.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("reference").GetString()!)];
        for (var i = 0; i < 7; i++) // past the point where the statement is prepared with a general plan
            Assert.Equal(["find-me 2", "Find-Me 1"], await Find(merchant, "/v1/payment-intents", " FIND-me "));
        Assert.Equal(["find-me theirs", "find-me 2", "Find-Me 1"], await Find(system.Auditor, "/v1/admin/payment-intents", "find-me"));
        Assert.Equal(["\u0e02\u0e49\u0e32\u0e27 1"], await Find(merchant, "/v1/payment-intents", "\u0e02\u0e49\u0e32"));
        Assert.Empty(await Find(merchant, "/v1/payment-intents", "find%"));
        Assert.Empty(await Find(merchant, "/v1/payment-intents", "me"));
    }

    [Fact]
    public async Task A_running_system_survives_a_migration_that_adds_columns()
    {
        // Enough repetitions for the statements to be prepared on the pooled connections.
        for (var i = 0; i < 8; i++) (await merchant.Get($"/v1/payment-intents/{await merchant.CapturedAsync()}")).Expect(200);
        await system.Db.Owner.ExecuteAsync("alter table pay.payment_intent add column added_later text; alter table pay.attempt add column added_later text");
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => merchant.CapturedAsync()));
        Assert.All(await Task.WhenAll(ids.Select(merchant.StatusAsync)), status => Assert.Equal("CAPTURED", status));
        await system.Db.AssertInvariantsAsync();
    }

    [Fact]
    public async Task A_statement_the_database_refuses_is_reported_as_our_error_and_not_as_temporary()
    {
        await system.Db.Owner.ExecuteAsync("alter table pay.payment_intent add constraint broken_release check (reference <> 'boom') not valid");
        var refused = (await merchant.Post("/v1/payment-intents", new { amount_minor = 100, currency = "THB", reference = "boom" })).Expect(500);
        Assert.Equal("internal_error", refused.Code);
        Assert.DoesNotContain("broken_release", refused.Raw);
    }

    [Fact]
    public async Task A_repeated_and_a_contradicting_event_in_one_batch_are_told_apart()
    {
        var id = await merchant.CapturedAsync(10_000);
        var recorded = Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        // The provider reports on its own time, so its event may arrive after the capture has already been answered.
        var body = "";
        await PseSystem.WaitAsync("the provider's own event", async () => (body = await system.Db.App.SingleOrDefaultAsync<string>("select payload::text from pay.webhook_event where payload ->> 'external_id' = @Ref", new { Ref = recorded.GetProperty("external_id").GetString() })) is not null);
        // Written in one statement, so the worker finds all of them together.
        await system.Db.App.ExecuteAsync("""
            insert into pay.webhook_event (provider, event_id, payload_hash, payload, status)
            select 'mock', 'evt-mixed-' || n, sha256(n::text::bytea), @body::jsonb || case n when 2 then '{"status":"DECLINED"}'::jsonb when 3 then '{"amount_minor":1}'::jsonb else '{}'::jsonb end, 'RECEIVED'
            from generate_series(1, 4) n
            """, new { body });
        await PseSystem.WaitAsync("the batch", async () => await system.ScalarAsync("select count(*) from pay.webhook_event where event_id like 'evt-mixed-%' and status = 'RECEIVED'") == 0);
        Assert.Equal(["IGNORED", "CONFLICT", "CONFLICT", "IGNORED"], await system.Db.App.QueryAsync<string>("select status from pay.webhook_event where event_id like 'evt-mixed-%' order by event_id"));
        Assert.Equal("CAPTURED", await merchant.StatusAsync(id));
    }

    [Fact]
    public async Task Webhook_intake_checks_signature_age_and_reuse()
    {
        var id = await merchant.CapturedAsync();
        var e = await EventForAsync(id, "SUCCEEDED", eventId: "evt-intake");
        Assert.Equal("signature_invalid", (await system.SendWebhookAsync(e, secret: "another-secret-entirely")).Expect(401).Code);
        Assert.Equal("signature_invalid", (await system.SendWebhookAsync(e, signature: "")).Expect(401).Code);
        Assert.Equal("signature_expired", (await system.SendWebhookAsync(e, at: DateTimeOffset.UtcNow.AddMinutes(-6))).Expect(401).Code);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.webhook_event where event_id = 'evt-intake'"));
        Assert.False((await system.SendWebhookAsync(e)).Expect(200).Json.GetProperty("duplicate").GetBoolean());
        Assert.True((await system.SendWebhookAsync(e)).Expect(200).Json.GetProperty("duplicate").GetBoolean());
        Assert.Equal("event_id_reused", (await system.SendWebhookAsync(await EventForAsync(id, "SUCCEEDED", 5, "evt-intake"))).Expect(409).Code);
    }

    [Fact]
    public async Task An_event_for_an_unknown_operation_is_kept_and_retried()
    {
        (await system.SendWebhookAsync(new { event_id = "evt-early", external_id = "capture_nobody", kind = "CAPTURE", status = "SUCCEEDED", provider_ref = "prv_x", amount_minor = 1, currency = "THB" })).Expect(200);
        await PseSystem.WaitAsync("a retry", async () => await system.ScalarAsync("select tries from pay.webhook_event where event_id = 'evt-early'") >= 2);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from pay.webhook_event where event_id = 'evt-early' and status = 'RECEIVED'"));
    }
}
