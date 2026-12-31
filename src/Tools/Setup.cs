using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Tools;

public static class Setup
{
    /// <summary>Fee and demo receiver of each synthetic merchant. The bookshop's receiver always fails, to show the dead-letter list.</summary>
    private static readonly Dictionary<string, (string Id, int FeeBps, string Hook)> Merchants = new()
    {
        ["Mango Stall"] = ("01900000-0000-7000-8000-00000000a001", 300, "/sink/mango"),
        ["Noodle Bar"] = ("01900000-0000-7000-8000-00000000a002", 250, "/sink/noodle"),
        ["Quiet Bookshop"] = ("01900000-0000-7000-8000-00000000a003", 275, "/sink/bookshop?fail=1"),
    };

    /// <summary>What a demo merchant may owe us: 5,000 baht.</summary>
    private const long DemoLimit = 500_000;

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
        foreach (var (name, m) in Merchants)
            if (await db.SingleOrDefaultAsync<Guid?>("select id from pay.merchant where id = @Id", new { Id = Guid.Parse(m.Id) }) is null)
                await access.CreateMerchantAsync(Actor.System, name, m.FeeBps, new Uri(sink, m.Hook).ToString(), Guid.Parse(m.Id), DemoLimit);
        // Installations from before ADR 0008 have no limit yet. One that a person has set stays.
        await db.ExecuteAsync("""
            update pay.merchant m set receivable_limit_minor = @DemoLimit where id = any(@Ids) and receivable_limit_minor = 0
              and not exists (select 1 from ops.audit a where a.resource = 'merchant:' || m.id and a.action = 'merchant.receivable_limit')
            """, new { DemoLimit, Ids = Merchants.Values.Select(m => Guid.Parse(m.Id)).ToArray() });

        // Demo sign-ins come from the environment. Re-running with new values replaces the old keys. This needs the owner role: the application cannot rewrite key hashes.
        await using var c = new NpgsqlConnection(owner);
        await c.OpenAsync();
        foreach (var p in lab.Personas)
        {
            await using var tx = await c.BeginTransactionAsync();
            await c.ExecuteAsync("delete from pay.api_key where prefix = @Prefix", new { Prefix = p.Token.Split('_')[1] }, tx);
            await AccessService.IssueAsync(c, p.Role, p.Role == Roles.Merchant ? Guid.Parse(Merchants[p.Name].Id) : null, p.Name, p.Token);
            await tx.CommitAsync();
        }
        Console.WriteLine($"Demo merchants: {Merchants.Count}, sign-ins: {lab.Personas.Length}");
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
