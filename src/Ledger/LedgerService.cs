using Dapper;
using Npgsql;
using Pse.Shared;

namespace Pse.Ledger;

public enum Side { Debit, Credit }

public sealed record Posting(Guid AccountId, Side Side, long AmountMinor)
{
    public static Posting Debit(Guid account, long amount) => new(account, Side.Debit, amount);
    public static Posting Credit(Guid account, long amount) => new(account, Side.Credit, amount);
}

public sealed record JournalLinks(Guid? IntentId = null, Guid? RefundId = null, Guid? BatchId = null, Guid? RunId = null, Guid? AdjustmentId = null);

public sealed record PostResult(Guid JournalId, bool Created);

public static class PlatformAccounts
{
    public static readonly Guid ProviderClearing = new("00000000-0000-0000-0000-000000000001");
    public static readonly Guid BankClearing = new("00000000-0000-0000-0000-000000000002");
    public static readonly Guid FeeRevenue = new("00000000-0000-0000-0000-000000000003");
}

public static class LedgerService
{
    public const string Currency = "THB";

    /// <summary>
    /// Posts one balanced journal in the caller's transaction. Zero-amount lines are dropped (a fee can round to zero);
    /// everything else is checked here for a clear error and again by the database, which is the real guard.
    /// </summary>
    public static async Task<PostResult> PostAsync(NpgsqlConnection c, string businessEventId, string purpose, IEnumerable<Posting> postings, JournalLinks links, string currency = Currency)
    {
        var lines = Validate(postings);
        var json = Json.Write(lines.Select(p => new { p.AccountId, Side = p.Side == Side.Debit ? "D" : "C", p.AmountMinor }));
        var row = await c.QuerySingleAsync<(Guid Id, bool Created)>("""
            select journal_id, created from ledger.post_journal(@businessEventId, @purpose, @currency, @json::jsonb,
                @IntentId, @RefundId, @BatchId, @RunId, @AdjustmentId)
            """, new { businessEventId, purpose, currency, json, links.IntentId, links.RefundId, links.BatchId, links.RunId, links.AdjustmentId });
        return new PostResult(row.Id, row.Created);
    }

    public static List<Posting> Validate(IEnumerable<Posting> postings)
    {
        var lines = postings.Where(p => p.AmountMinor != 0).ToList();
        if (lines.Any(p => p.AmountMinor < 0)) throw new ArgumentException("A posting amount cannot be negative; swap the side instead.");
        if (lines.Count < 2) throw new ArgumentException("A journal needs at least two postings.");
        // Checked arithmetic: an overflow throws instead of wrapping into a balanced-looking total.
        var debit = checked(lines.Where(p => p.Side == Side.Debit).Sum(p => p.AmountMinor));
        var credit = checked(lines.Where(p => p.Side == Side.Credit).Sum(p => p.AmountMinor));
        if (debit != credit) throw new ArgumentException($"Debits {debit} do not equal credits {credit}.");
        return lines;
    }

    public static async Task<Guid> OpenMerchantAccountAsync(NpgsqlConnection c, Guid merchantId, string currency = Currency)
    {
        var id = Guid.CreateVersion7();
        await c.ExecuteAsync("""
            insert into ledger.account (id, code, type, normal_side, currency, merchant_id, allow_negative)
            values (@id, @Code, 'MERCHANT_PAYABLE', 'C', @currency, @merchantId, false)
            """, new { id, Code = $"merchant_payable:{merchantId}:{currency}", currency, merchantId });
        return id;
    }

    public static Task<Guid> MerchantAccountAsync(NpgsqlConnection c, Guid merchantId, string currency = Currency) =>
        c.QuerySingleAsync<Guid>("select id from ledger.account where merchant_id = @merchantId and currency = @currency", new { merchantId, currency });
}

public sealed record InvariantResult(string Check, long Violations, string? Sample);

public static class Invariants
{
    public static async Task<List<InvariantResult>> VerifyAsync(NpgsqlConnection c, CancellationToken ct = default) =>
        (await c.QueryAsync<(string, long, string?)>(new CommandDefinition("select check_name, violations, sample from ops.verify_invariants()", commandTimeout: 300, cancellationToken: ct)))
            .Select(r => new InvariantResult(r.Item1, r.Item2, r.Item3)).ToList();
}
