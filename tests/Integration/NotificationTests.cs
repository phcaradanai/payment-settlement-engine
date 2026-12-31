using System.Text;
using Pse.Shared;
using Pse.Tests.TestKit;
using Pse.Worker;

namespace Pse.Tests.Integration;

public sealed class NotificationTests(PseSystem system) : IClassFixture<PseSystem>
{
    [Fact]
    public async Task A_merchant_receives_signed_events_it_can_verify()
    {
        var (id, user) = await system.NewMerchantAsync("listener", 300, "/sink/listener");
        await user.CapturedAsync();
        await PseSystem.WaitAsync("two notifications", async () => (await system.SinkAsync("listener")).Length >= 2);
        var secret = (await user.Get("/v1/merchant/webhook")).Expect(200).Text("secret");
        var received = await system.SinkAsync("listener");
        Assert.Equal(["payment.authorized", "payment.captured"], received.Select(r => r.GetProperty("event_type").GetString()).Order());
        Assert.All(received, r => Assert.Equal(SignatureResult.Valid, Signatures.Verify(Encoding.UTF8.GetBytes(r.GetProperty("body").GetString()!), r.GetProperty("signature").GetString(), [secret], DateTimeOffset.UtcNow)));
        Assert.Equal(2, await system.ScalarAsync("select count(*) from ops.notification_delivery where merchant_id = @id and status = 'DELIVERED'", new { id }));
    }

    [Fact]
    public async Task A_failing_receiver_ends_in_the_dead_letter_list_and_can_be_replayed()
    {
        var (id, user) = await system.NewMerchantAsync("broken", 300, "/sink/broken?fail=1");
        (await user.Post($"/v1/payment-intents/{await user.CreateAsync()}/authorize")).Expect(200);
        await PseSystem.WaitAsync("the delivery to give up", async () => await system.ScalarAsync("select count(*) from ops.notification_delivery where merchant_id = @id and status = 'DEAD' and tries = 3 and last_status = 500", new { id }) == 1);
        Assert.Equal(3, (await system.SinkAsync("broken")).Length);
        await user.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = system.ProviderUrl + "/sink/fixed" });
        var delivery = (await system.Operator.Get("/v1/admin/ops/deliveries?status=DEAD")).Expect(200).Json.EnumerateArray().Single(d => d.GetProperty("merchant_id").GetGuid() == id).GetProperty("id").GetGuid();
        (await system.Operator.Post($"/v1/admin/ops/deliveries/{delivery}/replay")).Expect(202);
        await PseSystem.WaitAsync("the replay", async () => (await system.SinkAsync("fixed")).Length == 1);
        Assert.Equal(delivery.ToString(), (await system.SinkAsync("fixed"))[0].GetProperty("delivery_id").GetString());

        // The same for all of them at once, by an operator only.
        (await user.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = system.ProviderUrl + "/sink/broken2?fail=1" })).Expect(204);
        await user.CapturedAsync();
        await user.CreateAsync();
        await PseSystem.WaitAsync("two more to give up", async () => await system.ScalarAsync("select count(*) from ops.notification_delivery where merchant_id = @id and status = 'DEAD'", new { id }) == 2);
        (await user.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = system.ProviderUrl + "/sink/fixed" })).Expect(204);
        (await system.Auditor.Post("/v1/admin/ops/deliveries/replay")).Expect(403);
        Assert.Equal(2, (await system.Operator.Post("/v1/admin/ops/deliveries/replay")).Expect(200).Long("queued"));
        await PseSystem.WaitAsync("both replays", async () => (await system.SinkAsync("fixed")).Length == 3);
        Assert.Equal(0, (await system.Operator.Post("/v1/admin/ops/deliveries/replay")).Expect(200).Long("queued"));
    }

    [Fact]
    public async Task An_event_seen_many_times_makes_one_notification()
    {
        var (id, _) = await system.NewMerchantAsync("dedupe", 300, "/sink/dedupe");
        var e = new OutboxEvent { EventId = Guid.CreateVersion7(), EventType = "payment.captured", MerchantId = id, AggregateId = Guid.CreateVersion7(), Payload = "{}" };
        var fanout = new NotificationFanout(system.Db.App);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fanout.HandleAsync([e, e])));
        await PseSystem.WaitAsync("delivery", async () => (await system.SinkAsync("dedupe")).Length > 0);
        await Task.Delay(300);
        Assert.Single(await system.SinkAsync("dedupe"));
    }

    [Fact]
    public async Task Old_finished_rows_expire_and_everything_a_person_may_need_stays()
    {
        var (merchant, user) = await system.NewMerchantAsync("retention", 300, "/sink/retention");
        var paid = await user.CapturedAsync();
        await PseSystem.WaitAsync("quiet", async () => await system.ScalarAsync("select (select count(*) from ops.outbox where published_at is null) + (select count(*) from ops.notification_delivery where status = 'PENDING') + (select count(*) from pay.webhook_event where status = 'RECEIVED')") == 0);
        await system.Db.Owner.ExecuteAsync("""
            insert into ops.outbox (event_id, event_type, merchant_id, aggregate_id, payload, created_at, published_at, locked_until)
            select gen_random_uuid(), 'test.' || kind, @merchant, gen_random_uuid(), '{}', now() - age, case when kind <> 'stuck' then now() - age end, 'infinity'
            from (values ('old', interval '31 days'), ('stuck', '31 days'), ('recent', '29 days')) as x(kind, age);
            insert into ops.inbox (consumer, event_id, received_at) values ('test-old', gen_random_uuid(), now() - interval '31 days'), ('test-recent', gen_random_uuid(), now() - interval '29 days');
            insert into ops.notification_delivery (id, event_id, merchant_id, event_type, payload, status, created_at)
            select gen_random_uuid(), gen_random_uuid(), @merchant, 'test.' || status || days, '{}', status, now() - make_interval(days => days)
            from (values ('DELIVERED', 31), ('DELIVERED', 29), ('DEAD', 31)) as x(status, days);
            insert into pay.webhook_event (provider, event_id, payload_hash, payload, status, received_at)
            select 'mock', 'test-' || status || days, '\x00', '{}', status, now() - make_interval(days => days)
            from (values ('PROCESSED', 31), ('IGNORED', 31), ('PROCESSED', 29), ('CONFLICT', 31), ('UNMATCHED', 31)) as x(status, days);
            """, new { merchant });

        Assert.Equal(5, await new Retention(system.Db.App, new WorkerOptions()).PurgeAsync(default));

        Assert.Equal(["test.recent", "test.stuck"], await system.Db.App.QueryAsync<string>("select event_type from ops.outbox where event_type like 'test.%' order by 1"));
        Assert.Equal(["test-recent"], await system.Db.App.QueryAsync<string>("select consumer from ops.inbox where consumer like 'test-%'"));
        Assert.Equal(["test.DEAD31", "test.DELIVERED29"], await system.Db.App.QueryAsync<string>("select event_type from ops.notification_delivery where event_type like 'test.%' order by 1"));
        Assert.Equal(["test-CONFLICT31", "test-PROCESSED29", "test-UNMATCHED31"], await system.Db.App.QueryAsync<string>("select event_id from pay.webhook_event where event_id like 'test-%' order by 1"));
        Assert.Equal("CAPTURED", await user.StatusAsync(paid));
        await system.Db.AssertInvariantsAsync();
        // What must never expire cannot be deleted by the application at all.
        foreach (var table in new[] { "ledger.journal", "ledger.posting", "pay.payment_intent", "pay.attempt", "pay.refund", "settle.batch", "recon.statement_line", "recon.reconciliation_case", "ops.audit" })
            Assert.Equal("42501", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => system.Db.App.ExecuteAsync($"delete from {table} where false"))).SqlState);
    }

    [Fact]
    public async Task Overlapping_batches_notify_once_per_event_and_skip_merchants_without_an_address()
    {
        var (listening, _) = await system.NewMerchantAsync("batched", 300, "/sink/batched");
        var (silent, _) = await system.NewMerchantAsync("silent", 300);
        var events = Enumerable.Range(0, 60).Select(i => new OutboxEvent { EventId = Guid.CreateVersion7(), EventType = "payment.captured", MerchantId = i % 3 == 0 ? silent : listening, AggregateId = Guid.CreateVersion7(), Payload = $$"""{"n":{{i}}}""" }).ToArray();
        var fanout = new NotificationFanout(system.Db.App);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => fanout.HandleAsync(events.Skip(i * 3).Take(30).OrderBy(_ => Random.Shared.Next()))));
        Assert.Equal(60, await system.ScalarAsync("select count(*) from ops.inbox where event_id = any(@Ids)", new { Ids = events.Select(e => e.EventId).ToArray() }));
        await PseSystem.WaitAsync("all deliveries", async () => (await system.SinkAsync("batched")).Length >= 40);
        await Task.Delay(300);
        Assert.Equal(40, (await system.SinkAsync("batched")).Select(r => r.GetProperty("event_id").GetString()).Distinct().Count());
        Assert.Equal(40, (await system.SinkAsync("batched")).Length);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from ops.notification_delivery where merchant_id = @silent", new { silent }));
    }
}
