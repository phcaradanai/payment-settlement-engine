using System.Data;
using System.Diagnostics;
using Dapper;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Composition;

/// <param name="CheckedAt">When the check began. It saw every journal posted before that.</param>
public sealed record LedgerStatus(DateTime CheckedAt, int TookMs, long DebitMinor, long CreditMinor, IReadOnlyList<InvariantResult> Checks);

/// <summary>
/// The full check reads the whole ledger, and every open console wants to show its result. It runs once and they share the answer.
/// </summary>
public sealed class LedgerCheck(Db db)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile LedgerStatus? last;

    /// <param name="now">Never answers with a check that began before this call.</param>
    public async Task<LedgerStatus> ReadAsync(bool now, CancellationToken ct)
    {
        var asked = DateTime.UtcNow;
        bool Usable(LedgerStatus s) => now ? s.CheckedAt >= asked : DateTime.UtcNow - s.CheckedAt < Lifetime(s);
        if (last is { } known && Usable(known)) return known;
        await gate.WaitAsync(ct);
        try
        {
            // While this call waited, another one may have done the work.
            if (last is { } fresh && Usable(fresh)) return fresh;
            var (began, watch) = (DateTime.UtcNow, Stopwatch.StartNew());
            await using var c = await db.OpenAsync(ct);
            // One snapshot, so the totals belong to the ledger that was checked.
            await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var checks = await Invariants.VerifyAsync(c, ct);
            var (debit, credit) = await c.QuerySingleAsync<(long, long)>(new CommandDefinition(
                "select coalesce(sum(debit_minor), 0)::bigint, coalesce(sum(credit_minor), 0)::bigint from ledger.account_balance", cancellationToken: ct));
            return last = new LedgerStatus(began, (int)watch.ElapsedMilliseconds, debit, credit, checks);
        }
        finally { gate.Release(); }
    }

    /// <summary>Grows with the ledger: looking at the console never keeps the database busy for more than a twentieth of the time.</summary>
    private static TimeSpan Lifetime(LedgerStatus s) => TimeSpan.FromMilliseconds(Math.Max(10_000, 20L * s.TookMs));
}
