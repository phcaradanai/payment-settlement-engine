using Dapper;
using Npgsql;
using Pse.Shared;

namespace Pse.Ledger;

public sealed record AdjustmentLine(Guid AccountId, string Side, long AmountMinor);

public sealed class Adjustment
{
    public Guid Id { get; init; }
    public string Currency { get; init; } = "";
    public string Postings { get; init; } = "";
    public string Reason { get; init; } = "";
    public Guid? CaseId { get; init; }
    public string Status { get; init; } = "";
    public string CreatedBy { get; init; } = "";
    public string? DecidedBy { get; init; }
    public Guid? JournalId { get; init; }
    /// <summary>The provider operation whose money this correction booked as received, if it did that.</summary>
    public Guid? SettledAttemptId { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? DecidedAt { get; init; }
}

/// <summary>What payments, statements and payouts allow a correction to do. The ledger itself knows none of them. See ADR 0007.</summary>
public interface ICorrectionRules
{
    /// <summary>Refuses a correction that nobody could approve, before anybody is asked to.</summary>
    Task CheckProposalAsync(NpgsqlConnection c, Guid? caseId, IReadOnlyList<Posting> postings);

    /// <summary>Takes the locks an approval needs, and marks the provider operation whose money this correction books as received.</summary>
    /// <returns>The attempt of that operation, if there is one.</returns>
    Task<Guid?> BeginAsync(NpgsqlConnection c, Guid? caseId, IReadOnlyList<Posting> postings);

    /// <summary>Judges the balances that the posted correction leaves behind.</summary>
    Task FinishAsync(NpgsqlConnection c, IReadOnlyList<Posting> postings);
}

/// <summary>The only manual way to move money: a new compensating journal, proposed by one person and approved by another.</summary>
public sealed class AdjustmentService(Db db, ICorrectionRules rules)
{
    public Task<Adjustment> ProposeAsync(Actor by, IReadOnlyList<AdjustmentLine> lines, string reason, Guid? caseId)
    {
        if (reason is not { } r || r.Trim().Length < 10) throw DomainException.Invalid("reason_required", "Explain the correction in at least 10 characters.");
        var postings = Parse(lines);
        return db.InTransactionAsync(async c =>
        {
            // Checked here and not only when it is posted, so the person who made the mistake hears about it and not the approver.
            var accounts = lines.Select(l => l.AccountId).Distinct().ToArray();
            if (await c.ExecuteScalarAsync<long>("select count(*) from ledger.account where id = any(@accounts) and active and currency = @Currency", new { accounts, LedgerService.Currency }) != accounts.Length)
                throw DomainException.Invalid("unknown_account", "Every posting needs an existing, active account in the same currency.");
            if (caseId is not null && await c.ExecuteScalarAsync<long>("select count(*) from recon.reconciliation_case where id = @caseId", new { caseId }) == 0)
                throw DomainException.Invalid("unknown_case", "There is no reconciliation case with this ID.");
            await rules.CheckProposalAsync(c, caseId, postings);
            var id = Guid.CreateVersion7();
            var row = await c.QuerySingleAsync<Adjustment>("""
                insert into ops.adjustment (id, currency, postings, reason, case_id, status, created_by)
                values (@id, @Currency, @Postings::jsonb, @reason, @caseId, 'PROPOSED', @Name) returning *
                """, new { id, LedgerService.Currency, Postings = Json.Write(lines), reason, caseId, by.Name });
            await Audit.WriteAsync(c, by, "adjustment.propose", $"adjustment:{id}", reason: reason, details: lines);
            return row;
        });
    }

    public Task<Adjustment> DecideAsync(Actor by, Guid id, bool approve) => db.InTransactionAsync(async c =>
    {
        var row = await c.QuerySingleOrDefaultAsync<Adjustment>("select * from ops.adjustment where id = @id for update", new { id }) ?? throw DomainException.NotFound("Adjustment");
        if (row.CreatedBy == by.Name) throw new DomainException(403, "four_eyes", "The person who proposed an adjustment cannot decide on it.");
        if (row.Status != "PROPOSED") throw DomainException.Conflict("illegal_transition", $"This adjustment is already {row.Status}.");
        Guid? journalId = null, settled = null;
        if (approve)
        {
            var postings = Parse(Json.Read<List<AdjustmentLine>>(row.Postings));
            settled = await rules.BeginAsync(c, row.CaseId, postings);
            try { journalId = (await LedgerService.PostAsync(c, $"adjustment:{id}", "ADJUSTMENT", postings, new JournalLinks(AdjustmentId: id), row.Currency)).JournalId; }
            catch (PostgresException e) when (e.ConstraintName == "balance_not_negative") { throw DomainException.Conflict("balance_would_be_negative", "This adjustment would make an account negative that must not be."); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { throw DomainException.Conflict("account_unavailable", "One of the accounts can no longer be posted to. Reject this correction and propose a new one."); }
            await rules.FinishAsync(c, postings);
        }
        await Audit.WriteAsync(c, by, approve ? "adjustment.approve" : "adjustment.reject", $"adjustment:{id}", details: new { journalId, settledAttemptId = settled });
        return await c.QuerySingleAsync<Adjustment>("update ops.adjustment set status = @Status, decided_by = @Name, decided_at = clock_timestamp(), journal_id = @journalId, settled_attempt_id = @settled where id = @id returning *",
            new { Status = approve ? "POSTED" : "REJECTED", by.Name, journalId, settled, id });
    });

    private static List<Posting> Parse(IReadOnlyList<AdjustmentLine>? lines)
    {
        // JSON can hold "postings": [null], whatever the type says.
        if (lines is null || lines.Any(l => l is null)) throw DomainException.Invalid("invalid_postings", "Every posting needs an account, a side and an amount.");
        try
        {
            return LedgerService.Validate(lines.Select(l => new Posting(l.AccountId, l.Side switch { "D" => Side.Debit, "C" => Side.Credit, _ => throw new ArgumentException("side must be D or C.") }, l.AmountMinor)));
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { throw DomainException.Invalid("invalid_postings", e.Message); }
    }
}
