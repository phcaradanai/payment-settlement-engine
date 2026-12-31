using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Dapper;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Worker;

public sealed class OutboxEvent
{
    public Guid EventId { get; init; }
    public string EventType { get; init; } = "";
    public Guid MerchantId { get; init; }
    public Guid AggregateId { get; init; }
    public string Payload { get; init; } = "";
    public string? TraceParent { get; init; }
    public DateTime CreatedAt { get; init; }
}

public interface IEventBus
{
    /// <returns>The IDs that are safely handed over. The others stay in the outbox.</returns>
    Task<Guid[]> PublishAsync(IReadOnlyList<OutboxEvent> events, CancellationToken ct);
}

/// <summary>At-least-once: an event may be published twice after a crash, never lost. Consumers deduplicate by event ID.</summary>
public sealed class OutboxRelay(Db db, IEventBus bus)
{
    public async Task<int> RelayAsync(int limit, CancellationToken ct)
    {
        // A lease instead of an open transaction, so a slow broker never holds database locks.
        var events = await db.QueryAsync<OutboxEvent>("""
            update ops.outbox set locked_until = clock_timestamp() + interval '30 seconds', tries = tries + 1
            where id in (select id from ops.outbox where published_at is null and (locked_until is null or locked_until < clock_timestamp())
                         order by id limit @limit for update skip locked)
            returning event_id, event_type, merchant_id, aggregate_id, payload::text, trace_parent, created_at
            """, new { limit }, ct);
        if (events.Count == 0) return 0;
        Guid[] sent = [];
        try { sent = await bus.PublishAsync(events, ct); }
        finally
        {
            if (sent.Length > 0) CrashPoints.Hit(CrashPoints.AfterOutboxPublish);
            await db.ExecuteAsync("""
                update ops.outbox set published_at = case when event_id = any(@sent) then clock_timestamp() end,
                       locked_until = case when event_id = any(@sent) then null else clock_timestamp() + make_interval(secs => least(10, tries)) end
                where event_id = any(@All)
                """, new { sent, All = events.Select(e => e.EventId).ToArray() }, CancellationToken.None);
        }
        return sent.Length;
    }
}

/// <summary>Turns each event into at most one merchant notification, however often the event arrives.</summary>
public sealed class NotificationFanout(Db db)
{
    public Task HandleAsync(IEnumerable<OutboxEvent> events)
    {
        // Sorted, so two consumers with overlapping batches take their locks in the same order.
        var batch = events.DistinctBy(e => e.EventId).OrderBy(e => e.EventId).ToList();
        return db.InTransactionAsync(c => c.ExecuteAsync("""
            with fresh as (insert into ops.inbox (consumer, event_id) select 'notifications', unnest(@EventIds) on conflict do nothing returning event_id)
            insert into ops.notification_delivery (id, event_id, merchant_id, event_type, payload, status)
            select e.id, e.event_id, m.id, e.event_type, e.payload::jsonb, 'PENDING'
            from unnest(@Ids, @EventIds, @Merchants, @Types, @Payloads) as e(id, event_id, merchant_id, event_type, payload)
            join fresh f on f.event_id = e.event_id join pay.merchant m on m.id = e.merchant_id where m.webhook_url is not null
            """, new
        {
            Ids = batch.Select(_ => Guid.CreateVersion7()).ToArray(), EventIds = batch.Select(e => e.EventId).ToArray(), Merchants = batch.Select(e => e.MerchantId).ToArray(),
            Types = batch.Select(e => e.EventType).ToArray(), Payloads = batch.Select(e => e.Payload).ToArray(),
        }));
    }
}

public sealed class InProcessBus(NotificationFanout fanout) : IEventBus
{
    public async Task<Guid[]> PublishAsync(IReadOnlyList<OutboxEvent> events, CancellationToken ct)
    {
        await fanout.HandleAsync(events);
        return [.. events.Select(e => e.EventId)];
    }
}

public sealed class KafkaBus : IEventBus, IDisposable
{
    private readonly IProducer<string, string> producer;
    private readonly WorkerOptions options;
    private bool topicReady;

    public KafkaBus(WorkerOptions options, ILogger<KafkaBus> log)
    {
        this.options = options;
        producer = new ProducerBuilder<string, string>(new ProducerConfig(new Dictionary<string, string>(options.Kafka))
        {
            BootstrapServers = options.Brokers, Acks = Acks.All, EnableIdempotence = true, LingerMs = 5, MessageTimeoutMs = 8000, SocketConnectionSetupTimeoutMs = 5000,
        }).SetLogHandler((_, m) => log.LogDebug("kafka: {Message}", m.Message)).SetErrorHandler((_, e) => log.LogWarning("Kafka producer: {Reason}", e.Reason)).Build();
    }

    public async Task<Guid[]> PublishAsync(IReadOnlyList<OutboxEvent> events, CancellationToken ct)
    {
        await EnsureTopicAsync(options);
        var results = await Task.WhenAll(events.Select(async e =>
        {
            try
            {
                var headers = new Headers { { "event-type", Encoding.UTF8.GetBytes(e.EventType) } };
                if (e.TraceParent is not null) headers.Add("traceparent", Encoding.UTF8.GetBytes(e.TraceParent));
                // Keyed by payment, so one payment's events stay in one partition.
                await producer.ProduceAsync(options.Topic, new Message<string, string> { Key = e.AggregateId.ToString(), Value = Json.Write(e), Headers = headers }, ct);
                return e.EventId;
            }
            catch (ProduceException<string, string>) { return (Guid?)null; }
        }));
        return [.. results.OfType<Guid>()];
    }

    private async Task EnsureTopicAsync(WorkerOptions o)
    {
        if (topicReady) return;
        using var admin = new AdminClientBuilder(new AdminClientConfig(new Dictionary<string, string>(o.Kafka)) { BootstrapServers = o.Brokers, SocketConnectionSetupTimeoutMs = 5000 }).SetLogHandler((_, _) => { }).SetErrorHandler((_, _) => { }).Build();
        try { await admin.CreateTopicsAsync([new TopicSpecification { Name = o.Topic, NumPartitions = 6, ReplicationFactor = o.TopicReplicas, Configs = o.TopicReplicas >= 3 ? new() { ["min.insync.replicas"] = "2" } : null }], new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(5) }); }
        catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code == ErrorCode.TopicAlreadyExists)) { }
        // Somebody else looks after the topics here. If this one is missing, publishing fails and the events wait.
        catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code is ErrorCode.TopicAuthorizationFailed or ErrorCode.ClusterAuthorizationFailed)) { }
        topicReady = true;
    }

    public void Dispose() => producer.Dispose();
}

public sealed class KafkaConsumer(WorkerOptions options, NotificationFanout fanout, ILogger<KafkaConsumer> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stop) => Task.Factory.StartNew(() => Consume(stop), stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Consume(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { ConsumeUntilFailure(stop); }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                // Nothing was committed, and a new consumer starts at the committed offset. The old one would go on after the
                // events it could not handle, and its next commit would skip them for good.
                log.LogError(e, "Events could not be handled; they will be read again");
                stop.WaitHandle.WaitOne(1000);
            }
        }
    }

    private void ConsumeUntilFailure(CancellationToken stop)
    {
        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig(new Dictionary<string, string>(options.Kafka))
        {
            BootstrapServers = options.Brokers, GroupId = "merchant-notifications", AutoOffsetReset = AutoOffsetReset.Earliest, EnableAutoCommit = false,
            TopicMetadataRefreshIntervalMs = 5000, AllowAutoCreateTopics = false,
        }).SetLogHandler((_, _) => { }).SetErrorHandler((_, e) => log.LogDebug("Kafka consumer: {Reason}", e.Reason)).Build();
        consumer.Subscribe(options.Topic);
        try
        {
            while (true)
            {
                List<ConsumeResult<string, string>> batch;
                try { batch = TakeBatch(consumer, stop); }
                catch (ConsumeException e) { log.LogDebug("Kafka consume: {Reason}", e.Error.Reason); stop.WaitHandle.WaitOne(500); stop.ThrowIfCancellationRequested(); continue; }
                using var activity = Telemetry.Source.StartActivity(ActivityKind.Consumer, links: batch.Select(TraceOf).OfType<ActivityLink>(), name: "event.consume");
                fanout.HandleAsync(batch.Select(m => Json.Read<OutboxEvent>(m.Message.Value))).GetAwaiter().GetResult();
                // After the database commit: a crash in between only causes duplicates.
                consumer.Commit(batch.GroupBy(m => m.TopicPartition).Select(g => new TopicPartitionOffset(g.Key, g.Max(m => m.Offset.Value) + 1)));
            }
        }
        finally { consumer.Close(); } // Leaves the group at once, so the next consumer does not wait for this one to time out.
    }

    /// <summary>Waits for one message and takes whatever else has already arrived, so a busy moment costs one transaction and not hundreds.</summary>
    private static List<ConsumeResult<string, string>> TakeBatch(IConsumer<string, string> consumer, CancellationToken stop)
    {
        List<ConsumeResult<string, string>> batch = [consumer.Consume(stop)];
        try { while (batch.Count < 200 && consumer.Consume(TimeSpan.Zero) is { } next) batch.Add(next); }
        catch (ConsumeException) { /* Handle what is in hand first. Dropping it here would skip those messages. */ }
        return batch;
    }

    private static ActivityLink? TraceOf(ConsumeResult<string, string> m) =>
        m.Message.Headers.TryGetLastBytes("traceparent", out var bytes) && ActivityContext.TryParse(Encoding.UTF8.GetString(bytes), null, true, out var context) ? new ActivityLink(context) : null;
}

/// <summary>Signed, retried delivery to the merchant. Receivers can see duplicates and must deduplicate by event ID.</summary>
public sealed class NotificationSender : IDisposable
{
    /// <summary>One slow receiver takes at most this many places of a round, so that the others are not kept waiting.</summary>
    private const int PerMerchant = 8;
    private readonly Db db;
    private readonly NotificationOptions options;
    private readonly ILogger<NotificationSender> log;
    private readonly HttpClient http;

    public NotificationSender(Db db, NotificationOptions options, ILogger<NotificationSender> log) : this(db, options, log, Dns.GetHostAddressesAsync, PublicInternet.Contains) { }

    /// <summary>With another idea of what names mean and which addresses are public, for tests.</summary>
    public NotificationSender(Db db, NotificationOptions options, ILogger<NotificationSender> log, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IPAddress, bool> isPublic)
    {
        (this.db, this.options, this.log) = (db, options, log);
        http = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(3), PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            // An operator chose what is on the list. Where any other name leads is checked here, at the last moment and for good.
            ConnectCallback = (c, ct) => options.IsListed(c.DnsEndPoint.Host, c.DnsEndPoint.Port) ? PublicInternet.ConnectAsync(c.DnsEndPoint, ct)
                : PublicInternet.ConnectAsync(c.DnsEndPoint.Host, c.DnsEndPoint.Port, resolve, isPublic, ct),
        }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 64 * 1024 };
    }

    private sealed class Due
    {
        public Guid Id { get; init; }
        public Guid EventId { get; init; }
        public Guid MerchantId { get; init; }
        public string EventType { get; init; } = "";
        public string Payload { get; init; } = "";
        public int Tries { get; init; }
        public string? WebhookUrl { get; init; }
        public int WebhookSecretVersion { get; init; }
        public DateTime? WebhookPreviousUntil { get; init; }
        public DateTime CreatedAt { get; init; }
    }

    public async Task<int> SendDueAsync(int limit, CancellationToken ct)
    {
        // Goes from merchant to merchant through the index, so that a hundred thousand waiting notifications of one cost nobody else a turn.
        var due = await db.QueryAsync<Due>("""
            with recursive waiting as (
                (select merchant_id from ops.notification_delivery where status = 'PENDING' order by merchant_id limit 1)
                union all
                select (select n.merchant_id from ops.notification_delivery n where n.status = 'PENDING' and n.merchant_id > w.merchant_id order by n.merchant_id limit 1) from waiting w where w.merchant_id is not null)
            update ops.notification_delivery d set tries = d.tries + 1, next_try_at = clock_timestamp() + interval '30 seconds'
            from pay.merchant m where m.id = d.merchant_id and d.id in (select id from ops.notification_delivery where status = 'PENDING' and next_try_at <= clock_timestamp() and id = any(array(
                    select o.id from waiting w cross join lateral (select n.id, n.next_try_at, row_number() over (order by n.next_try_at) as place from ops.notification_delivery n
                        where n.merchant_id = w.merchant_id and n.status = 'PENDING' and n.next_try_at <= now() order by n.next_try_at limit @PerMerchant) o
                    order by o.place, o.next_try_at limit @limit))
                for update skip locked)
            returning d.id, d.event_id, d.merchant_id, d.event_type, d.payload::text, d.tries, d.created_at, m.webhook_url, m.webhook_secret_version, m.webhook_previous_until
            """, new { limit, PerMerchant }, ct);
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (d, token) =>
        {
            var (httpStatus, error) = await SendAsync(d, token);
            var ok = httpStatus is >= 200 and < 300;
            var dead = !ok && (d.Tries >= options.MaxTries || error == "destination_not_allowed" || httpStatus == 410); // 410 Gone: the receiver asks us to stop.
            if (dead) log.LogWarning("Notification {Delivery} is dead after {Tries} tries: {Error}", d.Id, d.Tries, error ?? $"HTTP {httpStatus}");
            Telemetry.Deliveries.Add(1, new KeyValuePair<string, object?>("result", ok ? "delivered" : dead ? "dead" : "retry"));
            await db.ExecuteAsync("""
                update ops.notification_delivery set status = @Status, last_status = @httpStatus, last_error = @error,
                       delivered_at = case when @ok then clock_timestamp() end, next_try_at = clock_timestamp() + @Delay where id = @Id
                """, new { d.Id, Status = ok ? "DELIVERED" : dead ? "DEAD" : "PENDING", httpStatus, error, ok, Delay = TimeSpan.FromMilliseconds(Math.Min(options.MaxDelayMinutes * 60_000d, options.BaseDelayMs * Math.Pow(2, d.Tries - 1)) * (0.9 + 0.2 * Random.Shared.NextDouble())) }, CancellationToken.None);
        });
        return due.Count;
    }

    private async Task<(int? Status, string? Error)> SendAsync(Due d, CancellationToken ct)
    {
        // Checked again here: the allowlist may have become stricter since the URL was registered.
        if (!options.IsAllowed(d.WebhookUrl)) return (null, "destination_not_allowed");
        var body = Encoding.UTF8.GetBytes($$"""{"event_id":"{{d.EventId}}","type":"{{d.EventType}}","created_at":"{{d.CreatedAt:O}}","data":{{d.Payload}}}""");
        using var request = new HttpRequestMessage(HttpMethod.Post, d.WebhookUrl) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("Pse-Delivery-Id", d.Id.ToString());
        request.Headers.Add("Pse-Event-Id", d.EventId.ToString());
        request.Headers.Add("Pse-Event-Type", d.EventType);
        var (now, secrets) = (DateTimeOffset.UtcNow, options.SecretsOf(d.MerchantId, d.WebhookSecretVersion, d.WebhookPreviousUntil));
        request.Headers.Add(Signatures.Header, Signatures.Sign(body, now, secrets));
        // The same again as standardwebhooks.com describes it, for merchants who use one of its libraries.
        request.Headers.Add("webhook-id", d.EventId.ToString());
        request.Headers.Add("webhook-timestamp", now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("webhook-signature", Signatures.SignStandard(d.EventId.ToString(), body, now, secrets));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return ((int)response.StatusCode, null);
        }
        catch (HttpRequestException e) when (e.Message == "not_public" || e.InnerException is HttpRequestException { Message: "not_public" })
        {
            // The merchant sees what they would see for a name that does not exist. A different answer would tell them which names our own network knows.
            log.LogWarning("The notification URL of merchant {Merchant} leads to an address that is not public. Nothing was sent", d.MerchantId);
            return (null, "connection_failed");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return (null, e is TaskCanceledException ? "timeout" : "connection_failed"); }
    }

    public void Dispose() => http.Dispose();
}
