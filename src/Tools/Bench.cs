using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dapper;
using Npgsql;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Tools;

/// <summary>Everything the load test needs besides k6 itself. Reads the database directly because it measures the system from the outside.</summary>
public static class Bench
{
    /// <summary>Creates merchants with a fresh key each and writes the keys where k6 reads them (out/ is never committed).</summary>
    public static async Task<int> SeedAsync(Lab lab)
    {
        var wanted = lab.Number("merchants", 1000);
        await using var db = Db.Create(lab.Need("Database:ConnectionString"));
        var access = new AccessService(db, new NotificationOptions(), new AccessOptions());
        var have = await db.QueryAsync<Guid>("select id from pay.merchant where name like 'Bench merchant %' order by name limit @wanted", new { wanted });
        await Parallel.ForAsync(have.Count, wanted, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) => await access.CreateMerchantAsync(Actor.System, $"Bench merchant {i + 1:D4}", 250 + i % 100, null));
        have = await db.QueryAsync<Guid>("select id from pay.merchant where name like 'Bench merchant %' order by name limit @wanted", new { wanted });
        var tokens = new string[have.Count];
        await Parallel.ForAsync(0, have.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) => tokens[i] = (await db.InTransactionAsync(c => AccessService.IssueAsync(c, Roles.Merchant, have[i], "bench"))).Token);
        await File.WriteAllTextAsync(Path.Combine(lab.OutDirectory("bench"), "keys.json"), Json.Write(tokens));
        Console.WriteLine($"{have.Count} bench merchants ready");
        return 0;
    }

    /// <summary>
    /// Five times a second: sessions waiting for a row lock, unresolved provider calls and unpublished events.
    /// Average waiting sessions equals seconds of lock waiting per second of wall clock.
    /// </summary>
    public static async Task<int> SampleAsync(Lab lab)
    {
        var (seconds, name) = (lab.Number("seconds", 60), lab.Need("name"));
        await using var c = new NpgsqlConnection(lab.Need("Tools:OwnerConnection"));
        await c.OpenAsync();
        var csv = new StringBuilder("ms,lock_waiters,active_sessions,unresolved_attempts,oldest_unresolved_s,outbox_backlog,outbox_oldest_s,journals\n");
        var watch = Stopwatch.StartNew();
        var before = await JournalsAsync(c);
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            var due = watch.ElapsedMilliseconds + 200;
            var s = await c.QuerySingleAsync<(long Locks, long Active, long Attempts, double AttemptAge, long Outbox, double OutboxAge, long Journals)>("""
                select (select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'),
                       (select count(*) from pg_stat_activity where datname = current_database() and state = 'active' and pid <> pg_backend_pid()),
                       (select count(*) from pay.attempt where status in ('PENDING', 'UNKNOWN')),
                       (select coalesce(extract(epoch from clock_timestamp() - min(created_at)), 0)::float8 from pay.attempt where status in ('PENDING', 'UNKNOWN')),
                       (select count(*) from ops.outbox where published_at is null),
                       (select coalesce(extract(epoch from clock_timestamp() - min(created_at)), 0)::float8 from ops.outbox where published_at is null),
                       (select coalesce(max(seq), 0) from ledger.journal)
                """);
            csv.Append(CultureInfo.InvariantCulture, $"{watch.ElapsedMilliseconds},{s.Locks},{s.Active},{s.Attempts},{s.AttemptAge:0.000},{s.Outbox},{s.OutboxAge:0.000},{s.Journals}\n");
            if (due - watch.ElapsedMilliseconds is > 0 and var wait) await Task.Delay((int)wait);
        }
        await File.WriteAllTextAsync(Path.Combine(lab.OutDirectory("bench"), $"{name}-db.csv"), csv.ToString());
        Console.WriteLine($"journals posted while sampling: {await JournalsAsync(c) - before}");
        return 0;
    }

    /// <summary>After the load stops: how long until nothing is in flight, then the financial checks that must hold at any speed.</summary>
    public static async Task<int> DrainAsync(Lab lab)
    {
        var name = lab.Need("name");
        await using var c = new NpgsqlConnection(lab.Need("Tools:OwnerConnection"));
        await c.OpenAsync();
        var watch = Stopwatch.StartNew();
        while (await c.ExecuteScalarAsync<long>("select (select count(*) from pay.attempt where status in ('PENDING', 'UNKNOWN')) + (select count(*) from ops.outbox where published_at is null) + (select count(*) from pay.webhook_event where status = 'RECEIVED')") > 0)
        {
            if (watch.Elapsed.TotalSeconds > 300) throw new LabException("still work in flight after 300 s");
            await Task.Delay(100);
        }
        var drained = watch.Elapsed.TotalSeconds;
        // Time from the durable attempt to its final outcome, for the attempts of this run.
        var since = DateTime.Parse(lab.Need("since"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var d = await c.QuerySingleAsync<(long Count, double P50, double P95, double P99, double Max)>("""
            select count(*), coalesce(percentile_cont(0.5) within group (order by ms), 0), coalesce(percentile_cont(0.95) within group (order by ms), 0), coalesce(percentile_cont(0.99) within group (order by ms), 0), coalesce(max(ms), 0)
            from (select extract(epoch from completed_at - created_at)::float8 * 1000 as ms from pay.attempt where created_at >= @since and completed_at is not null) x
            """, new { since }, commandTimeout: 120);
        var duplicates = await c.ExecuteScalarAsync<long>("select count(*) from (select 1 from pay.attempt where operation = 'CAPTURE' and status = 'SUCCEEDED' group by intent_id having count(*) > 1) x", commandTimeout: 120);
        var broken = (await Ledger.Invariants.VerifyAsync(c)).Sum(r => r.Violations);
        var result = Json.Write(new { drain_seconds = Math.Round(drained, 1), attempts = d.Count, attempt_ms = new { p50 = Math.Round(d.P50), p95 = Math.Round(d.P95), p99 = Math.Round(d.P99), max = Math.Round(d.Max) }, duplicate_captures = duplicates, invariant_violations = broken });
        await File.WriteAllTextAsync(Path.Combine(lab.OutDirectory("bench"), $"{name}-after.json"), result);
        Console.WriteLine(result);
        return broken + duplicates == 0 ? 0 : 1;
    }

    private static Task<long> JournalsAsync(NpgsqlConnection c) => c.ExecuteScalarAsync<long>("select coalesce(max(seq), 0) from ledger.journal");

    /// <summary>
    /// The same questions answered with and without the projection or index that exists for them, on the same data.
    /// Indexes are dropped inside a transaction that is always rolled back.
    /// </summary>
    public static async Task<int> QueriesAsync(Lab lab)
    {
        await using var c = new NpgsqlConnection(lab.Need("Tools:OwnerConnection"));
        await c.OpenAsync();
        await c.ExecuteAsync("vacuum analyze", commandTimeout: 300);
        var busy = await c.QuerySingleAsync<(Guid Account, long Postings)>("select account_id, count(*) from ledger.posting group by account_id order by count(*) desc limit 1", commandTimeout: 120);
        // An index earns its keep on the merchant who has been quiet the longest: without one, everybody else's newer rows are read first.
        var quiet = await c.QuerySingleAsync<(Guid Merchant, Guid Account)>("select i.merchant_id, a.id from pay.payment_intent i join ledger.account a on a.merchant_id = i.merchant_id and a.type = 'MERCHANT_PAYABLE' where i.captured_minor > 0 group by 1, 2 order by max(i.created_at) limit 1", commandTimeout: 120);
        var sizes = await c.QuerySingleAsync<(long Postings, long Intents, long Attempts)>("select (select count(*) from ledger.posting), (select count(*) from pay.payment_intent), (select count(*) from pay.attempt)");
        var account = busy.Account;

        var rows = new List<(string Question, string With, double WithMs, string Without, double WithoutMs)>
        {
            ("Balance of the busiest account", "balance projection", await TimeAsync(c, "select balance_minor from ledger.account_balance where account_id = @account", new { account }, null),
                "sum of its postings, indexed", await TimeAsync(c, "select sum(case side when 'D' then amount_minor else -amount_minor end) from ledger.posting where account_id = @account", new { account }, null)),
            ("Newest 50 ledger entries of a quiet merchant", "index posting_account", await TimeAsync(c, "select * from ledger.posting where account_id = @Account order by id desc limit 50", new { quiet.Account }, null),
                "no index", await TimeAsync(c, "select * from ledger.posting where account_id = @Account order by id desc limit 50", new { quiet.Account }, "ledger.posting_account")),
            ("Newest 50 payments of a quiet merchant", "index intent_merchant", await TimeAsync(c, "select * from pay.payment_intent where merchant_id = @Merchant order by id desc limit 50", new { quiet.Merchant }, null),
                "no index", await TimeAsync(c, "select * from pay.payment_intent where merchant_id = @Merchant order by id desc limit 50", new { quiet.Merchant }, "pay.intent_merchant")),
            ("Provider calls due for a lookup", "partial index attempt_open", await TimeAsync(c, "select * from pay.attempt where status in ('PENDING', 'UNKNOWN') and next_check_at <= now() order by next_check_at limit 50", new { }, null),
                "no index", await TimeAsync(c, "select * from pay.attempt where status in ('PENDING', 'UNKNOWN') and next_check_at <= now() order by next_check_at limit 50", new { }, "pay.attempt_open")),
        };
        var report = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"Median of 15 runs on a warm cache. {sizes.Postings:N0} postings, {sizes.Intents:N0} payments, {sizes.Attempts:N0} provider attempts; the busiest account has {busy.Postings:N0} postings.\n\n| Question | With | ms | Without | ms | Ratio |\n|---|---|--:|---|--:|--:|\n"));
        foreach (var r in rows) report.Append(CultureInfo.InvariantCulture, $"| {r.Question} | {r.With} | {r.WithMs:0.00} | {r.Without} | {r.WithoutMs:0.00} | {r.WithoutMs / r.WithMs:0.0}x |\n");
        await File.WriteAllTextAsync(Path.Combine(lab.OutDirectory("bench"), "queries.md"), report.ToString());
        Console.WriteLine(report);
        return 0;
    }

    private static async Task<double> TimeAsync(NpgsqlConnection c, string sql, object args, string? withoutIndex)
    {
        await using var tx = await c.BeginTransactionAsync();
        if (withoutIndex is not null) await c.ExecuteAsync($"drop index {withoutIndex}", transaction: tx);
        var times = new List<double>();
        for (var i = 0; i < 18; i++)
        {
            var start = Stopwatch.GetTimestamp();
            await c.QueryAsync(sql, args, tx, commandTimeout: 120);
            if (i >= 3) times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        await tx.RollbackAsync();
        return times.Order().ElementAt(times.Count / 2);
    }
}
