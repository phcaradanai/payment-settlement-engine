using System.Diagnostics.Metrics;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pse.Composition;
using Pse.Ledger;
using Pse.Payments;
using Pse.Shared;
using Pse.Tests.TestKit;
using Pse.Worker;

namespace Pse.Tests.Integration;

/// <summary>Runs against real PostgreSQL. The guarantees under test are the database's, not the application's.</summary>
public abstract class LedgerTestBase : IAsyncLifetime
{
    protected TestDatabase db = null!;
    protected Guid[] payables = [];

    public async Task InitializeAsync()
    {
        db = await TestDatabase.CreateAsync();
        payables = await db.App.InTransactionAsync(async c =>
        {
            var ids = new List<Guid>();
            for (var i = 0; i < 4; i++)
            {
                var merchant = Guid.CreateVersion7();
                await c.ExecuteAsync("insert into pay.merchant (id, name, fee_bps) values (@merchant, 'test', 300)", new { merchant });
                ids.Add(await LedgerService.OpenMerchantAccountsAsync(c, merchant));
            }
            return ids.ToArray();
        });
    }

    public async Task DisposeAsync() => await db.DisposeAsync();

    protected Task<PostResult> PostAsync(string eventId, params Posting[] postings) =>
        db.App.InTransactionAsync(c => LedgerService.PostAsync(c, eventId, "ADJUSTMENT", postings, new JournalLinks()));

    protected async Task<long> CountAsync(string table) => await db.Owner.SingleOrDefaultAsync<long>($"select count(*) from {table}");

    /// <summary>The non-business checks. These tests post free-form journals that no payment stands behind.</summary>
    protected async Task AssertLedgerChecksAsync()
    {
        foreach (var r in (await db.VerifyAsync()).Where(r => r.Check is "journal_balanced" or "projection_equals_postings" or "projection_exists" or "no_unintended_negative_balance"))
            Assert.True(r.Violations == 0, $"{r.Check}: {r.Sample}");
    }
}

public sealed class LedgerConcurrencyTests : LedgerTestBase
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Random_multi_posting_journals_under_concurrency_stay_balanced(int seed)
    {
        var accounts = payables.Append(PlatformAccounts.ProviderClearing).Append(PlatformAccounts.FeeRevenue).ToArray();
        var refused = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, 300), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
        {
            var random = new Random(seed * 100_000 + i);
            // 1 to 4 random lines, in random account order to provoke deadlocks, balanced against provider clearing.
            var lines = Enumerable.Range(0, random.Next(1, 5)).Select(_ => new Posting(accounts[random.Next(accounts.Length)], random.Next(4) == 0 ? Side.Debit : Side.Credit, random.Next(1, 50_000))).ToList();
            var net = lines.Sum(l => l.Side == Side.Debit ? l.AmountMinor : -l.AmountMinor);
            if (net != 0) lines.Insert(random.Next(lines.Count + 1), new Posting(PlatformAccounts.ProviderClearing, net < 0 ? Side.Debit : Side.Credit, Math.Abs(net)));
            if (lines.Count < 2) return;
            try { await PostAsync($"random:{seed}:{i}", [.. lines]); }
            catch (PostgresException e) when (e.ConstraintName == "balance_not_negative") { Interlocked.Increment(ref refused); }
        });
        Assert.True(await CountAsync("ledger.journal") > 100);
        Assert.Equal(0, await db.Owner.SingleOrDefaultAsync<long>("select coalesce(sum(debit_minor) - sum(credit_minor), 0)::bigint from ledger.account_balance"));
        await AssertLedgerChecksAsync();
    }

    [Fact]
    public async Task Hot_accounts_spread_over_slots_and_still_add_up()
    {
        await Parallel.ForEachAsync(Enumerable.Range(1, 200), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
            await db.App.InTransactionAsync(c => LedgerService.PostAsync(c, $"hot:{i}", "CAPTURE",
                [Posting.Debit(PlatformAccounts.ProviderClearing, i * 100), Posting.Credit(payables[i % payables.Length], i * 97), Posting.Credit(PlatformAccounts.FeeRevenue, i * 3)], new JournalLinks())));
        Assert.Equal(20_100 * 100, await db.App.SingleOrDefaultAsync<long>("select balance_minor from ledger.account_balance where account_id = @id", new { id = PlatformAccounts.ProviderClearing }));
        Assert.Equal(20_100 * 3, await db.App.SingleOrDefaultAsync<long>("select balance_minor from ledger.account_balance where account_id = @id", new { id = PlatformAccounts.FeeRevenue }));
        Assert.True(await db.App.SingleOrDefaultAsync<long>("select count(*) from ledger.balance_slot where account_id = @id and debit_minor > 0", new { id = PlatformAccounts.ProviderClearing }) > 8);
        Assert.Equal(0, await db.App.SingleOrDefaultAsync<long>("select count(*) from ledger.balance_slot where slot > 0 and account_id = any(@payables)", new { payables }));
        await AssertLedgerChecksAsync();
    }

    [Fact]
    public async Task Racing_adjustments_cannot_overdraw_fee_revenue_although_its_balance_is_spread()
    {
        for (var i = 0; i < 20; i++)
            await db.App.InTransactionAsync(c => LedgerService.PostAsync(c, $"fee:{i}", "CAPTURE", [Posting.Debit(PlatformAccounts.ProviderClearing, 10), Posting.Credit(PlatformAccounts.FeeRevenue, 10)], new JournalLinks()));
        var refused = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, 10), async (i, _) =>
        {
            try { await db.App.InTransactionAsync(c => LedgerService.PostAsync(c, $"adjust:{i}", "ADJUSTMENT", [Posting.Debit(PlatformAccounts.FeeRevenue, 60), Posting.Credit(PlatformAccounts.ProviderClearing, 60)], new JournalLinks())); }
            catch (PostgresException e) when (e.ConstraintName == "balance_not_negative") { Interlocked.Increment(ref refused); }
        });
        Assert.Equal(7, refused); // 200 available, 3 x 60 fit
        Assert.Equal(20, await db.App.SingleOrDefaultAsync<long>("select balance_minor from ledger.account_balance where account_id = @id", new { id = PlatformAccounts.FeeRevenue }));
        await AssertLedgerChecksAsync();
    }

    [Fact]
    public async Task One_event_posted_fifty_times_at_once_has_one_effect()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => PostAsync("same", Posting.Debit(PlatformAccounts.ProviderClearing, 100), Posting.Credit(payables[0], 100))));
        Assert.Single(results, r => r.Created);
        Assert.Single(results.Select(r => r.JournalId).Distinct());
        Assert.Equal(1, await CountAsync("ledger.journal"));
        Assert.Equal(100, await db.App.SingleOrDefaultAsync<long>("select balance_minor from ledger.account_balance where account_id = @id", new { id = payables[0] }));
    }
}

public sealed class LedgerPostingTests : LedgerTestBase
{
    [Fact]
    public async Task Same_event_with_other_content_is_an_error_not_a_no_op()
    {
        await PostAsync("e", Posting.Debit(PlatformAccounts.ProviderClearing, 100), Posting.Credit(payables[0], 100));
        var e = await Assert.ThrowsAsync<PostgresException>(() => PostAsync("e", Posting.Debit(PlatformAccounts.ProviderClearing, 101), Posting.Credit(payables[0], 101)));
        Assert.Equal("business_event_conflict", e.ConstraintName);
    }

    [Fact]
    public async Task Merchant_payable_cannot_go_negative_and_a_refused_journal_leaves_nothing_behind()
    {
        var e = await Assert.ThrowsAsync<PostgresException>(() => PostAsync("neg", Posting.Debit(payables[0], 1), Posting.Credit(PlatformAccounts.ProviderClearing, 1)));
        Assert.Equal("balance_not_negative", e.ConstraintName);
        Assert.Equal(0, await CountAsync("ledger.journal"));
        Assert.Equal(0, await CountAsync("ledger.posting"));
    }

    [Fact]
    public async Task Balance_overflow_is_an_error()
    {
        await PostAsync("big", Posting.Debit(PlatformAccounts.ProviderClearing, long.MaxValue), Posting.Credit(payables[0], long.MaxValue));
        var e = await Assert.ThrowsAsync<PostgresException>(() => PostAsync("one more", Posting.Debit(PlatformAccounts.ProviderClearing, 1), Posting.Credit(payables[0], 1)));
        Assert.Equal(PostgresErrorCodes.NumericValueOutOfRange, e.SqlState);
        await AssertLedgerChecksAsync();
    }

    [Fact]
    public async Task An_inactive_account_takes_no_postings()
    {
        await db.Owner.ExecuteAsync("update ledger.account set active = false where id = @id", new { id = payables[0] });
        await Assert.ThrowsAsync<PostgresException>(() => PostAsync("x", Posting.Debit(PlatformAccounts.ProviderClearing, 1), Posting.Credit(payables[0], 1)));
    }
}

public sealed class LedgerPrivilegeTests : LedgerTestBase
{
    public static TheoryData<string> DirectWrites => new()
    {
        "insert into ledger.journal (business_event_id, purpose, currency, posting_count, total_minor, content_hash) values ('hack', 'ADJUSTMENT', 'THB', 2, 1, 'x')",
        "insert into ledger.posting (journal_id, line_no, account_id, side, currency, amount_minor) select id, 9, '00000000-0000-0000-0000-000000000001', 'D', 'THB', 1 from ledger.journal",
        "update ledger.journal set total_minor = 1", "delete from ledger.posting", "truncate ledger.posting", "truncate ledger.journal cascade",
        "update ledger.balance_slot set debit_minor = 0", "delete from ledger.balance_slot", "update ledger.account set allow_negative = true",
        "alter table ledger.journal disable trigger all", "delete from ops.audit", "update ops.audit set reason = 'x'",
        "create or replace function ledger.post_journal() returns void language sql as 'select 1'",
    };

    [Theory]
    [MemberData(nameof(DirectWrites))]
    public async Task The_application_role_cannot_bypass_the_posting_function(string sql)
    {
        await PostAsync("legit", Posting.Debit(PlatformAccounts.ProviderClearing, 10), Posting.Credit(payables[0], 10));
        var e = await Assert.ThrowsAsync<PostgresException>(() => db.App.ExecuteAsync(sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, e.SqlState);
    }
}

public sealed class LedgerTamperTests : LedgerTestBase
{
    public static TheoryData<string> OwnerTampering => new()
    {
        // unbalanced: 2 debit, 1 credit
        "with j as (insert into ledger.journal (business_event_id, purpose, currency, posting_count, total_minor, content_hash) values ('t', 'ADJUSTMENT', 'THB', 2, 2, 'x') returning id) insert into ledger.posting (journal_id, line_no, account_id, side, currency, amount_minor) select id, v.n, v.a::uuid, v.s, 'THB', v.m from j, (values (1, '00000000-0000-0000-0000-000000000001', 'D', 2), (2, '00000000-0000-0000-0000-000000000003', 'C', 1)) v(n, a, s, m)",
        // a journal with no postings
        "insert into ledger.journal (business_event_id, purpose, currency, posting_count, total_minor, content_hash) values ('t', 'ADJUSTMENT', 'THB', 2, 1, 'x')",
        // a perfectly balanced pair appended to an existing journal
        "insert into ledger.posting (journal_id, line_no, account_id, side, currency, amount_minor) select j.id, v.n, v.a::uuid, v.s, 'THB', 5 from ledger.journal j, (values (8, '00000000-0000-0000-0000-000000000001', 'D'), (9, '00000000-0000-0000-0000-000000000003', 'C')) v(n, a, s)",
        // another currency on one line
        "insert into ledger.posting (journal_id, line_no, account_id, side, currency, amount_minor) select id, 9, '00000000-0000-0000-0000-000000000001', 'D', 'USD', 5 from ledger.journal",
        "update ledger.posting set amount_minor = 1", "update ledger.journal set purpose = 'REFUND'", "delete from ledger.posting", "delete from ledger.journal",
        "truncate ledger.posting", "truncate ledger.journal cascade", "update ledger.account set type = 'BANK_CLEARING', allow_negative = false", "truncate ops.audit",
    };

    [Theory]
    [MemberData(nameof(OwnerTampering))]
    public async Task Even_the_table_owner_is_stopped_by_the_constraints(string sql)
    {
        await PostAsync("legit", Posting.Debit(PlatformAccounts.ProviderClearing, 10), Posting.Credit(payables[0], 10));
        var e = await Assert.ThrowsAsync<PostgresException>(() => db.Owner.ExecuteAsync(sql));
        // The right guard must be the one that fires; a typo in the SQL would also throw.
        Assert.Contains(e.SqlState, new[] { PostgresErrorCodes.CheckViolation, PostgresErrorCodes.RestrictViolation, PostgresErrorCodes.ForeignKeyViolation });
        Assert.Equal(2, await CountAsync("ledger.posting"));
        await AssertLedgerChecksAsync();
    }

    /// <summary>A checker that never fails proves nothing, so damage the data on purpose and see it reported.</summary>
    [Theory]
    [InlineData("alter table ledger.posting disable trigger user; update ledger.posting set amount_minor = 11 where side = 'D'", "journal_balanced")]
    [InlineData("update ledger.balance_slot set debit_minor = debit_minor + 1, credit_minor = credit_minor + 1", "projection_equals_postings")]
    [InlineData("delete from ledger.balance_slot where account_id = '00000000-0000-0000-0000-000000000003'", "projection_exists")]
    public async Task Verify_reports_damage_that_bypassed_every_constraint(string sql, string check)
    {
        await PostAsync("legit", Posting.Debit(PlatformAccounts.ProviderClearing, 10), Posting.Credit(payables[0], 10));
        await db.Owner.ExecuteAsync(sql);
        Assert.Contains(await db.VerifyAsync(), r => r.Check == check && r.Violations > 0);
    }

    [Fact]
    public async Task The_books_are_checked_once_for_everyone_who_looks_and_again_for_whoever_asks_for_now()
    {
        await PostAsync("first", Posting.Debit(PlatformAccounts.ProviderClearing, 10), Posting.Credit(payables[0], 10));
        var check = new LedgerCheck(db.App);
        var seen = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => check.ReadAsync(now: false, default)));
        Assert.Single(seen.Select(s => s.CheckedAt).Distinct());
        Assert.Equal((10, 10), (seen[0].DebitMinor, seen[0].CreditMinor));
        static long Wrong(LedgerStatus s) => s.Checks.Single(c => c.Check == "projection_equals_postings").Violations;
        Assert.Equal(0, Wrong(seen[0]));

        await PostAsync("second", Posting.Debit(PlatformAccounts.ProviderClearing, 5), Posting.Credit(payables[0], 5));
        Assert.Same(seen[0], await check.ReadAsync(now: false, default));
        Assert.Equal(15, (await check.ReadAsync(now: true, default)).DebitMinor);
        Assert.Equal(15, (await check.ReadAsync(now: false, default)).DebitMinor);

        await db.Owner.ExecuteAsync("update ledger.balance_slot set debit_minor = debit_minor + 1, credit_minor = credit_minor + 1");
        Assert.True(Wrong(await check.ReadAsync(now: true, default)) > 0);
        Assert.True(Wrong(await check.ReadAsync(now: false, default)) > 0);
    }

    /// <summary>"0 violations" is only good news while somebody is still counting. The alert "Ledger check has stopped" reads this number.</summary>
    [Fact]
    public async Task The_age_of_the_last_ledger_check_grows_when_the_check_fails()
    {
        var sampler = new OpsSampler(db.App, new OpsQueries(db.App, new RecoveryOptions()), new WorkerOptions { VerifySeconds = 60 }, NullLogger<OpsSampler>.Instance);
        var ages = new List<double>();
        using var listener = new MeterListener { InstrumentPublished = (i, l) => { if (i.Name == "pse.ledger.check_age_seconds") l.EnableMeasurementEvents(i); } };
        listener.SetMeasurementEventCallback<double>((_, value, _, _) => ages.Add(value));
        listener.Start();
        double Age() { ages.Clear(); listener.RecordObservableInstruments(); return ages.Min(); }

        await Task.Delay(2500);
        Assert.True(Age() > 2); // never checked: counted from the start of the process
        await sampler.VerifyAsync(default);
        Assert.True(Age() < 2);
        await db.Owner.ExecuteAsync("alter function ops.verify_invariants() rename to verify_is_broken");
        await Task.Delay(2500);
        await Assert.ThrowsAsync<PostgresException>(() => sampler.VerifyAsync(default));
        Assert.True(Age() > 2);
    }

    [Fact]
    public async Task Migrations_can_run_again_and_change_nothing() => Assert.Equal(0, await Migrator.MigrateAsync(db.OwnerConnection, TestDatabase.AppPassword));
}
