using System.Collections.Concurrent;
using System.Text;
using Dapper;
using Npgsql;
using Pse.Shared;

namespace Pse.ProviderSimulator;

public sealed class SimOptions
{
    public string ConnectionString { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string WebhookUrl { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    /// <summary>Added to every operation, to stand in for a real network and processor.</summary>
    public int LatencyMs { get; set; }
    /// <summary>How long the "timeout" scenario holds its reply. Must exceed the engine's timeout.</summary>
    public int HoldReplyMs { get; set; } = 6000;
    public int PendingMs { get; set; } = 2000;
}

public sealed record OperationRequest(string? ExternalId, string? Kind, long AmountMinor, string? Currency, string? ParentRef, string? Scenario, string? GroupRef);

public sealed class SimOperation
{
    public string ExternalId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Status { get; init; } = "";
    public string ProviderRef { get; init; } = "";
    public long AmountMinor { get; init; }
    public string Currency { get; init; } = "";
    public string? Reason { get; init; }
    public DateTime? ProcessedAt { get; init; }
    public string? ParentRef { get; init; }
    public string? GroupRef { get; init; }
    public string? Scenario { get; init; }
    public int Requests { get; init; }
    public string? BatchRef { get; init; }
    public bool? ReportedOk { get; init; }
}

public sealed record StatementRequest(int Errors = 0, int Seed = 1);

/// <summary>
/// A fictional payment provider. It is a separate process with its own database, keeps every operation it performed,
/// and misbehaves on request. Nothing in it is a real processor, network or brand.
///
/// Scenarios are written as "kind:fault", comma separated, e.g. "capture:timeout,refund:decline". Faults:
///   decline            refuse the operation
///   timeout            perform it, then hold the reply past the caller's timeout
///   lost               perform it, then break the connection
///   unavailable        answer 503 to the first request without performing anything
///   pending            answer PENDING and finish later
///   no_webhook, duplicate_webhook, late_webhook
/// </summary>
public static class SimulatorApp
{
    private const string Schema = """
        create table if not exists operation (
            external_id text primary key, kind text not null, status text not null, provider_ref text not null unique, amount_minor bigint not null,
            currency char(3) not null, reason text, processed_at timestamptz, parent_ref text, group_ref text, scenario text,
            requests int not null default 1, batch_ref text, reported_ok boolean, finish_at timestamptz);
        create index if not exists operation_parent on operation (parent_ref);
        create index if not exists operation_group on operation (group_ref);
        create index if not exists operation_unbatched on operation (processed_at) where batch_ref is null and status = 'SUCCEEDED' and kind in ('CAPTURE', 'REFUND');
        create index if not exists operation_pending on operation (finish_at) where status = 'PENDING';
        create table if not exists refused_request (external_id text primary key);
        create table if not exists webhook (id bigint generated always as identity primary key, event_id text not null, body text not null, due_at timestamptz not null, tries int not null default 0, sent_at timestamptz);
        create index if not exists webhook_open on webhook (due_at) where sent_at is null;
        create sequence if not exists statement_no;
        create table if not exists sink (id bigint generated always as identity primary key, merchant text not null, delivery_id text, event_id text, event_type text, signature text, body text not null, received_at timestamptz not null default clock_timestamp());
        """;

    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        if (Environment.GetEnvironmentVariable("PSE_SECRETS_DIR") is { Length: > 0 } secrets) builder.Configuration.AddKeyPerFile(secrets, optional: false);
        var options = builder.Configuration.GetSection("Sim").Get<SimOptions>() ?? new SimOptions();
        if (options.ApiKey.Length < 16 || options.WebhookSecret.Length < 16) throw new InvalidOperationException("Sim:ApiKey and Sim:WebhookSecret must be set to at least 16 characters.");
        builder.AddPseTelemetry("provider-simulator");
        builder.Services.ConfigureHttpJsonOptions(o => { o.SerializerOptions.PropertyNamingPolicy = Json.Options.PropertyNamingPolicy; });
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(Db.Create(options.ConnectionString));
        builder.Services.AddHttpClient("webhook").ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        builder.Services.AddHostedService<WebhookSender>();
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddFilter("System.Net.Http", LogLevel.Warning);
        var app = builder.Build();
        using (var c = new NpgsqlConnection(options.ConnectionString)) { c.Open(); c.Execute(Schema); }

        app.MapGet("/health", () => "ok");

        // Everything except health and the demo merchant's receiver needs the provider key.
        app.Use(async (context, next) =>
        {
            var open = context.Request.Path.StartsWithSegments("/health") || (context.Request.Path.StartsWithSegments("/sink") && HttpMethods.IsPost(context.Request.Method));
            if (!open && context.Request.Headers.Authorization != $"Bearer {options.ApiKey}") { context.Response.StatusCode = 401; return; }
            await next();
        });

        app.MapPost("/v1/operations", SubmitAsync);
        app.MapGet("/v1/operations/{externalId}", async (string externalId, Db db) =>
            await db.SingleOrDefaultAsync<SimOperation>("select * from operation where external_id = @externalId", new { externalId }) is { } o ? Results.Ok(o) : Results.NotFound());

        // ---- Inspection and control, used by tests, the demo and the statement generator ----
        app.MapGet("/sim/operations", (string group, Db db) => db.QueryAsync<SimOperation>("select * from operation where group_ref = @group order by external_id", new { group }));
        app.MapPost("/sim/statements", CutStatementAsync);

        // ---- Demo merchant that receives notifications. "/sink/{name}?fail=1" always answers 500. ----
        app.MapPost("/sink/{merchant}", async (string merchant, string? fail, HttpRequest request, Db db) =>
        {
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            if (body.Length > 64_000) return Results.StatusCode(413);
            await db.ExecuteAsync("insert into sink (merchant, delivery_id, event_id, event_type, signature, body) values (@merchant, @Delivery, @Event, @Type, @Signature, @body)", new
            {
                merchant, body, Delivery = request.Headers["Pse-Delivery-Id"].ToString(), Event = request.Headers["Pse-Event-Id"].ToString(),
                Type = request.Headers["Pse-Event-Type"].ToString(), Signature = request.Headers[Signatures.Header].ToString(),
            });
            return fail is null ? Results.Ok() : Results.StatusCode(500);
        });
        app.MapGet("/sink/{merchant}", (string merchant, Db db) => db.QueryAsync<SinkRow>("select * from sink where merchant = @merchant order by id", new { merchant }));
        return app;
    }

    public sealed class SinkRow
    {
        public string DeliveryId { get; init; } = ""; public string EventId { get; init; } = ""; public string EventType { get; init; } = "";
        public string Signature { get; init; } = ""; public string Body { get; init; } = ""; public DateTime ReceivedAt { get; init; }
    }

    private static HashSet<string> Faults(string? scenario, string kind) =>
        [.. (scenario ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(':', 2))
            .Where(p => p.Length == 2 && string.Equals(p[0], kind, StringComparison.OrdinalIgnoreCase)).Select(p => p[1])];

    private static async Task<IResult> SubmitAsync(OperationRequest r, Db db, SimOptions options, HttpContext context)
    {
        if (string.IsNullOrEmpty(r.ExternalId) || r.Kind is not ("AUTHORIZE" or "CAPTURE" or "VOID" or "REFUND" or "PAYOUT") || r.AmountMinor <= 0 || r.Currency is not { Length: 3 })
            return Results.BadRequest(new { error = "invalid_operation" });
        if (options.LatencyMs > 0) await Task.Delay(options.LatencyMs);
        var faults = Faults(r.Scenario, r.Kind);

        if (faults.Contains("unavailable") && await db.ExecuteAsync("insert into refused_request values (@ExternalId) on conflict do nothing", new { r.ExternalId }) == 1)
            return Results.StatusCode(503);

        var (operation, first) = await db.InTransactionAsync(async c =>
        {
            var parent = r.ParentRef is null ? null : await c.QuerySingleOrDefaultAsync<SimOperation>("select * from operation where provider_ref = @ParentRef for update", new { r.ParentRef });
            var reason = await RefuseAsync(c, r, parent, faults);
            var pending = reason is null && faults.Contains("pending");
            var inserted = await c.ExecuteAsync("""
                insert into operation (external_id, kind, status, provider_ref, amount_minor, currency, reason, processed_at, parent_ref, group_ref, scenario, finish_at)
                values (@ExternalId, @Kind, @Status, @Ref, @AmountMinor, @Currency, @reason, case when @pending then null else clock_timestamp() end, @ParentRef, @GroupRef, @Scenario,
                        case when @pending then clock_timestamp() + @Later end)
                on conflict (external_id) do nothing
                """, new
            {
                r.ExternalId, r.Kind, Status = pending ? "PENDING" : reason is null ? "SUCCEEDED" : "DECLINED", Ref = $"prv_{Guid.CreateVersion7():N}", r.AmountMinor, r.Currency,
                reason, pending, r.ParentRef, r.GroupRef, r.Scenario, Later = TimeSpan.FromMilliseconds(options.PendingMs),
            });
            if (inserted == 0) await c.ExecuteAsync("update operation set requests = requests + 1 where external_id = @ExternalId", new { r.ExternalId });
            var stored = await c.QuerySingleAsync<SimOperation>("select * from operation where external_id = @ExternalId", new { r.ExternalId });
            if (inserted == 1 && !pending) await QueueWebhooksAsync(c, stored, faults);
            return (stored, inserted == 1);
        });

        if (operation.Kind != r.Kind || operation.AmountMinor != r.AmountMinor || operation.Currency != r.Currency) return Results.Conflict(new { error = "external_id_reused" });
        if (first && faults.Contains("timeout")) await Task.Delay(options.HoldReplyMs);
        if (first && faults.Contains("lost")) { context.Abort(); return Results.Empty; }
        return Results.Ok(operation);
    }

    /// <summary>The provider keeps its own rules, so an engine bug shows up as a refused or extra operation here.</summary>
    private static async Task<string?> RefuseAsync(NpgsqlConnection c, OperationRequest r, SimOperation? parent, HashSet<string> faults)
    {
        if (faults.Contains("decline")) return "declined_by_scenario";
        if (r.Kind is "AUTHORIZE" or "PAYOUT") return null;
        var parentKind = r.Kind == "REFUND" ? "CAPTURE" : "AUTHORIZE";
        if (parent is null || parent.Kind != parentKind || parent.Status != "SUCCEEDED") return "unknown_parent";
        var children = (await c.QueryAsync<SimOperation>("select * from operation where parent_ref = @ProviderRef and status <> 'DECLINED' and external_id <> @ExternalId", new { parent.ProviderRef, r.ExternalId })).AsList();
        return r.Kind switch
        {
            "VOID" when children.Any(x => x.Kind == "CAPTURE") => "already_captured",
            "CAPTURE" when children.Any(x => x.Kind == "VOID") => "already_voided",
            "CAPTURE" or "REFUND" when children.Where(x => x.Kind == r.Kind).Sum(x => x.AmountMinor) + r.AmountMinor > parent.AmountMinor => "amount_exceeds_parent",
            _ => null,
        };
    }

    internal static async Task QueueWebhooksAsync(NpgsqlConnection c, SimOperation o, HashSet<string> faults)
    {
        if (faults.Contains("no_webhook")) return;
        var eventId = $"evt_{Guid.CreateVersion7():N}";
        var body = Json.Write(new { event_id = eventId, o.ExternalId, o.Kind, o.Status, o.ProviderRef, o.AmountMinor, o.Currency, o.Reason, o.ProcessedAt });
        // Unless told otherwise the event races the synchronous reply, as it does in real life.
        var due = faults.Contains("late_webhook") ? TimeSpan.FromSeconds(8) : TimeSpan.Zero;
        for (var i = 0; i < (faults.Contains("duplicate_webhook") ? 3 : 1); i++)
            await c.ExecuteAsync("insert into webhook (event_id, body, due_at) values (@eventId, @body, clock_timestamp() + @due)", new { eventId, body, due });
    }

    /// <summary>
    /// Everything processed and not yet reported, as a CSV. The table lock waits for operations still being written, so coverage is exact.
    /// With errors > 0 the statement is deliberately wrong, and "truth" lists what a perfect reconciliation must find.
    /// </summary>
    private static Task<IResult> CutStatementAsync(StatementRequest request, Db db) => db.InTransactionAsync(async c =>
    {
        await c.ExecuteAsync("lock table operation in share row exclusive mode");
        var coverage = await c.ExecuteScalarAsync<DateTime>("select clock_timestamp()");
        var batch = $"stm_{await c.ExecuteScalarAsync<long>("select nextval('statement_no')"):D6}";
        var rows = (await c.QueryAsync<SimOperation>("""
            update operation set batch_ref = @batch where status = 'SUCCEEDED' and kind in ('CAPTURE', 'REFUND') and batch_ref is null returning *
            """, new { batch }, commandTimeout: 120)).OrderBy(o => o.ProcessedAt).ThenBy(o => o.ExternalId, StringComparer.Ordinal).ToList();
        var parents = (await c.QueryAsync<(string Ref, bool? Ok)>("select provider_ref, reported_ok from operation where provider_ref = any(@Refs)",
            new { Refs = rows.Where(o => o.Kind == "REFUND").Select(o => o.ParentRef).ToArray() })).ToDictionary(x => x.Ref, x => x.Ok);
        var (lines, truth, bad) = StatementBuilder.Build(batch, rows, parents, request.Errors, new Random(request.Seed));
        await c.ExecuteAsync("update operation set reported_ok = not (provider_ref = any(@Bad)) where batch_ref = @batch", new { Bad = bad.ToArray(), batch }, commandTimeout: 120);
        return Results.Ok(new { batch_ref = batch, coverage_through = coverage, lines = lines.Count, csv = StatementBuilder.Header + "\n" + string.Concat(lines.Select(l => l + "\n")), truth });
    });

    /// <summary>Finishes pending operations and delivers webhooks, retrying until the engine acknowledges.</summary>
    private sealed class WebhookSender(Db db, SimOptions options, IHttpClientFactory http, ILogger<WebhookSender> log) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await FinishPendingAsync();
                    if (await SendDueAsync(stop) > 0) continue;
                }
                catch (Exception e) when (!stop.IsCancellationRequested) { log.LogWarning("Webhook loop: {Error}", e.Message); }
                try { await Task.Delay(100, stop); } catch (OperationCanceledException) { }
            }
        }

        private Task FinishPendingAsync() => db.InTransactionAsync(async c =>
        {
            var done = await c.QueryAsync<SimOperation>("""
                update operation set status = 'SUCCEEDED', processed_at = clock_timestamp(), finish_at = null
                where external_id in (select external_id from operation where status = 'PENDING' and finish_at <= clock_timestamp() limit 50 for update skip locked) returning *
                """);
            foreach (var o in done.AsList()) await QueueWebhooksAsync(c, o, Faults(o.Scenario, o.Kind));
        });

        private async Task<int> SendDueAsync(CancellationToken stop)
        {
            if (options.WebhookUrl.Length == 0) return 0;
            var due = await db.QueryAsync<(long Id, string Body, int Tries)>("""
                update webhook set tries = tries + 1, due_at = clock_timestamp() + make_interval(secs => least(60, power(2, tries)))
                where id in (select id from webhook where sent_at is null and due_at <= clock_timestamp() order by due_at limit 100 for update skip locked) returning id, body, tries
                """, ct: stop);
            var sent = new ConcurrentBag<long>();
            await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = stop }, async (row, ct) =>
            {
                try
                {
                    var body = Encoding.UTF8.GetBytes(row.Body);
                    using var request = new HttpRequestMessage(HttpMethod.Post, options.WebhookUrl) { Content = new ByteArrayContent(body) };
                    request.Content.Headers.ContentType = new("application/json");
                    request.Headers.Add(Signatures.Header, Signatures.Sign(body, options.WebhookSecret, DateTimeOffset.UtcNow));
                    using var response = await http.CreateClient("webhook").SendAsync(request, ct);
                    if (response.IsSuccessStatusCode || row.Tries >= 10) sent.Add(row.Id);
                }
                catch (HttpRequestException) { /* the engine is down; retried later */ }
            });
            if (!sent.IsEmpty) await db.ExecuteAsync("update webhook set sent_at = clock_timestamp() where id = any(@Ids)", new { Ids = sent.ToArray() });
            return due.Count;
        }
    }
}
