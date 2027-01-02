using Dapper;
using Npgsql;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Tools;

/// <summary>
/// The past four weeks of the demo shops, so that their figures are not empty: cash and transfers only. They never touch the ledger, so nothing in the
/// books is dated back. Every row still goes through the rules of the database, and `verify` checks them like any other sale.
/// </summary>
public static class History
{
    private static readonly string[] Sellers = ["Noi", "Ton", "Fah"];

    public static async Task<int> WriteAsync(string database, Random random)
    {
        await using var db = Db.Create(database);
        await using var c = await db.OpenAsync();
        var (written, today) = (0, DateTime.UtcNow.AddHours(7).Date); // The market street is in Bangkok.
        foreach (var shop in Catalog.Shops)
        {
            if (await c.ExecuteScalarAsync<bool>("select exists (select 1 from pay.sale where merchant_id = @Id)", new { shop.Id })) continue;
            var products = (await c.QueryAsync<Product>("select id, name, price_minor, picture, position from pay.product where merchant_id = @Id and active order by position", new { shop.Id })).AsList();
            if (products.Count == 0) continue;
            var sales = new List<(DateTime At, bool Cash, (Product Product, int Quantity)[] Lines)>();
            for (var day = today.AddDays(-28); day < today; day = day.AddDays(1))
            {
                var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                var customers = (int)(shop.Busy * (weekend ? 1.35 : 1.0) * (0.75 + random.NextDouble() * 0.5));
                for (var i = 0; i < customers; i++)
                {
                    // Open from eight to eight, and fullest around noon.
                    var minute = (random.Next(720) + random.Next(720)) / 2;
                    // What stands first sells most.
                    var lines = Enumerable.Range(0, random.Next(1, 4)).Select(_ => products[Math.Min(random.Next(products.Count), random.Next(products.Count))]).DistinctBy(p => p.Id).Select(p => (p, p.PriceMinor > 20_000 ? 1 : random.Next(1, 4))).ToArray();
                    sales.Add((DateTime.SpecifyKind(day.AddMinutes(480 + minute).AddSeconds(random.Next(60)).AddHours(-7), DateTimeKind.Utc), random.Next(100) < 45, lines));
                }
            }
            await WriteAsync(c, shop, [.. sales.OrderBy(s => s.At)], random);
            written += sales.Count;
        }
        return written;
    }

    private static async Task WriteAsync(NpgsqlConnection c, DemoShop shop, (DateTime At, bool Cash, (Product Product, int Quantity)[] Lines)[] sales, Random random)
    {
        var rows = sales.Select((s, i) =>
        {
            var total = s.Lines.Sum(l => l.Product.PriceMinor * l.Quantity);
            return (Id: Guid.CreateVersion7(s.At), Number: i + 1, Token: SaleService.NewToken(), s.At, s.Cash, Total: total, Given: s.Cash ? (total + 9_999) / 10_000 * 10_000 : (long?)null, By: Sellers[random.Next(Sellers.Length)], s.Lines);
        }).ToArray();
        await using var tx = await c.BeginTransactionAsync();
        await c.ExecuteAsync("""
            insert into pay.sale (id, merchant_id, number, token, method, status, amount_minor, cash_received_minor, sold_by, created_at, paid_at, paid_by)
            select x.id, @Shop, x.number, x.token, x.method, 'PAID', x.amount, x.given, x.who, x.at, x.at, x.who
            from unnest(@Ids, @Numbers, @Tokens, @Methods, @Amounts, @Given, @Who, @At) as x(id, number, token, method, amount, given, who, at);
            insert into pay.sale_counter (merchant_id, last) values (@Shop, @Last);
            """, new
        {
            Shop = shop.Id, Last = rows.Length, Ids = rows.Select(r => r.Id).ToArray(), Numbers = rows.Select(r => r.Number).ToArray(), Tokens = rows.Select(r => r.Token).ToArray(), Methods = rows.Select(r => r.Cash ? SaleMethod.Cash : SaleMethod.PromptPay).ToArray(),
            Amounts = rows.Select(r => r.Total).ToArray(), Given = rows.Select(r => r.Given).ToArray(), Who = rows.Select(r => r.By).ToArray(), At = rows.Select(r => r.At).ToArray(),
        }, tx);
        var lines = rows.SelectMany(r => r.Lines.Select((l, i) => (r.Id, Line: i + 1, l.Product, l.Quantity))).ToArray();
        await c.ExecuteAsync("""
            insert into pay.sale_line (sale_id, line_no, product_id, name, picture, unit_minor, quantity)
            select * from unnest(@Sales, @Lines, @Products, @Names, @Pictures, @Units, @Quantities)
            """, new
        {
            Sales = lines.Select(l => l.Id).ToArray(), Lines = lines.Select(l => l.Line).ToArray(), Products = lines.Select(l => l.Product.Id).ToArray(), Names = lines.Select(l => l.Product.Name).ToArray(),
            Pictures = lines.Select(l => l.Product.Picture).ToArray(), Units = lines.Select(l => l.Product.PriceMinor).ToArray(), Quantities = lines.Select(l => l.Quantity).ToArray(),
        }, tx);
        await tx.CommitAsync();
    }
}
