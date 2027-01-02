using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Payments;

public static class SaleMethod { public const string Cash = "CASH", PromptPay = "PROMPTPAY", Card = "CARD"; }
/// <summary>For a card sale: take the money at once, only hold it on the card, or let the customer pay from a link.</summary>
public static class Collect { public const string Now = "NOW", Hold = "HOLD", Link = "LINK"; }
public static class SaleState { public const string Open = "OPEN", Held = "HELD", Checking = "CHECKING", Paid = "PAID", Cancelled = "CANCELLED", Failed = "FAILED"; }

/// <summary>Either a product, which brings its own name and price, or something with a name and a price of its own.</summary>
public sealed record SaleLineRequest(int Quantity, Guid? ProductId = null, string? Name = null, long? UnitMinor = null);
/// <param name="TotalMinor">What the customer was told. The sale is refused if the products cost something else by now.</param>
public sealed record CreateSaleRequest(SaleLineRequest[] Lines, string Method, long TotalMinor, long DiscountMinor = 0, long? CashReceivedMinor = null, string? Note = null, string? Collect = null, string? SandboxScenario = null);

/// <param name="FromDrawer">Whether the money was handed back in cash. Without it: yes for a sale that was paid in cash, and no for a transfer, which the shop sends back from its bank.</param>
public sealed record SaleRefundRequest(long? AmountMinor = null, string? Reason = null, bool? FromDrawer = null);

public sealed class Sale
{
    public Guid Id { get; init; }
    public Guid MerchantId { get; init; }
    /// <summary>The receipt number, counted per shop. Null for a payment that a shop's own server made and nobody asked a receipt for.</summary>
    public int? Number { get; init; }
    public string? Token { get; init; }
    public string Method { get; init; } = "";
    public string? Collect { get; init; }
    public string State { get; init; } = "";
    public long AmountMinor { get; init; }
    public long DiscountMinor { get; init; }
    /// <summary>What the customer really paid. Zero until then.</summary>
    public long PaidMinor { get; init; }
    public long RefundedMinor { get; init; }
    public long? CashReceivedMinor { get; init; }
    /// <summary>What was sold, in one line.</summary>
    public string Name { get; init; } = "";
    public string? Picture { get; init; }
    public string? Note { get; init; }
    public string? SoldBy { get; init; }
    public string? LastError { get; init; }
    public bool HasSlip { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? PaidAt { get; init; }
}
public sealed class SaleLine { public string Name { get; init; } = ""; public string? Picture { get; init; } public long UnitMinor { get; init; } public int Quantity { get; init; } public Guid? ProductId { get; init; } }
public sealed class SaleRefund { public Guid Id { get; init; } public long AmountMinor { get; init; } public string Status { get; init; } = ""; public string? Reason { get; init; } public string? CreatedBy { get; init; } public DateTime CreatedAt { get; init; } }

/// <summary>
/// A sale is what a customer bought and a receipt for it. Cash and transfers go straight to the shop, so the shop itself says when they have
/// arrived, and nothing of it is in the ledger. A card is charged through <see cref="PaymentService"/>, and then only the payment says how it stands. ADR 0011.
/// </summary>
public sealed class SaleService(Db db, PaymentService payments, ProviderOptions provider, ShopOptions options, RecoveryOptions recovery, ILogger<SaleService> log)
{
    public const int MaxLines = 100;

    /// <summary>Every way to look at a sale, with its state in one word.</summary>
    private const string FromSale = """
        select s.id, s.merchant_id, s.number, s.token, s.method, s.collect,
               coalesce(s.status, case i.status when 'CREATED' then 'OPEN' when 'AUTHORIZED' then 'HELD' when 'CAPTURED' then 'PAID' when 'VOIDED' then 'CANCELLED' when 'FAILED' then 'FAILED' else 'CHECKING' end) as state,
               s.amount_minor, s.discount_minor, case when s.status = 'PAID' then s.amount_minor else coalesce(i.captured_minor, 0) end as paid_minor,
               coalesce(i.refunded_minor, s.refunded_minor) as refunded_minor, s.cash_received_minor, l.name, l.picture, s.note, s.sold_by, i.last_error,
               exists (select 1 from pay.picture p where p.sale_id = s.id) as has_slip, s.created_at, coalesce(s.paid_at, i.captured_at) as paid_at
        from pay.sale s left join pay.payment_intent i on i.id = s.payment_id
        cross join lateral (select string_agg(case when quantity > 1 then quantity || ' × ' else '' end || name, ', ' order by line_no) as name, (array_agg(picture order by line_no) filter (where picture is not null))[1] as picture
                              from pay.sale_line where sale_id = s.id) l
        """;
    private const string FromPayment = """
        select i.id, i.merchant_id, null::int as number, null::text as token, 'CARD' as method, null::text as collect,
               case i.status when 'CREATED' then 'OPEN' when 'AUTHORIZED' then 'HELD' when 'CAPTURED' then 'PAID' when 'VOIDED' then 'CANCELLED' when 'FAILED' then 'FAILED' else 'CHECKING' end as state,
               i.amount_minor, 0::bigint as discount_minor, i.captured_minor as paid_minor, i.refunded_minor, null::bigint as cash_received_minor, i.reference as name, null::text as picture, null::text as note,
               null::text as sold_by, i.last_error, false as has_slip, i.created_at, i.captured_at as paid_at
        from pay.payment_intent i
        """;

    /// <returns>The ID of the sale, and whether this request was only repeated.</returns>
    public async Task<(Guid Id, bool Replayed)> CreateAsync(Actor by, string key, CreateSaleRequest request)
    {
        var merchantId = by.MerchantId!.Value;
        if (request.Method is not (SaleMethod.Cash or SaleMethod.PromptPay or SaleMethod.Card)) throw DomainException.Invalid("invalid_method", "method must be CASH, PROMPTPAY or CARD.");
        var isCard = request.Method == SaleMethod.Card;
        if (isCard) provider.RequireEnabled();
        provider.RequireSandboxFor(request.SandboxScenario);
        var collect = request.Collect ?? Collect.Now;
        if (collect is not (Collect.Now or Collect.Hold or Collect.Link) || (collect != Collect.Now && !isCard)) throw DomainException.Invalid("invalid_collect", "collect must be NOW, HOLD or LINK, and only a card can be held or paid from a link.");
        if (request.Lines is not { Length: > 0 and <= MaxLines }) throw DomainException.Invalid("invalid_lines", $"A sale has 1 to {MaxLines} lines.");
        if (request.DiscountMinor < 0) throw DomainException.Invalid("invalid_discount", "discount_minor cannot be negative.");
        if (request.CashReceivedMinor is { } cash && (request.Method != SaleMethod.Cash || cash < request.TotalMinor)) throw DomainException.Invalid("cash_too_little", "cash_received_minor has to cover the sale, and only cash has it.");
        var note = ShopService.Text(request.Note, 200, "note");

        var (id, replayed) = await db.InTransactionAsync(async c =>
        {
            var id = Guid.CreateVersion7();
            var existing = await Idempotency.BeginAsync(c, merchantId, "sale", key, Idempotency.Hash("sale", Guid.Empty, request), id);
            if (existing is not null) return (existing.ResourceId, true);
            var lines = await LinesAsync(c, merchantId, request.Lines);
            var total = checked(lines.Sum(l => l.UnitMinor * l.Quantity) - request.DiscountMinor);
            if (total is not (> 0 and <= PaymentService.MaxAmountMinor)) throw DomainException.Invalid("invalid_amount", $"A sale has to come to 1 to {PaymentService.MaxAmountMinor}.");
            if (total != request.TotalMinor) throw DomainException.Conflict("price_changed", $"These products come to {total} now, not {request.TotalMinor}. Tell the customer the new amount first.");
            if (request.Method == SaleMethod.PromptPay && await c.ExecuteScalarAsync<bool>("select promptpay_id is null from pay.merchant where id = @merchantId", new { merchantId }))
                throw DomainException.Conflict("promptpay_not_set", "Enter the PromptPay ID of the shop first.");
            if (isCard) await payments.InsertIntentAsync(c, id, merchantId, Short(lines), total, request.SandboxScenario);
            await InsertAsync(c, id, by, request.Method, collect, total, request.DiscountMinor, request.CashReceivedMinor, note, lines);
            await Idempotency.CompleteAsync(c, merchantId, "sale", key, 201, Json.Write(new { id }));
            return (id, false);
        });
        // Also for a repeated request: the first one may have stopped between writing the sale and charging the card.
        if (isCard && collect != Collect.Link) await ChargeAsync(by, id, capture: collect == Collect.Now);
        return (id, replayed);
    }

    private static async Task<SaleLine[]> LinesAsync(NpgsqlConnection c, Guid merchantId, SaleLineRequest[] wanted)
    {
        var ids = wanted.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToArray();
        var products = (await c.QueryAsync<Product>("select id, name, price_minor, picture from pay.product where merchant_id = @merchantId and active and id = any(@ids)", new { merchantId, ids })).ToDictionary(p => p.Id);
        return [.. wanted.Select(l =>
        {
            if (l.Quantity is not (>= 1 and <= 999)) throw DomainException.Invalid("invalid_quantity", "quantity must be from 1 to 999.");
            if (l.ProductId is { } id)
            {
                if (l.Name is not null || l.UnitMinor is not null) throw DomainException.Invalid("invalid_lines", "A line names a product, or has a name and unit_minor of its own.");
                var p = products.GetValueOrDefault(id) ?? throw DomainException.Conflict("product_gone", "One of these products is no longer sold. Look at the list again.");
                return new SaleLine { ProductId = id, Name = p.Name, Picture = p.Picture, UnitMinor = p.PriceMinor, Quantity = l.Quantity };
            }
            if (l.UnitMinor is not (> 0 and <= PaymentService.MaxAmountMinor)) throw DomainException.Invalid("invalid_amount", "unit_minor must be a positive integer.");
            return new SaleLine { Name = ShopService.Text(l.Name, 80, "name") ?? throw DomainException.Invalid("invalid_name", "name must be 1 to 80 characters."), UnitMinor = l.UnitMinor.Value, Quantity = l.Quantity };
        })];
    }

    private static async Task InsertAsync(NpgsqlConnection c, Guid id, Actor by, string method, string collect, long amount, long discount, long? cash, string? note, SaleLine[] lines)
    {
        var drawer = method == SaleMethod.Cash ? await DrawerService.HoldAsync(c, by.MerchantId!.Value) : null;
        // The number is the last thing that is locked, so that two tills of one shop wait for each other as briefly as possible.
        await c.ExecuteAsync("""
            with n as (insert into pay.sale_counter as k (merchant_id, last) values (@MerchantId, 1) on conflict (merchant_id) do update set last = k.last + 1 returning last)
            insert into pay.sale (id, merchant_id, number, token, method, payment_id, collect, status, amount_minor, discount_minor, cash_received_minor, drawer_id, note, sold_by, paid_at, paid_by)
            select @id, @MerchantId, n.last, @Token, @method, @Payment, @collect, @Status, @amount, @discount, @cash, @Drawer, @note, @Name, case when @method = 'CASH' then clock_timestamp() end, @PaidBy from n;
            insert into pay.sale_line (sale_id, line_no, product_id, name, picture, unit_minor, quantity)
            select @id, x.n, x.product, x.name, x.picture, x.unit, x.quantity from unnest(@Products, @Names, @Pictures, @Units, @Quantities) with ordinality as x(product, name, picture, unit, quantity, n)
            """, new
        {
            id, by.MerchantId, Token = NewToken(), method, Payment = method == SaleMethod.Card ? id : (Guid?)null, collect, amount, discount, cash, note, by.Name,
            Status = method switch { SaleMethod.Cash => SaleState.Paid, SaleMethod.PromptPay => SaleState.Open, _ => null },
            Drawer = drawer, PaidBy = method == SaleMethod.Cash ? by.Name : null,
            Products = lines.Select(l => l.ProductId).ToArray(), Names = lines.Select(l => l.Name).ToArray(), Pictures = lines.Select(l => l.Picture).ToArray(),
            Units = lines.Select(l => l.UnitMinor).ToArray(), Quantities = lines.Select(l => l.Quantity).ToArray(),
        });
    }

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    /// <summary>The order reference of the payment: what was sold, cut to the hundred characters it may have.</summary>
    internal static string Short(IEnumerable<SaleLine> lines)
    {
        var text = string.Join(", ", lines.Select(l => l.Quantity > 1 ? $"{l.Quantity} × {l.Name}" : l.Name));
        return text.Length <= 100 ? text : text[..(char.IsHighSurrogate(text[98]) ? 98 : 99)] + "…";
    }

    /// <summary>
    /// Takes a card payment as far as it should go. Safe to repeat at any point: every step has its own key and is only asked for from the state before it.
    /// When the provider has not answered yet it stops there. <see cref="FinishAsync"/> goes on from there, or whoever looks at the sale and asks again.
    /// </summary>
    public async Task ChargeAsync(Actor by, Guid id, bool capture)
    {
        for (var step = 0; step < 2; step++)
        {
            var (status, version) = await db.SingleOrDefaultAsync<(string?, int)>("select status, version from pay.payment_intent where id = @id and merchant_id = @MerchantId", new { id, by.MerchantId });
            if (status is null) throw DomainException.NotFound("Sale");
            try
            {
                if (status == IntentStatus.Created) await payments.AuthorizeAsync(by, id, $"sale-{id:N}-authorize");
                else if (status == IntentStatus.Authorized && capture) await payments.CaptureAsync(by, id, $"sale-{id:N}-capture-{version}", new CaptureRequest());
                else return;
            }
            catch (DomainException e) when (e.Code == "illegal_transition") { return; } // Somebody else was faster.
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return; }
        }
    }

    /// <summary>
    /// Goes on with card sales whose card was accepted after everybody had stopped waiting for the answer. Otherwise the goods are gone, the amount stays
    /// reserved on the card, and the shop never gets it. Only while the sale is recent: later the customer may have paid in another way, so a person decides.
    /// The same when the provider refuses to hand over the money, and for payments that a shop's own server makes.
    /// </summary>
    public async Task FinishAsync(CancellationToken ct)
    {
        var accepted = await db.QueryAsync<(Guid Id, Guid MerchantId)>("""
            select i.id, i.merchant_id from pay.attempt a join pay.payment_intent i on i.id = a.intent_id join pay.sale s on s.id = i.id
            where a.operation = 'AUTHORIZE' and a.idem_key like 'sale-%' and a.created_at > clock_timestamp() - @Recent
              and a.idem_key = 'sale-' || replace(i.id::text, '-', '') || '-authorize' and s.collect in ('NOW', 'LINK')
              and i.status = 'AUTHORIZED' and i.updated_at < clock_timestamp() - @Grace
              and not exists (select 1 from pay.attempt b where b.intent_id = i.id and b.operation = 'CAPTURE')
            order by a.created_at limit 50
            """, new { Recent = TimeSpan.FromMinutes(recovery.StuckAfterMinutes), Grace = TimeSpan.FromMilliseconds(recovery.GraceMs) }, ct);
        await Parallel.ForEachAsync(accepted, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (sale, _) =>
        {
            try { await ChargeAsync(new Actor("system", Roles.Merchant, sale.MerchantId), sale.Id, capture: true); }
            // One sale that cannot be charged must not hold back the others.
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Sale {Sale} was accepted late and could not be charged. It is tried again", sale.Id); }
        });
    }

    /// <summary>The shop has seen the transfer in its own bank. Nobody else can know.</summary>
    public async Task ConfirmAsync(Actor by, Guid id)
    {
        var changed = await db.ExecuteAsync("update pay.sale set status = 'PAID', paid_at = clock_timestamp(), paid_by = @Name where id = @id and merchant_id = @MerchantId and method = 'PROMPTPAY' and status = 'OPEN'", new { id, by.MerchantId, by.Name });
        if (changed == 0 && await RequireAsync(by.MerchantId!.Value, id) is { State: not SaleState.Paid } or { Method: SaleMethod.Card }) throw DomainException.Conflict("illegal_transition", "Only a transfer that is still expected can be confirmed.");
    }

    public async Task CancelAsync(Actor by, Guid id, string key)
    {
        var sale = await RequireAsync(by.MerchantId!.Value, id);
        if (sale.Method == SaleMethod.Card) { await payments.VoidAsync(by, id, key); return; }
        var changed = await db.ExecuteAsync("update pay.sale set status = 'CANCELLED', cancelled_at = clock_timestamp() where id = @id and merchant_id = @MerchantId and status = 'OPEN'", new { id, by.MerchantId });
        if (changed == 0 && (await RequireAsync(by.MerchantId!.Value, id)).State != SaleState.Cancelled) throw DomainException.Conflict("illegal_transition", "This sale is already paid. Refund it instead.");
    }

    /// <summary>For cash and transfers this writes down that the shop gave money back. A card is refunded by the provider.</summary>
    public async Task RefundAsync(Actor by, Guid id, string key, SaleRefundRequest request)
    {
        var merchantId = by.MerchantId!.Value;
        if ((await RequireAsync(merchantId, id)).Method == SaleMethod.Card)
        {
            if (request.FromDrawer is not null) throw DomainException.Invalid("invalid_from_drawer", "A card is refunded by the provider, so from_drawer does not apply.");
            await payments.RefundAsync(by, id, key, new RefundRequest(request.AmountMinor, request.Reason));
            return;
        }
        var reason = ShopService.Text(request.Reason, 200, "reason");
        await db.InTransactionAsync(async c =>
        {
            if (await Idempotency.BeginAsync(c, merchantId, "sale-refund", key, Idempotency.Hash("sale-refund", id, request), id) is not null) return;
            var (method, status, left) = await c.QuerySingleAsync<(string, string, long)>("select method, status, amount_minor - refunded_minor from pay.sale where id = @id and merchant_id = @merchantId for update", new { id, merchantId });
            if (status != SaleState.Paid) throw DomainException.Conflict("illegal_transition", "Only a paid sale can be refunded.");
            var amount = request.AmountMinor ?? left;
            if (amount <= 0 || amount > left) throw DomainException.Invalid("refund_exceeds_captured", $"At most {left} can still be refunded.");
            await c.ExecuteAsync("""
                insert into pay.sale_refund (id, sale_id, merchant_id, amount_minor, reason, drawer_id, created_by) values (@Refund, @id, @merchantId, @amount, @reason, @Drawer, @Name);
                update pay.sale set refunded_minor = refunded_minor + @amount where id = @id
                """, new { Refund = Guid.CreateVersion7(), id, merchantId, amount, reason, Drawer = (request.FromDrawer ?? method == SaleMethod.Cash) ? await DrawerService.HoldAsync(c, merchantId) : null, by.Name });
            await Idempotency.CompleteAsync(c, merchantId, "sale-refund", key, 200, Json.Write(new { id }));
        });
    }

    /// <summary>Gives a payment that the shop's own server made a receipt, with its order reference as the only line.</summary>
    public Task WriteReceiptAsync(Actor by, Guid id) => db.InTransactionAsync(async c =>
    {
        var (reference, amount) = await c.QuerySingleOrDefaultAsync<(string?, long)>("select reference, amount_minor from pay.payment_intent where id = @id and merchant_id = @MerchantId for update", new { id, by.MerchantId });
        if (reference is null) throw DomainException.NotFound("Sale");
        if (await c.ExecuteScalarAsync<bool>("select exists (select 1 from pay.sale where id = @id)", new { id })) return;
        await InsertAsync(c, id, by, SaleMethod.Card, Collect.Now, amount, 0, null, null, [new SaleLine { Name = reference, UnitMinor = amount, Quantity = 1 }]);
    });

    // ---- The customer's side ----
    /// <summary>The shop a receipt belongs to, for whoever holds the receipt.</summary>
    public Task<(Guid Id, Guid MerchantId)> FindAsync(string token, CancellationToken ct) => token.Length != 22 ? Task.FromResult((Guid.Empty, Guid.Empty))
        : db.SingleOrDefaultAsync<(Guid, Guid)>("select id, merchant_id from pay.sale where token = @token", new { token }, ct);

    /// <summary>The customer pays from the link. Only the simulated card can do that: with a real provider, the card is entered on the provider's own page.</summary>
    public async Task PayByLinkAsync(string token, string? requestId)
    {
        provider.RequireEnabled();
        if (!provider.Sandbox) throw DomainException.Conflict("sandbox_only", "This installation cannot take a card from a link yet.");
        var (id, merchantId) = await FindAsync(token, default);
        if (id == Guid.Empty || (await RequireAsync(merchantId, id)) is not { Method: SaleMethod.Card, Collect: Collect.Link }) throw DomainException.NotFound("Sale");
        await ChargeAsync(new Actor("customer", Roles.Merchant, merchantId, requestId), id, capture: true);
    }

    // ---- Reading ----
    public Task<Sale?> ReadAsync(Guid merchantId, Guid id, CancellationToken ct = default) => db.SingleOrDefaultAsync<Sale>($"""
        {FromSale} where s.id = @id and s.merchant_id = @merchantId
        union all {FromPayment} where i.id = @id and i.merchant_id = @merchantId and not exists (select 1 from pay.sale s where s.id = i.id)
        """, new { id, merchantId }, ct);
    private async Task<Sale> RequireAsync(Guid merchantId, Guid id) => await ReadAsync(merchantId, id) ?? throw DomainException.NotFound("Sale");

    public Task<List<SaleLine>> LinesOfAsync(Sale sale, CancellationToken ct) => sale.Number is null ? Task.FromResult(new List<SaleLine> { new() { Name = sale.Name, UnitMinor = sale.AmountMinor, Quantity = 1 } })
        : db.QueryAsync<SaleLine>("select name, picture, unit_minor, quantity, product_id from pay.sale_line where sale_id = @Id order by line_no", new { sale.Id }, ct);

    public Task<List<SaleRefund>> RefundsOfAsync(Guid id, CancellationToken ct) => db.QueryAsync<SaleRefund>("""
        select id, amount_minor, 'SUCCEEDED' as status, reason, created_by, created_at from pay.sale_refund where sale_id = @id
        union all select id, amount_minor, status, reason, null, created_at from pay.refund where intent_id = @id order by created_at
        """, new { id }, ct);

    /// <summary>The newest first, whichever way they were paid, together with the payments that the shop's own server made.</summary>
    /// <param name="search">Part of what was sold, or the number of a receipt.</param>
    public Task<List<Sale>> ListAsync(Guid merchantId, string? state, string? search, Guid? before, int limit, CancellationToken ct)
    {
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        int? number = int.TryParse(search?.TrimStart('#'), out var n) ? n : null;
        var where = string.Join(" and ", new[] { "x.merchant_id = @merchantId", before is null ? null : "x.id < @before", state is null ? null : "x.state = @state",
            search is null ? null : "(position(lower(@search) in lower(x.name)) > 0 or x.number = @number)" }.Where(x => x is not null));
        return db.QueryAsync<Sale>($"""
            select * from ((select * from ({FromSale}) x where {where} order by x.id desc limit @limit)
                union all (select * from ({FromPayment} where not exists (select 1 from pay.sale s where s.id = i.id)) x where {where} order by x.id desc limit @limit)) y order by id desc limit @limit
            """, new { merchantId, state, search, number, before, limit }, ct);
    }

    // ---- The slip ----
    /// <summary>A photo of the customer's transfer slip, kept with the sale. A new one takes the place of the old one.</summary>
    public async Task AttachSlipAsync(Actor by, Guid id, byte[] content)
    {
        var type = ShopService.TypeOf(content);
        await db.InTransactionAsync(async c =>
        {
            if (await c.QuerySingleOrDefaultAsync<string>("select method from pay.sale where id = @id and merchant_id = @MerchantId for no key update", new { id, by.MerchantId }) is not SaleMethod.PromptPay)
                throw DomainException.Conflict("no_transfer", "Only a sale that was paid by transfer has a slip.");
            await ShopService.RequireRoomAsync(c, options, by.MerchantId!.Value, content.Length);
            await c.ExecuteAsync("""
                delete from pay.picture where sale_id = @id;
                insert into pay.picture (id, merchant_id, sale_id, content_type, content, created_by) values (@Slip, @MerchantId, @id, @type, @content, @Name)
                """, new { id, Slip = Guid.NewGuid(), by.MerchantId, type, content, by.Name });
            await Audit.WriteAsync(c, by, "sale.slip", $"sale:{id}", by.MerchantId);
        });
    }
    public Task<Picture?> SlipAsync(Guid merchantId, Guid id, CancellationToken ct) => db.SingleOrDefaultAsync<Picture>("select content_type, content from pay.picture where sale_id = @id and merchant_id = @merchantId", new { id, merchantId }, ct);
}
