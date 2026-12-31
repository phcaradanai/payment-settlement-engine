using System.Security.Cryptography;
using Dapper;
using Npgsql;
using NpgsqlTypes;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Reconciliation;

public sealed record ImportResult(Guid ImportId, Guid RunId, string Checksum, int Lines, int Matched, int CasesOpened, bool Duplicate);

public sealed class CaseRow
{
    public Guid Id { get; init; }
    public string Source { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Status { get; init; } = "";
    public Guid? LineId { get; init; }
    public string? LineStatus { get; init; }
    /// <summary>State of the newest correction proposed because of this case, if there is one.</summary>
    public string? CorrectionStatus { get; init; }
    /// <summary>Our operation behind the case, if we know one, and whether its money is booked as received by now.</summary>
    public string? Operation { get; init; }
    public long? AmountMinor { get; init; }
    public bool Received { get; init; }
    public Guid? AttemptId { get; init; }
    public Guid? IntentId { get; init; }
    public string ProviderRef { get; init; } = "";
    public string? Expected { get; init; }
    public string? Actual { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ResolvedAt { get; init; }
    public string? ResolvedBy { get; init; }
    public string? Resolution { get; init; }
}

public sealed class ReconciliationOptions
{
    /// <summary>Where statements may come from. Empty means the simulated provider only.</summary>
    public string[] Sources { get; set; } = [];
    public bool Knows(string? source) => (Sources is [] ? ["mock"] : Sources).Contains(source);
}

public sealed class ReconciliationService(Db db, ReconciliationOptions options)
{
    public async Task<ImportResult> ImportAsync(Actor by, string source, byte[] csv, string? expectedChecksum, DateTime coverageThrough)
    {
        RequireKnown(source);
        if (coverageThrough > DateTime.UtcNow.AddMinutes(1)) throw DomainException.Invalid("invalid_coverage", "coverage_through cannot be in the future.");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(csv));
        if (expectedChecksum is not null && !string.Equals(checksum, expectedChecksum.Trim(), StringComparison.OrdinalIgnoreCase))
            throw DomainException.Invalid("checksum_mismatch", "The file does not match the checksum sent with it.");
        var lines = StatementCsv.Parse(csv);

        return await db.InTransactionAsync(async c =>
        {
            await LockAsync(c);
            var previous = await c.QuerySingleOrDefaultAsync<Guid?>("select id from recon.statement_import where source = @source and checksum = @checksum", new { source, checksum });
            if (previous is not null)
            {
                await Audit.WriteAsync(c, by, "reconciliation.duplicate_import", $"statement:{previous}", outcome: "CONFLICT", reason: "Same file imported again; ignored.");
                return new ImportResult(previous.Value, Guid.Empty, checksum, lines.Count, 0, 0, true);
            }
            var importId = Guid.CreateVersion7();
            await c.ExecuteAsync("insert into recon.statement_import (id, source, checksum, line_count, coverage_through, imported_by) values (@importId, @source, @checksum, @Count, @coverageThrough, @Name)",
                new { importId, source, checksum, lines.Count, coverageThrough, by.Name });
            await using (var writer = await c.BeginBinaryImportAsync("copy recon.statement_line (id, import_id, source, line_no, line_ref, external_id, kind, provider_ref, gross_minor, fee_minor, net_minor, currency, occurred_at, batch_ref, status) from stdin (format binary)"))
            {
                foreach (var l in lines)
                {
                    await writer.StartRowAsync();
                    await writer.WriteAsync(Guid.CreateVersion7(), NpgsqlDbType.Uuid);
                    await writer.WriteAsync(importId, NpgsqlDbType.Uuid);
                    await writer.WriteAsync(source, NpgsqlDbType.Text);
                    await writer.WriteAsync(l.LineNo, NpgsqlDbType.Integer);
                    await writer.WriteAsync(l.LineRef, NpgsqlDbType.Text);
                    await writer.WriteAsync(l.ExternalId, NpgsqlDbType.Text);
                    await writer.WriteAsync(l.Kind, NpgsqlDbType.Text);
                    await writer.WriteAsync(l.ProviderRef, NpgsqlDbType.Text);
                    await writer.WriteAsync(l.GrossMinor, NpgsqlDbType.Bigint);
                    await writer.WriteAsync(l.FeeMinor, NpgsqlDbType.Bigint);
                    await writer.WriteAsync(l.NetMinor, NpgsqlDbType.Bigint);
                    await writer.WriteAsync(l.Currency, NpgsqlDbType.Char);
                    await writer.WriteAsync(l.OccurredAt, NpgsqlDbType.TimestampTz);
                    await writer.WriteAsync(l.BatchRef, NpgsqlDbType.Text);
                    await writer.WriteAsync("NEW", NpgsqlDbType.Text);
                }
                await writer.CompleteAsync();
            }
            await Audit.WriteAsync(c, by, "reconciliation.import", $"statement:{importId}", details: new { source, checksum, lines = lines.Count, coverageThrough });
            var (runId, matched, cases) = await RunAsync(c, by, source);
            return new ImportResult(importId, runId, checksum, lines.Count, matched, cases, false);
        });
    }

    /// <summary>Looks again at lines that could not be matched, for example after a pending capture was resolved.</summary>
    public Task<ImportResult> RerunAsync(Actor by, string source)
    {
        RequireKnown(source);
        return db.InTransactionAsync(async c =>
        {
            await LockAsync(c);
            var (runId, matched, cases) = await RunAsync(c, by, source);
            await Audit.WriteAsync(c, by, "reconciliation.rerun", $"run:{runId}", details: new { source, matched, cases });
            return new ImportResult(Guid.Empty, runId, "", 0, matched, cases, false);
        });
    }

    /// <summary>A misspelled source would report every payment as missing, because its statements never list any of them.</summary>
    private void RequireKnown(string? source)
    {
        if (!options.Knows(source)) throw DomainException.Invalid("unknown_source", "There is no provider with this name.");
    }

    private static async Task<(Guid RunId, int Matched, int Cases)> RunAsync(NpgsqlConnection c, Actor by, string source)
    {
        var runId = Guid.CreateVersion7();
        await c.ExecuteAsync("insert into recon.run (id, source, started_by) values (@runId, @source, @Name)", new { runId, source, by.Name });
        // Lines that already ended as an exception are only worth another look if our own state could have changed since,
        // and not when a correction has settled them. A line is a repetition only if it says the same as before:
        // a provider may correct a line and keep its reference.
        var lines = (await c.QueryAsync<OpenLine>("""
            select l.*, exists (select 1 from recon.statement_line p join recon.statement_import pi on pi.id = p.import_id
                                where p.source = l.source and p.line_ref = l.line_ref and pi.received_at < li.received_at
                                  and (p.external_id, p.kind, p.provider_ref, p.gross_minor, p.fee_minor, p.net_minor, p.currency)
                                    = (l.external_id, l.kind, l.provider_ref, l.gross_minor, l.fee_minor, l.net_minor, l.currency)) as seen_before
            from recon.statement_line l join recon.statement_import li on li.id = l.import_id left join recon.reconciliation_case k on k.line_id = l.id
            where l.source = @source and (l.status = 'NEW' or (l.status = 'EXCEPTION' and k.kind in ('MISSING_INTERNAL', 'UNRESOLVED_STATUS')
                  and not exists (select 1 from ops.adjustment j where j.settled_attempt_id = k.attempt_id)))
            """, new { source })).AsList();
        var operations = (await c.QueryAsync<InternalOperation>("""
            select a.id as attempt_id, a.intent_id, a.refund_id, a.external_id, a.operation, a.status, a.provider_ref, a.amount_minor, a.currency,
                   case a.operation when 'CAPTURE' then i.provider_settled_at else r.provider_settled_at end is not null as already_received,
                   i.provider_settled_at is not null as capture_received
            from pay.attempt a join pay.payment_intent i on i.id = a.intent_id left join pay.refund r on r.id = a.refund_id
            where a.operation in ('CAPTURE', 'REFUND') and (a.provider_ref = any(@Refs) or a.external_id = any(@Externals))
            """, new { Refs = lines.Select(l => l.ProviderRef).Distinct().ToArray(), Externals = lines.Select(l => l.ExternalId).Distinct().ToArray() })).AsList();

        var decisions = Matcher.Match(lines, operations);
        var matched = decisions.Where(d => d.Matched is not null).ToList();
        await ApplyMatchesAsync(c, runId, matched);
        var opened = await OpenCasesAsync(c, by, runId, source, [.. decisions.Where(d => d.CaseKind is not null)]);
        opened += await OpenMissingProviderCasesAsync(c, runId, source);
        await c.ExecuteAsync("update recon.run set finished_at = clock_timestamp(), matched = @Count, cases_opened = @opened where id = @runId", new { runId, matched.Count, opened });
        return (runId, matched.Count, opened);
    }

    private static async Task ApplyMatchesAsync(NpgsqlConnection c, Guid runId, List<Decision> matched)
    {
        if (matched.Count == 0) return;
        await c.ExecuteAsync("""
            update recon.statement_line l set status = 'MATCHED', attempt_id = x.attempt, run_id = @runId
            from unnest(@Lines, @Attempts) as x(line, attempt) where l.id = x.line
            """, new { runId, Lines = matched.Select(d => d.Line.Id).ToArray(), Attempts = matched.Select(d => d.Matched!.AttemptId).ToArray() });
        var intents = matched.Where(d => d.Line.Kind == "CAPTURE").Select(d => d.Matched!.IntentId).ToArray();
        await c.ExecuteAsync("""
            with locked as (select id from pay.payment_intent where id = any(@intents) order by id for update)
            update pay.payment_intent i set provider_settled_at = clock_timestamp(), version = version + 1, updated_at = clock_timestamp() from locked where i.id = locked.id
            """, new { intents });
        await c.ExecuteAsync("update pay.refund set provider_settled_at = clock_timestamp() where id = any(@Refunds)", new { Refunds = matched.Where(d => d.Matched!.RefundId is not null).Select(d => d.Matched!.RefundId!.Value).ToArray() });

        // One journal per provider batch. Largest inflow first, so a batch of pure refunds never dips bank clearing below zero on the way.
        var groups = matched.GroupBy(d => d.Line.BatchRef).Select(g => (Ref: g.Key, Net: checked(g.Sum(d => d.Line.Kind == "CAPTURE" ? d.Line.GrossMinor : -d.Line.GrossMinor)))).OrderByDescending(g => g.Net);
        foreach (var (batchRef, net) in groups)
        {
            if (net == 0) continue; // Captures and refunds cancel out exactly: no money moved.
            var amount = Math.Abs(net);
            await LedgerService.PostAsync(c, $"provider-settlement:{runId}:{batchRef}", "PROVIDER_SETTLEMENT",
            [
                new Posting(PlatformAccounts.BankClearing, net > 0 ? Side.Debit : Side.Credit, amount),
                new Posting(PlatformAccounts.ProviderClearing, net > 0 ? Side.Credit : Side.Debit, amount),
            ], new JournalLinks(RunId: runId));
        }
    }

    private static async Task<int> OpenCasesAsync(NpgsqlConnection c, Actor by, Guid runId, string source, List<Decision> cases)
    {
        if (cases.Count == 0) return 0;
        var x = new
        {
            source, runId, Ids = cases.Select(_ => Guid.CreateVersion7()).ToArray(), Kinds = cases.Select(d => d.CaseKind!).ToArray(), Lines = cases.Select(d => d.Line.Id).ToArray(),
            Attempts = cases.Select(d => d.Related?.AttemptId).ToArray(), Refs = cases.Select(d => d.Line.ProviderRef).ToArray(),
            Expected = cases.Select(d => d.Expected is null ? null : Json.Write(d.Expected)).ToArray(), Actual = cases.Select(d => d.Actual is null ? null : Json.Write(d.Actual)).ToArray(),
        };
        await c.ExecuteAsync("update recon.statement_line set status = 'EXCEPTION', run_id = @runId where id = any(@Lines)", x);

        // A line that was looked at again can now fail for another reason. Whoever closed the case closed it for the old one, so it opens again.
        var changed = (await c.QueryAsync<(Guid Id, string Was, string Kind, string? ResolvedBy, string? Resolution)>("""
            with x as (select * from unnest(@Kinds, @Lines, @Attempts, @Expected, @Actual) as x(kind, line, attempt, expected, actual)),
            old as materialized (select k.* from recon.reconciliation_case k join x on x.line = k.line_id where k.kind <> x.kind),
            changed as (update recon.reconciliation_case k set kind = x.kind, attempt_id = x.attempt, expected = x.expected::jsonb, actual = x.actual::jsonb, run_id = @runId,
                               status = 'OPEN', resolved_at = null, resolved_by = null, resolution = null
                        from x join old on old.line_id = x.line where k.id = old.id returning k.id, k.kind)
            select old.id, old.kind, changed.kind, old.resolved_by, old.resolution from old join changed on changed.id = old.id
            """, x)).AsList();
        foreach (var k in changed)
            await Audit.WriteAsync(c, by, "reconciliation.case_changed", $"case:{k.Id}", reason: "The line was matched again and now fails for another reason.", details: new { k.Was, Now = k.Kind, k.ResolvedBy, k.Resolution });
        // The same reason with newer facts, for example a payment that is resolved while its capture is still missing.
        await c.ExecuteAsync("""
            update recon.reconciliation_case k set attempt_id = x.attempt, expected = x.expected::jsonb, actual = x.actual::jsonb
            from unnest(@Kinds, @Lines, @Attempts, @Expected, @Actual) as x(kind, line, attempt, expected, actual)
            where k.line_id = x.line and k.kind = x.kind and k.status = 'OPEN'
              and (k.attempt_id is distinct from x.attempt or k.expected is distinct from x.expected::jsonb or k.actual is distinct from x.actual::jsonb)
            """, x);

        var kinds = (await c.QueryAsync<string>("""
            insert into recon.reconciliation_case (id, source, kind, line_id, attempt_id, provider_ref, expected, actual, run_id)
            select x.id, @source, x.kind, x.line, x.attempt, x.ref, x.expected::jsonb, x.actual::jsonb, @runId
            from unnest(@Ids, @Kinds, @Lines, @Attempts, @Refs, @Expected, @Actual) as x(id, kind, line, attempt, ref, expected, actual)
            on conflict (line_id) where line_id is not null do nothing returning kind
            """, x)).AsList();
        kinds.AddRange(changed.Select(k => k.Kind));
        Count(kinds);
        return kinds.Count;
    }

    /// <summary>Confirmed operations the provider processed inside the statement's coverage but never listed.</summary>
    private static async Task<int> OpenMissingProviderCasesAsync(NpgsqlConnection c, Guid runId, string source)
    {
        var kinds = (await c.QueryAsync<string>("""
            insert into recon.reconciliation_case (id, source, kind, attempt_id, provider_ref, expected, run_id)
            select gen_random_uuid(), @source, 'MISSING_PROVIDER', a.id, a.provider_ref,
                   jsonb_build_object('kind', a.operation, 'gross_minor', a.amount_minor, 'currency', a.currency, 'processed_at', a.provider_processed_at), @runId
            from pay.attempt a
            where a.status = 'SUCCEEDED' and a.operation in ('CAPTURE', 'REFUND')
              and a.provider_processed_at <= (select max(coverage_through) from recon.statement_import where source = @source)
              and not exists (select 1 from recon.statement_line l where l.source = @source and l.provider_ref = a.provider_ref and l.kind = a.operation)
            on conflict (attempt_id) where kind = 'MISSING_PROVIDER' do nothing returning kind
            """, new { source, runId })).AsList();
        Count(kinds);
        return kinds.Count;
    }

    public Task ResolveAsync(Actor by, Guid caseId, string resolution) => db.InTransactionAsync(async c =>
    {
        if (resolution is null || resolution.Trim().Length < 5) throw DomainException.Invalid("reason_required", "Explain the resolution in at least 5 characters.");
        var status = await c.QuerySingleOrDefaultAsync<string>("select status from recon.reconciliation_case where id = @caseId for update", new { caseId }) ?? throw DomainException.NotFound("Case");
        if (status != "OPEN") throw DomainException.Conflict("already_resolved", "This case is already resolved.");
        // Deliberately nothing else: no journal, no change to the line. See ADR 0004.
        await c.ExecuteAsync("update recon.reconciliation_case set status = 'RESOLVED', resolved_by = @Name, resolved_at = clock_timestamp(), resolution = @resolution where id = @caseId", new { by.Name, resolution, caseId });
        await Audit.WriteAsync(c, by, "reconciliation.resolve", $"case:{caseId}", reason: resolution);
    });

    public Task<List<CaseRow>> CasesAsync(Guid? id, string? status, string? kind, int limit, CancellationToken ct) => db.QueryAsync<CaseRow>("""
        select k.*, l.status as line_status, a.intent_id, a.operation, a.amount_minor,
               case a.operation when 'CAPTURE' then i.provider_settled_at else r.provider_settled_at end is not null as received, (select j.status from ops.adjustment j where j.case_id = k.id order by j.created_at desc limit 1) as correction_status
        from recon.reconciliation_case k left join recon.statement_line l on l.id = k.line_id left join pay.attempt a on a.id = k.attempt_id
        left join pay.payment_intent i on i.id = a.intent_id left join pay.refund r on r.id = a.refund_id
        where (@id::uuid is null or k.id = @id) and (@status::text is null or k.status = @status) and (@kind::text is null or k.kind = @kind) order by k.created_at desc, k.id limit @limit
        """, new { id, status, kind, limit }, ct);

    /// <summary>
    /// One statement, rerun or approved correction at a time. They all decide whether money that arrived is already booked,
    /// and any source can list any operation.
    /// </summary>
    public static Task LockAsync(NpgsqlConnection c) => c.ExecuteAsync("select pg_advisory_xact_lock(727100)");
    private static void Count(IEnumerable<string> kinds) { foreach (var g in kinds.GroupBy(k => k)) Telemetry.Cases.Add(g.Count(), new KeyValuePair<string, object?>("kind", g.Key)); }
}
