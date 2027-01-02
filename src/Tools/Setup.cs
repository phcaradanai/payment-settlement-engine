using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Tools;

public static class Setup
{
    public static async Task<int> MigrateAsync(Lab lab)
    {
        Console.WriteLine($"Migrations applied: {await Migrator.MigrateAsync(lab.Need("Tools:OwnerConnection"), lab.Need("Tools:AppPassword"))}");
        return 0;
    }

    public static async Task<int> RunAsync(Lab lab)
    {
        await MigrateAsync(lab);
        var owner = lab.Need("Tools:OwnerConnection");
        await using var db = Db.Create(lab.Need("Database:ConnectionString"));
        var sink = new Uri(lab.Need("Provider:BaseUrl"));
        var access = new AccessService(db, new NotificationOptions { AllowedHosts = [$"{sink.Host}:{sink.Port}"] }, new AccessOptions());
        foreach (var shop in Catalog.Shops)
        {
            if (await db.SingleOrDefaultAsync<Guid?>("select id from pay.merchant where id = @Id", new { shop.Id }) is null)
                await access.CreateMerchantAsync(Actor.System, shop.Name, shop.FeeBps, new Uri(sink, shop.Hook).ToString(), shop.Id, Catalog.Limit, shop.Category);
            // Installations from before ADR 0008 have no limit yet, and those from before ADR 0011 no kind of shop. What a person has set stays.
            await db.ExecuteAsync("""
                update pay.merchant m set receivable_limit_minor = @Limit where id = @Id and receivable_limit_minor = 0 and not exists (select 1 from ops.audit a where a.resource = 'merchant:' || m.id and a.action = 'merchant.receivable_limit');
                update pay.merchant m set category = @Category, address = @Address, promptpay_id = @PromptPay, receipt_note = 'ขอบคุณค่ะ Thank you'
                    where id = @Id and category in ('other', @Category) and address is null and promptpay_id is null and not exists (select 1 from ops.audit a where a.resource = 'merchant:' || m.id and a.action = 'shop.change');
                """, new { shop.Id, shop.Category, shop.Address, Catalog.Limit, Catalog.PromptPay });
            await db.ExecuteAsync("""
                insert into pay.product (id, merchant_id, name, price_minor, picture, position)
                select x.id, @Id, x.name, x.price, 'art:' || x.art, x.n from unnest(@Ids, @Names, @Prices, @Arts) with ordinality as x(id, name, price, art, n) where not exists (select 1 from pay.product where merchant_id = @Id)
                """, new { shop.Id, Ids = shop.Products.Select(_ => Guid.CreateVersion7()).ToArray(), Names = shop.Products.Select(p => p.Name).ToArray(), Prices = shop.Products.Select(p => p.Baht * 100L).ToArray(), Arts = shop.Products.Select(p => p.Art).ToArray() });
        }

        // Demo sign-ins come from the environment. Re-running with new values replaces the old keys. This needs the owner role: the application cannot rewrite key hashes.
        await using var c = new NpgsqlConnection(owner);
        await c.OpenAsync();
        foreach (var p in lab.Personas)
        {
            await using var tx = await c.BeginTransactionAsync();
            await c.ExecuteAsync("delete from pay.api_key where prefix = @Prefix", new { Prefix = p.Token.Split('_')[1] }, tx);
            await AccessService.IssueAsync(c, p.Role, p.Role == Roles.Merchant ? Catalog.Shops.Single(s => s.Name == p.Name).Id : null, p.Name, p.Token);
            await tx.CommitAsync();
        }
        Console.WriteLine($"Demo shops: {Catalog.Shops.Length}, sign-ins: {lab.Personas.Length}");
        return 0;
    }

    /// <summary>shop-password --login somchai</summary>
    public static async Task<int> ShopPasswordAsync(Lab lab)
    {
        await using var db = Db.Create(lab.Need("Database:ConnectionString"));
        var accounts = new ShopAccounts(db, new ShopOptions(), new AccessService(db, new NotificationOptions(), new AccessOptions()));
        if (await accounts.ResetPasswordAsync(lab.Need("login")) is not { } password) { Console.Error.WriteLine("Nobody signs in with this name."); return 1; }
        Console.WriteLine($"New password: {password}");
        Console.WriteLine("Change it after signing in, under Settings.");
        return 0;
    }

    public static async Task<int> VerifyAsync(Lab lab)
    {
        await using var db = Db.Create(lab.Need("Database:ConnectionString"));
        await using var c = await db.OpenAsync();
        var results = await Invariants.VerifyAsync(c);
        foreach (var r in results) Console.WriteLine($"{(r.Violations == 0 ? "ok    " : "BROKEN")} {r.Check}{(r.Violations == 0 ? "" : $": {r.Violations}, e.g. {r.Sample}")}");
        var size = await c.QuerySingleAsync<(long Journals, long Postings, long Payments)>("select (select count(*) from ledger.journal), (select count(*) from ledger.posting), (select count(*) from pay.payment_intent)");
        var broken = results.Count(r => r.Violations > 0);
        Console.WriteLine($"{results.Count - broken} of {results.Count} checks passed over {size.Journals} journals, {size.Postings} postings, {size.Payments} payments");
        // Two databases with the same digest hold the same journals and the same balances.
        var digest = await c.ExecuteScalarAsync<string>("""
            select md5(coalesce((select string_agg(a.code || ':' || b.debit_minor || ':' || b.credit_minor, ',' order by a.code) from ledger.account a join ledger.account_balance b on b.account_id = a.id), '')
                    || coalesce((select string_agg(business_event_id, ',' order by seq) from ledger.journal), ''))
            """, commandTimeout: 120);
        Console.WriteLine($"Ledger digest {digest}");
        return broken == 0 ? 0 : 1;
    }
}
