using System.Globalization;
using System.Text;
using Pse.Shared;

namespace Pse.Payments;

public sealed class SalesDay
{
    public DateOnly Day { get; init; }
    public int Sales { get; init; }
    public long CashMinor { get; init; }
    public long PromptpayMinor { get; init; }
    public long CardMinor { get; init; }
    /// <summary>Money given back on this day, whenever it was paid.</summary>
    public long RefundedMinor { get; init; }
}
/// <summary>What a product brought in: its part of what customers paid, after discounts and without what was given back.</summary>
public sealed class BestSeller { public string Name { get; init; } = ""; public string? Picture { get; init; } public long Quantity { get; init; } public long AmountMinor { get; init; } }
/// <summary>What still needs a person: transfers nobody has confirmed, amounts that are only held on a card, and payments the provider has not answered.</summary>
public sealed class OpenSales { public int Transfers { get; init; } public long TransfersMinor { get; init; } public int Held { get; init; } public long HeldMinor { get; init; } public int Checking { get; init; } }
/// <param name="From">The first day, in the time zone of the shop.</param>
/// <param name="CardFeesMinor">What the platform kept of the card payments of these days, less what it gave back.</param>
public sealed record SalesSummary(DateOnly From, DateOnly To, DateOnly Today, IReadOnlyList<SalesDay> Days, IReadOnlyList<BestSeller> BestSellers, long CardFeesMinor, OpenSales Open);

/// <summary>What a shop took in, day by day. A sale counts on the day it was paid and not on the day it was typed in.</summary>
public sealed class ShopReport(Db db, ShopOptions options)
{
    public const int MaxDays = 370;

    public async Task<SalesSummary> ReadAsync(Guid merchantId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (first, last, today) = await RangeAsync(from, to, ct);
        var args = new { merchantId, first, last, options.TimeZone };
        const string range = "between ((@first::date)::timestamp at time zone @TimeZone) and ((@last::date + 1)::timestamp at time zone @TimeZone) - interval '1 microsecond'";
        var days = await db.QueryAsync<SalesDay>($"""
            with paid as (
                select (paid_at at time zone @TimeZone)::date as day, method, amount_minor as amount from pay.sale where merchant_id = @merchantId and status = 'PAID' and paid_at {range}
                union all select (captured_at at time zone @TimeZone)::date, 'CARD', captured_minor from pay.payment_intent where merchant_id = @merchantId and captured_at {range}),
            back as (
                select (created_at at time zone @TimeZone)::date as day, amount_minor as amount from pay.sale_refund where merchant_id = @merchantId and created_at {range}
                union all select (completed_at at time zone @TimeZone)::date, amount_minor from pay.refund where merchant_id = @merchantId and status = 'SUCCEEDED' and completed_at {range})
            select d::date as day, coalesce(p.sales, 0)::int as sales, coalesce(p.cash, 0)::bigint as cash_minor, coalesce(p.promptpay, 0)::bigint as promptpay_minor, coalesce(p.card, 0)::bigint as card_minor, coalesce(b.back, 0)::bigint as refunded_minor
            from generate_series(@first::date, @last::date, interval '1 day') d
            left join (select day, count(*) as sales, sum(amount) filter (where method = 'CASH') as cash, sum(amount) filter (where method = 'PROMPTPAY') as promptpay, sum(amount) filter (where method = 'CARD') as card from paid group by day) p on p.day = d::date
            left join (select day, sum(amount) as back from back group by day) b on b.day = d::date order by d
            """, args, ct);
        var best = await db.QueryAsync<BestSeller>($"""
            select (array_agg(l.name order by s.id desc))[1] as name, (array_agg(l.picture order by s.id desc))[1] as picture, sum(l.quantity)::bigint as quantity,
                   round(sum(l.quantity * l.unit_minor * (coalesce(i.captured_minor, s.amount_minor) - coalesce(i.refunded_minor, s.refunded_minor))::numeric / (s.amount_minor + s.discount_minor)))::bigint as amount_minor
            from pay.sale s join pay.sale_line l on l.sale_id = s.id left join pay.payment_intent i on i.id = s.payment_id
            where s.merchant_id = @merchantId and coalesce(s.paid_at, i.captured_at) {range} and coalesce(i.captured_minor, s.amount_minor) > coalesce(i.refunded_minor, s.refunded_minor)
            group by coalesce(l.product_id::text, lower(l.name)) order by amount_minor desc, name limit 8
            """, args, ct);
        var fees = await db.SingleOrDefaultAsync<long>($"""
            select (coalesce((select sum(fee_minor) from pay.payment_intent where merchant_id = @merchantId and captured_at {range}), 0)
                  - coalesce((select sum(fee_reversal_minor) from pay.refund where merchant_id = @merchantId and status = 'SUCCEEDED' and completed_at {range}), 0))::bigint
            """, args, ct);
        var open = await db.SingleOrDefaultAsync<OpenSales>("""
            select t.n as transfers, t.amount as transfers_minor, c.held, c.held_minor, c.checking from
                (select count(*)::int as n, coalesce(sum(amount_minor), 0)::bigint as amount from pay.sale where merchant_id = @merchantId and status = 'OPEN') t,
                (select count(*) filter (where status = 'AUTHORIZED')::int as held, coalesce(sum(authorized_minor) filter (where status = 'AUTHORIZED'), 0)::bigint as held_minor,
                        count(*) filter (where status in ('AUTH_PENDING', 'CAPTURE_PENDING', 'VOID_PENDING'))::int as checking
                   from pay.payment_intent where merchant_id = @merchantId and status in ('AUTHORIZED', 'AUTH_PENDING', 'CAPTURE_PENDING', 'VOID_PENDING')) c
            """, new { merchantId }, ct);
        return new SalesSummary(first, last, today, days, best, fees, open!);
    }

    /// <summary>Every sale that was paid in these days, for a spreadsheet or whoever does the books.</summary>
    public async Task<string> CsvAsync(Guid merchantId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (first, last, _) = await RangeAsync(from, to, ct);
        var rows = await db.QueryAsync<(int? Number, string At, string Items, string Method, long Amount, long Refunded, long Fee, string? SoldBy, string? Note)>("""
            select s.number, to_char(coalesce(s.paid_at, i.captured_at) at time zone @TimeZone, 'YYYY-MM-DD HH24:MI:SS'), (select string_agg(l.quantity || ' x ' || l.name, ', ' order by l.line_no) from pay.sale_line l where l.sale_id = s.id),
                   s.method, coalesce(i.captured_minor, s.amount_minor), coalesce(i.refunded_minor, s.refunded_minor), coalesce(i.fee_minor - i.fee_reversed_minor, 0), s.sold_by, s.note
            from pay.sale s left join pay.payment_intent i on i.id = s.payment_id
            where s.merchant_id = @merchantId and coalesce(s.paid_at, i.captured_at) >= @first::date::timestamp at time zone @TimeZone and coalesce(s.paid_at, i.captured_at) < (@last::date + 1)::timestamp at time zone @TimeZone
            union all
            select null, to_char(i.captured_at at time zone @TimeZone, 'YYYY-MM-DD HH24:MI:SS'), i.reference, 'CARD', i.captured_minor, i.refunded_minor, i.fee_minor - i.fee_reversed_minor, null, null from pay.payment_intent i
            where i.merchant_id = @merchantId and i.captured_at >= @first::date::timestamp at time zone @TimeZone and i.captured_at < (@last::date + 1)::timestamp at time zone @TimeZone and not exists (select 1 from pay.sale s where s.id = i.id)
            order by 2, 1
            """, new { merchantId, first, last, options.TimeZone }, ct);
        var csv = new StringBuilder("\uFEFFreceipt,paid_at,items,method,amount,refunded,fee,sold_by,note\r\n"); // Without the mark in front, Excel reads Thai as noise.
        foreach (var r in rows)
            csv.Append(CultureInfo.InvariantCulture, $"{r.Number},{r.At},{Cell(r.Items)},{r.Method},{Baht(r.Amount)},{Baht(r.Refunded)},{Baht(r.Fee)},{Cell(r.SoldBy)},{Cell(r.Note)}\r\n");
        return csv.ToString();
    }

    private async Task<(DateOnly First, DateOnly Last, DateOnly Today)> RangeAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var today = await db.SingleOrDefaultAsync<DateOnly>("select (now() at time zone @TimeZone)::date", new { options.TimeZone }, ct);
        var last = to ?? today;
        var first = from ?? last;
        if (first > last || last.DayNumber - first.DayNumber >= MaxDays) throw DomainException.Invalid("invalid_range", $"Ask for 1 to {MaxDays} days, with from before to.");
        return (first, last, today);
    }

    private static string Baht(long minor) => string.Create(CultureInfo.InvariantCulture, $"{minor / 100}.{minor % 100:00}");

    /// <summary>Text that starts like a formula would be run by the spreadsheet, and a customer's order note must not do that.</summary>
    internal static string Cell(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var safe = text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;
        return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
