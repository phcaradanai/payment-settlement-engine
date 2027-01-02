using Dapper;
using Pse.Composition;
using Pse.Ledger;
using Pse.Payments;
using Pse.Reconciliation;
using Pse.Settlement;
using Pse.Shared;

namespace Pse.Api;

public sealed record CreateSettlementRequest(Guid MerchantId, DateTime? Cutoff = null, string? SandboxScenario = null);
public sealed record ApproveRequest(long ExpectedAmountMinor);
public sealed record ReasonRequest(string Reason);
public sealed record ImportRequest(string Source, string Csv, DateTime CoverageThrough, string? Sha256 = null);
public sealed record RerunRequest(string Source);
public sealed record AdjustmentRequest(AdjustmentLine[] Postings, string Reason, Guid? CaseId = null);
public sealed record CreateMerchantRequest(string Name, int FeeBps, string? WebhookUrl = null, string Category = "other");
public sealed record ReceivableLimitRequest(long LimitMinor, string Reason);
public sealed record ReplayResult(int Queued);
/// <param name="AmountMinor">What would be paid out: the payments' net less what the merchant owes us. Zero when they owe more than that.</param>
public sealed record SettlementPreview(DateTime Cutoff, int ItemCount, long AmountMinor, long GrossMinor, long RecoveredMinor, IReadOnlyList<BatchItem> Items);
public sealed record SettlementDetail(Batch Batch, IReadOnlyList<BatchItem> Items, IReadOnlyList<Attempt> Attempts, Guid? JournalId);

public sealed class AccountRow
{
    public Guid Id { get; init; } public string Code { get; init; } = ""; public string Type { get; init; } = ""; public string NormalSide { get; init; } = ""; public string Currency { get; init; } = "";
    public Guid? MerchantId { get; init; } public string? MerchantName { get; init; } public string? MerchantCategory { get; init; } public bool Active { get; init; }
    public long DebitMinor { get; init; } public long CreditMinor { get; init; } public long BalanceMinor { get; init; }
}
public sealed class EntryRow
{
    public long Id { get; init; } public Guid JournalId { get; init; } public string BusinessEventId { get; init; } = ""; public string Purpose { get; init; } = ""; public string Side { get; init; } = ""; public long AmountMinor { get; init; }
    public long BalanceAfterMinor { get; init; } public Guid? PaymentIntentId { get; init; } public Guid? SettlementBatchId { get; init; } public DateTime CreatedAt { get; init; }
    /// <summary>For corrections and payouts, the two people behind the entry. Everything else is posted by the system.</summary>
    public string? PreparedBy { get; init; } public string? ApprovedBy { get; init; } public string? Reason { get; init; }
}
public sealed class JournalRow
{
    public Guid Id { get; init; } public long Seq { get; init; } public string BusinessEventId { get; init; } = ""; public string Purpose { get; init; } = ""; public string Currency { get; init; } = ""; public long TotalMinor { get; init; }
    public Guid? PaymentIntentId { get; init; } public Guid? RefundId { get; init; } public Guid? SettlementBatchId { get; init; } public Guid? ReconciliationRunId { get; init; } public Guid? AdjustmentId { get; init; } public DateTime CreatedAt { get; init; }
    public IReadOnlyList<PostingRow> Postings { get; set; } = [];
}
public sealed class PostingRow { public Guid JournalId { get; init; } public int LineNo { get; init; } public Guid AccountId { get; init; } public string Code { get; init; } = ""; public string? MerchantName { get; init; } public string Side { get; init; } = ""; public long AmountMinor { get; init; } }
public sealed record AccountDetail(AccountRow Account, IReadOnlyList<EntryRow> Entries);
public sealed class AuditRow
{
    public long Id { get; init; } public DateTime At { get; init; } public string Actor { get; init; } = ""; public string Role { get; init; } = ""; public string Action { get; init; } = ""; public string Resource { get; init; } = "";
    public Guid? MerchantId { get; init; } public string Outcome { get; init; } = ""; public string? Reason { get; init; } public string? RequestId { get; init; } public string? Details { get; init; }
}
public sealed class DeliveryRow
{
    public Guid Id { get; init; } public Guid EventId { get; init; } public Guid MerchantId { get; init; } public string MerchantName { get; init; } = ""; public string EventType { get; init; } = ""; public string Status { get; init; } = ""; public int Tries { get; init; }
    public DateTime NextTryAt { get; init; } public int? LastStatus { get; init; } public string? LastError { get; init; } public DateTime CreatedAt { get; init; } public DateTime? DeliveredAt { get; init; }
}
public sealed class WebhookRow
{
    public string EventId { get; init; } = ""; public string Status { get; init; } = ""; public int Deliveries { get; init; } public int Tries { get; init; } public string? Note { get; init; } public string? Kind { get; init; } public string? ExternalId { get; init; } public DateTime ReceivedAt { get; init; } public DateTime? ProcessedAt { get; init; }
}
public sealed class MerchantRow { public Guid Id { get; init; } public string Name { get; init; } = ""; public string Category { get; init; } = ""; public int FeeBps { get; init; } public string? WebhookUrl { get; init; } public bool Active { get; init; } public DateTime CreatedAt { get; init; } public long PayableMinor { get; init; } /* All card payments so far, less fees. */ public long TurnoverMinor { get; init; } public Guid PayableAccountId { get; init; } public long ReceivableMinor { get; init; } public long ReceivableLimitMinor { get; init; } }
public sealed class ImportRow { public Guid Id { get; init; } public string Source { get; init; } = ""; public string Checksum { get; init; } = ""; public int LineCount { get; init; } public int MatchedCount { get; init; } public int ExceptionCount { get; init; } public DateTime CoverageThrough { get; init; } public string ImportedBy { get; init; } = ""; public DateTime ReceivedAt { get; init; } }
public sealed class BatchRow { public Guid Id { get; init; } public Guid MerchantId { get; init; } public string MerchantName { get; init; } = ""; public string Status { get; init; } = ""; public DateTime Cutoff { get; init; } public int ItemCount { get; init; } public long AmountMinor { get; init; } public long RecoveredMinor { get; init; } public long GrossMinor { get; init; } public string PayoutRef { get; init; } = ""; public string CreatedBy { get; init; } = ""; public string? ApprovedBy { get; init; } public DateTime CreatedAt { get; init; } public DateTime? CompletedAt { get; init; } }

public static class AdminEndpoints
{
    private static readonly string[] Staff = [Roles.Operator, Roles.Approver, Roles.Auditor];
    private static readonly string[] Finance = [Roles.Operator, Roles.Approver];

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/v1/admin");

        // ---- Payments and merchants ----
        var merchants = admin.MapGroup("").WithTags("Merchants");
        merchants.MapGet("/payment-intents", (Guid? merchantId, string? status, string? reference, Guid? before, int? limit, Db db, CancellationToken ct) => MerchantEndpoints.ListAsync(db, merchantId, status, reference, before, limit, ct)).Roles(Staff).WithSummary("List payments of all merchants");
        merchants.MapGet("/payment-intents/{id:guid}", async (Guid id, Db db, CancellationToken ct) => await MerchantEndpoints.ReadAsync(db, id, ct) ?? throw DomainException.NotFound("Payment intent")).Roles(Staff).WithSummary("Read any payment");
        merchants.MapGet("/merchants", (Db db, CancellationToken ct) => db.QueryAsync<MerchantRow>("""
            select m.*, b.balance_minor as payable_minor, b.credit_minor as turnover_minor, a.id as payable_account_id, d.balance_minor as receivable_minor
            from pay.merchant m join ledger.account a on a.merchant_id = m.id and a.type = 'MERCHANT_PAYABLE' join ledger.account_balance b on b.account_id = a.id
            join ledger.account r on r.merchant_id = m.id and r.type = 'MERCHANT_RECEIVABLE' join ledger.account_balance d on d.account_id = r.id order by m.created_at limit 500
            """, ct: ct)).Roles(Staff).WithSummary("List merchants with what we owe them and what they owe us");
        merchants.MapPut("/merchants/{id:guid}/receivable-limit", async (Guid id, ReceivableLimitRequest body, HttpContext h, AccessService access) => { await access.SetReceivableLimitAsync(h.Actor(), id, body.LimitMinor, body.Reason); return Results.NoContent(); }).Roles(Roles.Approver)
            .ProducesProblem(404).ProducesProblem(422).WithSummary("Decide how much a merchant may owe us").WithDescription("A refund of a payment that was already paid out is covered by what we still owe the merchant plus this limit.");
        merchants.MapPost("/merchants", async (CreateMerchantRequest body, HttpContext h, AccessService access) => Results.Created("/v1/admin/merchants", new { id = await access.CreateMerchantAsync(h.Actor(), body.Name, body.FeeBps, body.WebhookUrl, category: body.Category) })).Roles(Roles.Operator).WithSummary("Create a merchant");
        merchants.MapPost("/merchants/{id:guid}/api-keys", (Guid id, HttpContext h, AccessService access) => access.RotateKeyAsync(h.Actor(), id, TimeSpan.FromHours(1))).Roles(Roles.Operator).WithSummary("Issue a new key; old ones expire in an hour");
        merchants.MapGet("/merchants/{id:guid}/api-keys", (Guid id, Db db, CancellationToken ct) => db.QueryAsync<ApiKeyRow>("select id, prefix, role, merchant_id, actor, created_at, expires_at, revoked_at from pay.api_key where merchant_id = @id order by created_at desc", new { id }, ct)).Roles(Staff).WithSummary("List a merchant's keys (never the tokens)");
        merchants.MapPost("/api-keys/{id:guid}/revoke", async (Guid id, ReasonRequest body, HttpContext h, AccessService access) => { await access.RevokeKeyAsync(h.Actor(), id, body.Reason); return Results.NoContent(); }).Roles(Roles.Operator).WithSummary("Revoke a key immediately");

        // ---- Ledger ----
        var ledger = admin.MapGroup("/ledger").WithTags("Ledger");
        ledger.MapGet("/accounts", (Db db, CancellationToken ct) => db.QueryAsync<AccountRow>($"{AccountSql} order by a.merchant_id is not null, a.code limit 500", ct: ct)).Roles(Staff).WithSummary("List accounts and balances");
        ledger.MapGet("/accounts/{id:guid}", async (Guid id, long? before, int? limit, Db db, CancellationToken ct) =>
        {
            var account = await db.SingleOrDefaultAsync<AccountRow>($"{AccountSql} where a.id = @id", new { id }, ct) ?? throw DomainException.NotFound("Account");
            // Running balance: today's balance minus everything newer than the line. Reads one page plus the newer rows, not the whole history.
            var entries = await db.QueryAsync<EntryRow>("""
                with newer as (select coalesce(sum(case when p.side = @NormalSide then p.amount_minor else -p.amount_minor end), 0) as amount from ledger.posting p where p.account_id = @id and @before::bigint is not null and p.id >= @before),
                total as (select balance_minor as amount from ledger.account_balance where account_id = @id),
                page as (select p.* from ledger.posting p where p.account_id = @id and (@before::bigint is null or p.id < @before) order by p.id desc limit @Size)
                select p.id, p.journal_id, j.business_event_id, j.purpose, p.side, p.amount_minor, j.payment_intent_id, j.settlement_batch_id, j.created_at,
                       (t.amount - n.amount - coalesce(sum(case when p.side = @NormalSide then p.amount_minor else -p.amount_minor end) over (order by p.id desc rows between unbounded preceding and 1 preceding), 0))::bigint as balance_after_minor,
                       coalesce(d.created_by, b.created_by) as prepared_by, coalesce(d.decided_by, b.approved_by) as approved_by, d.reason
                from page p join ledger.journal j on j.id = p.journal_id left join ops.adjustment d on d.id = j.adjustment_id left join settle.batch b on b.id = j.settlement_batch_id
                cross join newer n cross join total t order by p.id desc
                """, new { id, account.NormalSide, before, Size = Math.Clamp(limit ?? 100, 1, 500) }, ct);
            return new AccountDetail(account, entries);
        }).Roles(Staff).WithSummary("Read an account's entries, newest first, with a running balance");
        ledger.MapGet("/journals", async (string? purpose, Guid? paymentId, Guid? batchId, Guid? accountId, long? before, int? limit, Db db, CancellationToken ct) =>
        {
            var filters = new[]
            {
                purpose is null ? null : "j.purpose = @purpose", paymentId is null ? null : "j.payment_intent_id = @paymentId", batchId is null ? null : "j.settlement_batch_id = @batchId",
                accountId is null ? null : "exists (select 1 from ledger.posting x where x.journal_id = j.id and x.account_id = @accountId)", before is null ? null : "j.seq < @before",
            };
            var where = string.Join(" and ", filters.Where(f => f is not null).DefaultIfEmpty("true"));
            var rows = await db.QueryAsync<JournalRow>($"select j.* from ledger.journal j where {where} order by j.seq desc limit @Size", new { purpose, paymentId, batchId, accountId, before, Size = Math.Clamp(limit ?? 50, 1, 500) }, ct);
            var lines = (await db.QueryAsync<PostingRow>("""
                select p.journal_id, p.line_no, p.account_id, a.code, m.name as merchant_name, p.side, p.amount_minor from ledger.posting p join ledger.account a on a.id = p.account_id
                left join pay.merchant m on m.id = a.merchant_id where p.journal_id = any(@Ids) order by p.journal_id, p.side desc, p.line_no
                """, new { Ids = rows.Select(r => r.Id).ToArray() }, ct)).ToLookup(l => l.JournalId);
            foreach (var row in rows) row.Postings = [.. lines[row.Id]];
            return rows;
        }).Roles(Staff).WithSummary("List journals with their postings");
        ledger.MapGet("/verify", async (LedgerCheck check, CancellationToken ct) => (await check.ReadAsync(now: true, ct)).Checks).Roles(Staff).WithSummary("Re-check every financial invariant now");
        ledger.MapGet("/status", (LedgerCheck check, CancellationToken ct) => check.ReadAsync(now: false, ct)).Roles(Staff).WithSummary("Read the last check of every invariant, with the ledger's totals").WithDescription("Shared by everyone who asks and repeated when it is a few seconds old. checked_at says when it ran.");
        ledger.MapGet("/adjustments", (Db db, CancellationToken ct) => db.QueryAsync<Adjustment>("select * from ops.adjustment order by created_at desc limit 200", ct: ct)).Roles(Staff).WithSummary("List manual adjustments");
        ledger.MapPost("/adjustments", async (AdjustmentRequest body, HttpContext h, AdjustmentService s) => Results.Json(await s.ProposeAsync(h.Actor(), body.Postings, body.Reason, body.CaseId), statusCode: 201)).Roles(Roles.Operator).Produces<Adjustment>(201).WithSummary("Propose a compensating journal");
        ledger.MapPost("/adjustments/{id:guid}/approve", (Guid id, HttpContext h, AdjustmentService s) => s.DecideAsync(h.Actor(), id, true)).Roles(Roles.Approver).WithSummary("Approve and post it");
        ledger.MapPost("/adjustments/{id:guid}/reject", (Guid id, HttpContext h, AdjustmentService s) => s.DecideAsync(h.Actor(), id, false)).Roles(Roles.Approver).WithSummary("Reject it");

        // ---- Settlement ----
        var settlements = admin.MapGroup("/settlements").WithTags("Settlement");
        settlements.MapGet("/", (Guid? merchantId, string? status, Db db, CancellationToken ct) => db.QueryAsync<BatchRow>("""
            select b.*, m.name as merchant_name from settle.batch b join pay.merchant m on m.id = b.merchant_id
            where (@merchantId::uuid is null or b.merchant_id = @merchantId) and (@status::text is null or b.status = @status) order by b.created_at desc limit 200
            """, new { merchantId, status }, ct)).Roles(Staff).WithSummary("List settlement batches");
        settlements.MapGet("/eligible", async (Guid merchantId, DateTime? cutoff, SettlementService s, CancellationToken ct) =>
        {
            var at = cutoff?.ToUniversalTime() ?? DateTime.UtcNow;
            var items = await s.PreviewAsync(merchantId, at, ct);
            var gross = items.Sum(i => i.NetMinor);
            var owed = items.Count == 0 ? 0 : (await s.StandingAsync(merchantId, ct)).ReceivableMinor;
            return new SettlementPreview(at, items.Count, Math.Max(0, gross - owed), gross, owed, [.. items.Take(200)]);
        }).Roles(Staff).WithSummary("Preview what a batch would contain");
        settlements.MapPost("/", async (CreateSettlementRequest body, HttpContext h, SettlementService s, ProviderOptions provider) =>
        {
            provider.RequireSandboxFor(body.SandboxScenario);
            return Results.Json(await s.CreateAsync(h.Actor(), body.MerchantId, body.Cutoff?.ToUniversalTime() ?? DateTime.UtcNow, body.SandboxScenario), statusCode: 201);
        }).Roles(Roles.Operator).Produces<Batch>(201).ProducesProblem(422).WithSummary("Freeze the eligible payments into a batch");
        settlements.MapGet("/{id:guid}", async (Guid id, SettlementService s, Db db, CancellationToken ct) => new SettlementDetail(
            await s.GetAsync(id, ct) ?? throw DomainException.NotFound("Settlement batch"), await s.ItemsAsync(id, ct),
            await db.QueryAsync<Attempt>("select * from pay.attempt where batch_id = @id", new { id }, ct),
            await db.SingleOrDefaultAsync<Guid?>("select id from ledger.journal where settlement_batch_id = @id", new { id }, ct))).Roles(Staff).WithSummary("Read a batch, its items and its payout");
        settlements.MapPost("/{id:guid}/approve", (Guid id, ApproveRequest body, HttpContext h, SettlementService s) => s.ApproveAsync(h.Actor(), id, body.ExpectedAmountMinor)).Roles(Roles.Approver).ProducesProblem(403).ProducesProblem(409).WithSummary("Approve a batch someone else created");
        settlements.MapPost("/{id:guid}/cancel", (Guid id, ReasonRequest body, HttpContext h, SettlementService s) => s.CancelAsync(h.Actor(), id, body.Reason)).Roles(Finance).ProducesProblem(409).WithSummary("Cancel an unapproved batch and release its payments");

        // ---- Reconciliation ----
        var recon = admin.MapGroup("/reconciliation").WithTags("Reconciliation");
        recon.MapPost("/import", async (ImportRequest body, HttpContext h, ReconciliationService s) =>
        {
            var result = await s.ImportAsync(h.Actor(), body.Source, System.Text.Encoding.UTF8.GetBytes(body.Csv ?? ""), body.Sha256, body.CoverageThrough.ToUniversalTime());
            return Results.Json(result, statusCode: result.Duplicate ? 200 : 201);
        }).Roles(Roles.Operator).Produces<ImportResult>(201).Produces<ImportResult>().ProducesProblem(422).WithSummary("Import a provider statement and reconcile it").WithDescription("Importing the same file twice changes nothing and answers 200 with duplicate = true.");
        recon.MapPost("/rerun", (RerunRequest body, HttpContext h, ReconciliationService s) => s.RerunAsync(h.Actor(), body.Source)).Roles(Roles.Operator).WithSummary("Match unresolved lines again");
        recon.MapGet("/imports", (Db db, CancellationToken ct) => db.QueryAsync<ImportRow>("""
            select i.*, count(l.id) filter (where l.status = 'MATCHED')::int as matched_count, count(l.id) filter (where l.status = 'EXCEPTION')::int as exception_count
            from (select * from recon.statement_import order by received_at desc limit 50) i left join recon.statement_line l on l.import_id = i.id
            group by i.id, i.source, i.checksum, i.line_count, i.coverage_through, i.imported_by, i.received_at order by i.received_at desc
            """, ct: ct)).Roles(Staff).WithSummary("List imported statements");
        recon.MapGet("/cases", (Guid? id, string? status, string? kind, int? limit, ReconciliationService s, CancellationToken ct) => s.CasesAsync(id, status, kind, Math.Clamp(limit ?? 200, 1, 1000), ct)).Roles(Staff).WithSummary("List reconciliation cases, or read one by ID");
        recon.MapPost("/cases/{id:guid}/resolve", async (Guid id, ReasonRequest body, HttpContext h, ReconciliationService s) => { await s.ResolveAsync(h.Actor(), id, body.Reason); return Results.NoContent(); }).Roles(Roles.Operator).ProducesProblem(409).ProducesProblem(422).WithSummary("Close a case with a reason; never posts a journal");

        // ---- Operations ----
        var ops = admin.MapGroup("/ops").WithTags("Operations");
        ops.MapGet("/summary", (OpsQueries q, CancellationToken ct) => q.SnapshotAsync(ct)).Roles(Staff).WithSummary("Backlogs and items that need attention");
        ops.MapGet("/attempts", (Db db, CancellationToken ct) => db.QueryAsync<Attempt>("select * from pay.attempt where status in ('PENDING', 'UNKNOWN') order by created_at limit 200", ct: ct)).Roles(Staff).WithSummary("Provider attempts without a final outcome");
        ops.MapGet("/webhooks", (string? status, Db db, CancellationToken ct) => db.QueryAsync<WebhookRow>("select event_id, status, deliveries, tries, note, payload ->> 'kind' as kind, payload ->> 'external_id' as external_id, received_at, processed_at from pay.webhook_event where @status::text is null or status = any(string_to_array(@status, ',')) order by received_at desc limit 200", new { status }, ct)).Roles(Staff).WithSummary("Recent provider events").WithDescription("status takes one state or several separated by commas.");
        ops.MapGet("/deliveries", (string? status, Db db, CancellationToken ct) => db.QueryAsync<DeliveryRow>("select d.*, m.name as merchant_name from ops.notification_delivery d join pay.merchant m on m.id = d.merchant_id where @status::text is null or d.status = @status order by d.created_at desc limit 200", new { status }, ct)).Roles(Staff).WithSummary("Merchant notifications");
        ops.MapPost("/deliveries/{id:guid}/replay", (Guid id, HttpContext h, Db db) => db.InTransactionAsync(async c =>
        {
            if (await c.ExecuteAsync("update ops.notification_delivery set status = 'PENDING', tries = 0, next_try_at = clock_timestamp() where id = @id and status = 'DEAD'", new { id }) == 0) throw DomainException.Conflict("not_dead", "Only a notification that gave up can be replayed.");
            await Audit.WriteAsync(c, h.Actor(), "notification.replay", $"delivery:{id}");
            return Results.Accepted();
        })).Roles(Roles.Operator).WithSummary("Send a dead notification again");
        ops.MapPost("/deliveries/replay", (HttpContext h, Db db) => db.InTransactionAsync(async c =>
        {
            // After an outage at a receiver there are too many to press one by one.
            var queued = await c.ExecuteAsync("update ops.notification_delivery set status = 'PENDING', tries = 0, next_try_at = clock_timestamp() where status = 'DEAD'");
            if (queued > 0) await Audit.WriteAsync(c, h.Actor(), "notification.replay_all", "deliveries", details: new { queued });
            return new ReplayResult(queued);
        })).Roles(Roles.Operator).WithSummary("Send every dead notification again");
        ops.MapGet("/audit", (string? resource, string? outcome, long? before, int? limit, Db db, CancellationToken ct) => db.QueryAsync<AuditRow>("""
            select * from ops.audit where (@resource::text is null or resource = @resource) and (@outcome::text is null or outcome = @outcome) and (@before::bigint is null or id < @before) order by id desc limit @Size
            """, new { resource, outcome, before, Size = Math.Clamp(limit ?? 100, 1, 500) }, ct)).Roles(Staff).WithSummary("Read the audit trail");
    }

    private const string AccountSql = """
        select a.*, m.name as merchant_name, m.category as merchant_category, b.debit_minor, b.credit_minor, b.balance_minor from ledger.account a join ledger.account_balance b on b.account_id = a.id left join pay.merchant m on m.id = a.merchant_id
        """;
}
