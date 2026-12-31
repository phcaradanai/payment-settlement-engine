using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging.Abstractions;
using Pse.Payments;
using Pse.Shared;
using Pse.Tests.TestKit;
using Pse.Worker;

namespace Pse.Tests.Integration;

/// <summary>Work that is taken in batches. One item that fails must not take the others with it.</summary>
public sealed class BacklogTests : IAsyncLifetime
{
    private sealed class NoWorker : PseSystem { protected override bool RunWorker => false; }
    private readonly PseSystem system = new NoWorker();
    public Task InitializeAsync() => system.InitializeAsync();
    public Task DisposeAsync() => system.DisposeAsync();

    private const int Blocked = 9, Healthy = 5; // one more than the eight that run at the same time

    /// <summary>Captures that the provider accepted and we could not record. For one merchant they cannot be booked, and those are first in line.</summary>
    [Theory]
    [InlineData("recovery")]
    [InlineData("webhooks")]
    public async Task Captures_that_cannot_be_booked_do_not_hold_back_the_others(string route)
    {
        var scenario = "capture:timeout" + (route == "recovery" ? ",capture:no_webhook" : "");
        T Get<T>() => (T)system.Api.Services.GetService(typeof(T))!;
        Task<Guid[]> AuthorizedAsync(ApiUser user, int count) => Task.WhenAll(Enumerable.Range(0, count).Select(_ => user.AuthorizedAsync(10_000, scenario)));
        async Task CaptureAsync(ApiUser user, Guid[] ids) { foreach (var r in await Task.WhenAll(ids.Select(id => user.Post($"/v1/payment-intents/{id}/capture")))) r.Expect(202); }
        var authorized = Task.WhenAll(AuthorizedAsync(system.Merchant, Blocked), AuthorizedAsync(system.OtherMerchant, Healthy));
        // No worker runs here, so on a busy machine somebody has to look up the authorizations that took too long.
        while (!authorized.IsCompleted) { await Get<AttemptEngine>().RecoverAsync(50, default); await Task.Delay(50); }
        var (blocked, healthy) = ((await authorized)[0], (await authorized)[1]);
        await Task.WhenAll(CaptureAsync(system.Merchant, blocked), CaptureAsync(system.OtherMerchant, healthy));
        if (route == "webhooks")
            await PseSystem.WaitAsync("the capture webhooks", async () => await system.ScalarAsync("select count(*) from pay.webhook_event where payload ->> 'kind' = 'CAPTURE'") == Blocked + Healthy);

        async Task RunAsync()
        {
            await system.Db.Owner.ExecuteAsync("update pay.attempt set next_check_at = now() - case when merchant_id = @MerchantId then interval '2 hours' else interval '1 hour' end where status in ('PENDING', 'UNKNOWN')", new { system.MerchantId });
            await system.Db.Owner.ExecuteAsync("""
                update pay.webhook_event e set next_try_at = now() - case when a.merchant_id = @MerchantId then interval '2 hours' else interval '1 hour' end
                from pay.attempt a where a.external_id = e.payload ->> 'external_id' and e.status = 'RECEIVED'
                """, new { system.MerchantId });
            if (route == "recovery") await Get<AttemptEngine>().RecoverAsync(50, default);
            else await Get<WebhookInbox>().ProcessAsync(100, default);
        }

        await system.Db.Owner.ExecuteAsync("update ledger.account set active = false where merchant_id = @MerchantId", new { system.MerchantId });
        await RunAsync();
        foreach (var id in healthy) Assert.Equal("CAPTURED", await system.OtherMerchant.StatusAsync(id));
        foreach (var id in blocked) Assert.Equal("CAPTURE_PENDING", await system.Merchant.StatusAsync(id));

        await system.Db.Owner.ExecuteAsync("update ledger.account set active = true where merchant_id = @MerchantId", new { system.MerchantId });
        await RunAsync();
        foreach (var id in blocked) Assert.Equal("CAPTURED", await system.Merchant.StatusAsync(id));
    }

    /// <summary>A capture can stay unknown for longer than keys are kept. Its key has to outlive the answer, not the question.</summary>
    [Fact]
    public async Task A_key_expires_by_the_time_its_request_finished()
    {
        var id = await system.Merchant.AuthorizedAsync();
        (await system.Merchant.Post($"/v1/payment-intents/{id}/capture", null, "slow")).Expect(200);
        var other = await system.Merchant.AuthorizedAsync();
        (await system.Merchant.Post($"/v1/payment-intents/{other}/capture", null, "old")).Expect(200);
        await system.Db.Owner.ExecuteAsync("update pay.idempotency set created_at = now() - interval '100 hours', completed_at = case when key = 'old' then now() - interval '73 hours' else completed_at end where key in ('slow', 'old')");
        await new Retention(system.Db.App, new WorkerOptions()).PurgeAsync(default);
        Assert.True((await system.Merchant.Post($"/v1/payment-intents/{id}/capture", null, "slow")).Expect(200).Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.idempotency where key = 'old'"));
    }
}

/// <summary>On a real broker. The one that librdkafka simulates never hands the topic to a second consumer of a group.</summary>
public sealed class KafkaConsumerTests : IAsyncLifetime
{
    private static readonly string Broker = Environment.GetEnvironmentVariable("PSE_TEST_KAFKA") ?? "localhost:9092", Topic = $"events-{Guid.NewGuid():N}";
    private TestDatabase db = null!;
    public async Task InitializeAsync() => db = await TestDatabase.CreateAsync();
    public async Task DisposeAsync() => await db.DisposeAsync();

    /// <summary>In a company somebody else looks after the brokers. Our user may write to its topic and nothing more.</summary>
    [Fact]
    public async Task A_user_that_may_not_create_topics_publishes_to_one_that_exists()
    {
        var topic = $"given-{Guid.NewGuid():N}";
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Broker }).Build();
        // A right that somebody has been given is taken from everybody else. Here that is the right to create, and the test keeps what the broker itself needs.
        var cluster = new ResourcePattern { Type = ResourceType.Broker, Name = "kafka-cluster", ResourcePatternType = ResourcePatternType.Literal };
        AclBinding Allow(ResourcePattern what, string who, AclOperation operation) => new() { Pattern = what, Entry = new AccessControlEntry { Principal = who, Host = "*", Operation = operation, PermissionType = AclPermissionType.Allow } };
        var given = new ResourcePattern { Type = ResourceType.Topic, Name = topic, ResourcePatternType = ResourcePatternType.Literal };
        List<AclBinding> rights =
        [
            .. new[] { AclOperation.ClusterAction, AclOperation.Alter, AclOperation.Describe, AclOperation.AlterConfigs, AclOperation.DescribeConfigs }.Select(o => Allow(cluster, "User:ANONYMOUS", o)),
            Allow(given, "User:ANONYMOUS", AclOperation.Write), Allow(given, "User:ANONYMOUS", AclOperation.Describe), Allow(cluster, "User:somebody-else", AclOperation.Create),
        ];
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);
        await admin.CreateAclsAsync(rights);
        try
        {
            var refused = await Assert.ThrowsAsync<CreateTopicsException>(() => admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]));
            Assert.Equal(ErrorCode.TopicAuthorizationFailed, Assert.Single(refused.Results).Error.Code);

            var e = new OutboxEvent { EventId = Guid.CreateVersion7(), EventType = "payment.captured", MerchantId = Guid.CreateVersion7(), AggregateId = Guid.CreateVersion7(), Payload = "{}" };
            using var bus = new KafkaBus(new WorkerOptions { Brokers = Broker, Topic = topic }, NullLogger<KafkaBus>.Instance);
            Assert.Equal([e.EventId], await bus.PublishAsync([e], default));
        }
        finally { await admin.DeleteAclsAsync(rights.Select(r => new AclBindingFilter { PatternFilter = r.Pattern.ToFilter(), EntryFilter = r.Entry.ToFilter() })); }
    }

    [Fact]
    public async Task Events_that_could_not_be_stored_are_read_again_and_none_is_skipped()
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = Broker }).Build();
        var merchant = Guid.CreateVersion7();
        await db.Owner.ExecuteAsync("insert into pay.merchant (id, name, fee_bps, webhook_url) values (@merchant, 'test', 300, 'http://localhost:1/')", new { merchant });
        async Task SendAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var e = new OutboxEvent { EventId = Guid.CreateVersion7(), EventType = "payment.captured", MerchantId = merchant, AggregateId = Guid.CreateVersion7(), Payload = "{}" };
                await producer.ProduceAsync(Topic, new Message<string, string> { Key = e.AggregateId.ToString(), Value = Json.Write(e), Headers = new Headers() });
            }
        }
        Task<long> StoredAsync() => db.App.SingleOrDefaultAsync<long>("select count(*) from ops.notification_delivery");

        await SendAsync(5);
        var consumer = new KafkaConsumer(new WorkerOptions { Brokers = Broker, Topic = Topic }, new NotificationFanout(db.App), NullLogger<KafkaConsumer>.Instance);
        await consumer.StartAsync(default);
        try
        {
            await PseSystem.WaitAsync("the first events", async () => await StoredAsync() == 5, 30);
            await db.Owner.ExecuteAsync("alter table ops.inbox rename to inbox_is_gone");
            await SendAsync(5);
            await Task.Delay(1500); // read, and refused by the database at least once
            await db.Owner.ExecuteAsync("alter table ops.inbox_is_gone rename to inbox");
            await SendAsync(5);
            await PseSystem.WaitAsync("the events that failed and the ones after them", async () => await StoredAsync() == 15, 30);
        }
        finally { await consumer.StopAsync(default); }
    }
}
