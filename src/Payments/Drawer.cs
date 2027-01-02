using Dapper;
using Npgsql;
using Pse.Shared;

namespace Pse.Payments;

public sealed record OpenDrawerRequest(long OpeningMinor);
/// <param name="AmountMinor">Above zero: put in, for example change from the bank. Below zero: taken out, for example to pay for ice.</param>
public sealed record DrawerMoveRequest(long AmountMinor, string Note);
public sealed record CloseDrawerRequest(long CountedMinor, string? Note = null);

/// <summary>Cash that was put in or taken out for something that is not a sale.</summary>
public sealed class DrawerMove { public long AmountMinor { get; init; } public string Note { get; init; } = ""; public string CreatedBy { get; init; } = ""; public DateTime CreatedAt { get; init; } }

/// <summary>One shift of the cash drawer: what was in it, what should be in it, and what somebody counted.</summary>
public sealed class Drawer
{
    public Guid Id { get; init; }
    public string OpenedBy { get; init; } = "";
    public DateTime OpenedAt { get; init; }
    public long OpeningMinor { get; init; }
    public long SalesMinor { get; init; }
    public long RefundsMinor { get; init; }
    public long MovesMinor { get; init; }
    /// <summary>Each of them, because a drawer that adds up still says nothing about who took what out of it.</summary>
    public IReadOnlyList<DrawerMove> Moves { get; set; } = [];
    /// <summary>Null for a cashier until the drawer is closed: whoever counts should count, and not type in what the screen says.</summary>
    public long? ExpectedMinor { get; init; }
    public long? CountedMinor { get; init; }
    public string? ClosedBy { get; init; }
    public DateTime? ClosedAt { get; init; }
    public string? Note { get; init; }
}

/// <summary>
/// Counting the cash at the end of the day. Using it is up to the shop: without an open drawer, sales work the same.
/// A cash sale names its drawer and holds it while it is written, so closing waits for it and no sale falls between two shifts.
/// </summary>
public sealed class DrawerService(Db db)
{
    private const string Read = """
        select d.*, coalesce(s.total, 0)::bigint as sales_minor, coalesce(r.total, 0)::bigint as refunds_minor, coalesce(m.total, 0)::bigint as moves_minor,
               coalesce(d.closing_minor, d.opening_minor + coalesce(s.total, 0) - coalesce(r.total, 0) + coalesce(m.total, 0))::bigint as expected_minor
        from pay.drawer d
        left join lateral (select sum(amount_minor) as total from pay.sale where drawer_id = d.id) s on true
        left join lateral (select sum(amount_minor) as total from pay.sale_refund where drawer_id = d.id) r on true
        left join lateral (select sum(amount_minor) as total from pay.drawer_move where drawer_id = d.id) m on true
        """;

    /// <returns>The drawer that is open now, or null.</returns>
    public async Task<Drawer?> CurrentAsync(Actor who, CancellationToken ct = default)
    {
        var d = await db.SingleOrDefaultAsync<Drawer>($"{Read} where d.merchant_id = @MerchantId and d.closed_at is null", new { who.MerchantId }, ct);
        if (d is null) return null;
        await db.InTransactionAsync(c => AddMovesAsync(c, [d]));
        return who.Role != Roles.Cashier ? d : new Drawer { Id = d.Id, OpenedBy = d.OpenedBy, OpenedAt = d.OpenedAt, OpeningMinor = d.OpeningMinor, Moves = d.Moves };
    }

    public async Task<List<Drawer>> HistoryAsync(Guid merchantId, CancellationToken ct)
    {
        var closed = await db.QueryAsync<Drawer>($"{Read} where d.merchant_id = @merchantId and d.closed_at is not null order by d.closed_at desc limit 60", new { merchantId }, ct);
        await db.InTransactionAsync(c => AddMovesAsync(c, closed));
        return closed;
    }

    private static async Task AddMovesAsync(NpgsqlConnection c, IReadOnlyCollection<Drawer> drawers)
    {
        var moves = (await c.QueryAsync<Guid, DrawerMove, (Guid Drawer, DrawerMove Move)>("select drawer_id, amount_minor, note, created_by, created_at from pay.drawer_move where drawer_id = any(@Ids) order by created_at, id", (d, m) => (d, m), new { Ids = drawers.Select(d => d.Id).ToArray() }, splitOn: "amount_minor")).ToLookup(m => m.Drawer, m => m.Move);
        foreach (var d in drawers) d.Moves = [.. moves[d.Id]];
    }

    public async Task<Drawer> OpenAsync(Actor by, OpenDrawerRequest request)
    {
        Require(request.OpeningMinor);
        try { await db.ExecuteAsync("insert into pay.drawer (id, merchant_id, opened_by, opening_minor) values (@Id, @MerchantId, @Name, @OpeningMinor)", new { Id = Guid.CreateVersion7(), by.MerchantId, by.Name, request.OpeningMinor }); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { throw DomainException.Conflict("drawer_open", "The drawer is open already. Count and close it first."); }
        return (await CurrentAsync(by))!;
    }

    public async Task<Drawer> MoveAsync(Actor by, string key, DrawerMoveRequest request)
    {
        if (request.AmountMinor == 0) throw DomainException.Invalid("invalid_amount", "amount_minor cannot be zero.");
        Require(Math.Abs(request.AmountMinor));
        var note = ShopService.Text(request.Note, 200, "note") ?? throw DomainException.Invalid("reason_required", "Say what it was for.");
        await db.InTransactionAsync(async c =>
        {
            var (merchantId, id) = (by.MerchantId!.Value, Guid.CreateVersion7());
            if (await Idempotency.BeginAsync(c, merchantId, "drawer-move", key, Idempotency.Hash("drawer-move", Guid.Empty, request), id) is not null) return;
            var drawer = await HoldAsync(c, merchantId) ?? throw NotOpen();
            await c.ExecuteAsync("insert into pay.drawer_move (id, drawer_id, amount_minor, note, created_by) values (@id, @drawer, @AmountMinor, @note, @Name)", new { id, drawer, request.AmountMinor, note, by.Name });
            await Idempotency.CompleteAsync(c, merchantId, "drawer-move", key, 200, Json.Write(new { id }));
        });
        return (await CurrentAsync(by))!;
    }

    public async Task<Drawer> CloseAsync(Actor by, CloseDrawerRequest request)
    {
        Require(request.CountedMinor);
        var note = ShopService.Text(request.Note, 200, "note");
        return await db.InTransactionAsync(async c =>
        {
            // Waits for sales that are being written and keeps new ones out of this drawer.
            var id = await c.QuerySingleOrDefaultAsync<Guid?>("select id from pay.drawer where merchant_id = @MerchantId and closed_at is null for update", new { by.MerchantId }) ?? throw NotOpen();
            var expected = (await c.QuerySingleAsync<Drawer>($"{Read} where d.id = @id", new { id })).ExpectedMinor;
            await c.ExecuteAsync("update pay.drawer set closing_minor = @expected, counted_minor = @CountedMinor, closed_by = @Name, closed_at = clock_timestamp(), note = @note where id = @id", new { id, expected, request.CountedMinor, by.Name, note });
            await Audit.WriteAsync(c, by, "drawer.close", $"drawer:{id}", by.MerchantId, details: new { expected, counted = request.CountedMinor });
            var closed = await c.QuerySingleAsync<Drawer>($"{Read} where d.id = @id", new { id });
            await AddMovesAsync(c, [closed]);
            return closed;
        });
    }

    /// <summary>The open drawer, which stays open until this transaction ends. Many sales can hold it at the same time.</summary>
    internal static Task<Guid?> HoldAsync(NpgsqlConnection c, Guid merchantId) => c.QuerySingleOrDefaultAsync<Guid?>("select id from pay.drawer where merchant_id = @merchantId and closed_at is null for share", new { merchantId });

    private static DomainException NotOpen() => DomainException.Conflict("drawer_closed", "The drawer is not open.");
    private static void Require(long amount) { if (amount is < 0 or > PaymentService.MaxAmountMinor) throw DomainException.Invalid("invalid_amount", $"The amount must be from 0 to {PaymentService.MaxAmountMinor}."); }
}
