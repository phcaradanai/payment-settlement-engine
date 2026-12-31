using Npgsql;
using Pse.Shared;
using Pse.Tests.TestKit;

namespace Pse.Tests.Fault;

public abstract class FaultTest : IAsyncLifetime
{
    protected readonly ProcessSystem system = new();
    public Task InitializeAsync() => system.InitializeAsync();
    public Task DisposeAsync() => system.DisposeAsync(); // re-checks every invariant

    protected Task<long> JournalsAsync(Guid payment) => system.ScalarAsync("select count(*) from ledger.journal where payment_intent_id = @payment", new { payment });

    /// <summary>The caller's view of a server that dies: the connection breaks and nobody answers.</summary>
    protected static async Task CallAndLoseTheReplyAsync(Task<ApiResult> call) => await Assert.ThrowsAnyAsync<HttpRequestException>(() => call);
}

public sealed class ApiCrashTests : FaultTest
{
    /// <summary>
    /// The API is killed at each point of a capture. Recovery is the worker's job alone: the API stays down until the
    /// payment is resolved. Then the merchant repeats its request with the same key.
    /// </summary>
    [Theory]
    [InlineData(CrashPoints.AfterAttemptCommit, 0)]  // written down, provider never called
    [InlineData(CrashPoints.AfterProviderAccept, 1)] // provider charged, we have not recorded it
    [InlineData(CrashPoints.AfterJournalCommit, 1)]  // everything committed, reply lost
    public async Task Killing_the_api_during_a_capture_ends_in_exactly_one_capture(string point, int performedBeforeRecovery)
    {
        var id = await system.Merchant.AuthorizedAsync(10_000, "capture:no_webhook");
        system.Kill("Worker");
        system.Kill("Api");
        await system.StartApiAsync(point);
        await CallAndLoseTheReplyAsync(system.Merchant.Post($"/v1/payment-intents/{id}/capture", null, "the-key"));
        await system.WaitForCrashAsync("Api");

        Assert.Equal(performedBeforeRecovery, (await system.ProviderOperationsAsync(id, "CAPTURE")).Length);
        var committed = point == CrashPoints.AfterJournalCommit;
        Assert.Equal(committed ? 1 : 0, await JournalsAsync(id));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from pay.attempt where intent_id = @id and operation = 'CAPTURE' and status = @Status", new { id, Status = committed ? "SUCCEEDED" : "PENDING" }));

        await system.StartWorkerAsync();
        await PseSystem.WaitAsync("recovery", async () => await system.ScalarAsync("select count(*) from pay.payment_intent where id = @id and status = 'CAPTURED'", new { id }) == 1);
        await system.StartApiAsync();
        var retry = (await system.Merchant.Post($"/v1/payment-intents/{id}/capture", null, "the-key")).Expect(200);
        Assert.Equal(("CAPTURED", 10_000), (retry.Text("status"), retry.Long("captured_minor")));
        Assert.True(retry.Headers.Contains("Idempotent-Replayed"));
        Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        Assert.Equal(1, await JournalsAsync(id));
    }

    [Fact]
    public async Task Killing_the_api_during_a_refund_ends_in_exactly_one_refund()
    {
        var id = await system.Merchant.CapturedAsync(10_000, "refund:no_webhook");
        system.Kill("Api");
        await system.StartApiAsync(CrashPoints.AfterProviderAccept);
        await CallAndLoseTheReplyAsync(system.Merchant.Refund(id, 6_000, "refund-key"));
        await system.WaitForCrashAsync("Api");
        await system.StartApiAsync();
        await PseSystem.WaitAsync("the refund", async () => (await system.Merchant.PaymentAsync(id)).GetProperty("payment").GetProperty("refunded_minor").GetInt64() == 6_000);
        Assert.Equal("SUCCEEDED", (await system.Merchant.Refund(id, 6_000, "refund-key")).Expect(200).Text("status"));
        Assert.Single(await system.ProviderOperationsAsync(id, "REFUND"));
        Assert.Equal(2, await JournalsAsync(id));
    }
}

public sealed class WorkerCrashTests : FaultTest
{
    [Theory]
    [InlineData(CrashPoints.AfterAttemptCommit)]
    [InlineData(CrashPoints.AfterPayoutAccept)]
    [InlineData(CrashPoints.AfterJournalCommit)]
    public async Task Killing_the_worker_during_a_payout_ends_in_exactly_one_payout(string point)
    {
        await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        system.Kill("Worker");
        var batch = await system.SettleAsync(system.MerchantId, "payout:no_webhook");
        await system.StartWorkerAsync(point);
        await system.WaitForCrashAsync("Worker");
        if (point != CrashPoints.AfterJournalCommit) Assert.Equal(9_700, await system.PayableAsync(system.MerchantId)); // nothing booked on a guess
        await system.StartWorkerAsync();
        await system.WaitForBatchAsync(batch.Id, "PAID");
        Assert.Single(await system.ProviderOperationsAsync(batch.Id, "PAYOUT"));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where settlement_batch_id = @Id", new { batch.Id }));
        Assert.Equal(0, await system.PayableAsync(system.MerchantId));
    }

    [Fact]
    public async Task An_event_published_right_before_a_crash_is_published_again_and_notified_once()
    {
        system.Kill("Worker");
        var (id, user) = await system.NewMerchantAsync("crash", 300, "/sink/crash");
        (await user.Post($"/v1/payment-intents/{await user.CreateAsync()}/authorize")).Expect(200);
        await system.StartWorkerAsync(CrashPoints.AfterOutboxPublish);
        await system.WaitForCrashAsync("Worker");
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.outbox where merchant_id = @id and published_at is null", new { id }));
        // The dead worker still holds a 30 s lease on the event, and on the notification if its sender had already picked that up. Expire both instead of waiting.
        await system.Db.Owner.ExecuteAsync("update ops.outbox set locked_until = now() where published_at is null");
        await system.Db.Owner.ExecuteAsync("update ops.notification_delivery set next_try_at = now() where status = 'PENDING'");
        await system.StartWorkerAsync();
        await PseSystem.WaitAsync("the event to be published again", async () => await system.ScalarAsync("select count(*) from ops.outbox where merchant_id = @id and published_at is not null and tries >= 2", new { id }) == 1);
        await PseSystem.WaitAsync("the notification", async () => (await system.SinkAsync("crash")).Length > 0);
        await Task.Delay(300);
        // One notification exists. A sender killed between sending and recording may send that same one again, which is why it carries an ID.
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.notification_delivery where merchant_id = @id", new { id }));
        Assert.Single((await system.SinkAsync("crash")).Select(r => r.GetProperty("delivery_id").GetString()).Distinct());
    }

    [Fact]
    public async Task Two_workers_and_an_unknown_payout_still_pay_once()
    {
        await system.Merchant.CapturedAsync(10_000);
        await system.ReconcileAsync();
        await using var second = Pse.Worker.WorkerApp.Build([], b => { foreach (var (k, v) in system.Settings("http://127.0.0.1:0")) b.Configuration[k] = v; b.WebHost.UseSetting("urls", "http://127.0.0.1:0"); });
        await second.StartAsync();
        var batch = await system.SettleAsync(system.MerchantId, "payout:timeout,payout:no_webhook");
        await system.WaitForBatchAsync(batch.Id, "PAID");
        await second.StopAsync();
        Assert.Single(await system.ProviderOperationsAsync(batch.Id, "PAYOUT"));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ledger.journal where settlement_batch_id = @Id", new { batch.Id }));
    }
}

public sealed class DatabaseOutageTests : FaultTest
{
    /// <summary>
    /// The database disappears after the provider accepted the capture and comes back later: the result cannot be
    /// stored when it arrives, and must not be lost or invented either.
    /// </summary>
    [Fact]
    public async Task Losing_the_database_after_the_provider_accepted_is_recovered()
    {
        var id = await system.Merchant.AuthorizedAsync(10_000, "capture:timeout,capture:no_webhook");
        var call = system.Merchant.Post($"/v1/payment-intents/{id}/capture", null, "db-key");
        await PseSystem.WaitAsync("the provider to accept", async () => (await system.ProviderOperationsAsync(id, "CAPTURE")).Length == 1);
        await using (var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(system.Db.OwnerConnection) { Database = "postgres", Pooling = false }.ConnectionString))
        {
            await admin.OpenAsync();
            async Task RunAsync(string sql) { await using var command = new NpgsqlCommand(sql, admin); await command.ExecuteNonQueryAsync(); }
            await RunAsync($"alter database {system.Db.Name} allow_connections false");
            await RunAsync($"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{system.Db.Name}'");
            var reply = await call;
            Assert.Equal((503, "temporarily_unavailable"), ((int)reply.Status, reply.Code));
            await RunAsync($"alter database {system.Db.Name} allow_connections true");
        }
        // Pools, ours and the API's, still hold connections that were cut. The first use of each fails; a client retries with its key.
        await PseSystem.WaitAsync("the capture to be resolved", async () =>
        {
            try { return await system.ScalarAsync("select count(*) from pay.payment_intent where id = @id and status = 'CAPTURED'", new { id }) == 1; }
            catch (NpgsqlException) { return false; }
        });
        await PseSystem.WaitAsync("the retry to be answered", async () =>
        {
            var retry = await system.Merchant.Post($"/v1/payment-intents/{id}/capture", null, "db-key");
            if ((int)retry.Status == 503) return false;
            Assert.Equal("CAPTURED", retry.Expect(200).Text("status"));
            return true;
        });
        Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        Assert.Equal(1, await JournalsAsync(id));
    }
}
