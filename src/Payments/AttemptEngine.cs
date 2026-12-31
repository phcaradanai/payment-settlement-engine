using System.Diagnostics;
using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pse.Shared;

namespace Pse.Payments;

public enum ApplyResult { Applied, AlreadyApplied, StillPending, NotFound, Conflict }

/// <summary>Turns a final provider outcome into state and journals for one family of operations.</summary>
public interface IOutcomeHandler
{
    bool Handles(string operation);
    Task SucceededAsync(NpgsqlConnection c, Attempt attempt, ProviderOutcome outcome);
    Task DeclinedAsync(NpgsqlConnection c, Attempt attempt, ProviderOutcome outcome);
    Task UnknownAsync(NpgsqlConnection c, Attempt attempt);
}

public sealed class RecoveryOptions
{
    /// <summary>How long after the attempt is written the worker leaves it to the original caller.</summary>
    public int GraceMs { get; set; } = 5000;
    public int BaseDelayMs { get; set; } = 1000;
    public int MaxDelayMs { get; set; } = 60_000;
    public int StuckAfterMinutes { get; set; } = 15;
}

/// <summary>
/// Every provider side effect goes through here: written down before the call, resolved by one function after it.
/// Lock order everywhere is attempt -> intent or batch -> ledger balances.
/// </summary>
public sealed class AttemptEngine(Db db, IProviderClient provider, IEnumerable<IOutcomeHandler> handlers, RecoveryOptions options, ILogger<AttemptEngine> log)
{
    private readonly IOutcomeHandler[] handlers = [.. handlers];

    public Task InsertAsync(NpgsqlConnection c, Attempt a) => c.ExecuteAsync("""
        insert into pay.attempt (id, operation, external_id, merchant_id, intent_id, refund_id, batch_id, amount_minor, currency,
                                 parent_ref, scenario, status, idem_operation, idem_key, next_check_at)
        values (@Id, @Operation, @ExternalId, @MerchantId, @IntentId, @RefundId, @BatchId, @AmountMinor, @Currency,
                @ParentRef, @Scenario, 'PENDING', @IdemOperation, @IdemKey, clock_timestamp() + @Grace)
        """, new
    {
        a.Id, a.Operation, a.ExternalId, a.MerchantId, a.IntentId, a.RefundId, a.BatchId, a.AmountMinor, a.Currency,
        a.ParentRef, a.Scenario, a.IdemOperation, a.IdemKey, Grace = TimeSpan.FromMilliseconds(options.GraceMs),
    });

    /// <summary>Call only after the attempt is committed, and never inside a transaction.</summary>
    public async Task<ApplyResult> ExecuteAsync(Attempt attempt)
    {
        using var activity = Telemetry.Source.StartActivity("provider.submit");
        activity?.SetTag("pse.operation", attempt.Operation).SetTag("pse.external_id", attempt.ExternalId);
        CrashPoints.Hit(CrashPoints.AfterAttemptCommit);
        var reply = await provider.SubmitAsync(attempt);
        CrashPoints.Hit(attempt.Operation == Operation.Payout ? CrashPoints.AfterPayoutAccept : CrashPoints.AfterProviderAccept);
        var result = await ResolveAsync(attempt, reply);
        if (result == ApplyResult.Applied) CrashPoints.Hit(CrashPoints.AfterJournalCommit);
        return result;
    }

    private async Task<ApplyResult> ResolveAsync(Attempt attempt, ProviderReply reply)
    {
        switch (reply)
        {
            case ProviderReply.Known { Outcome: var outcome }:
                return await ApplyAsync(outcome with { ExternalId = attempt.ExternalId });
            case ProviderReply.Unknown { Error: var error }:
                Telemetry.Unknowns.Add(1, new KeyValuePair<string, object?>("operation", attempt.Operation), new("error", error));
                Activity.Current?.SetStatus(ActivityStatusCode.Error, error);
                await MarkUnknownAsync(attempt.Id);
                return ApplyResult.StillPending;
            default:
                return ApplyResult.NotFound;
        }
    }

    private Task MarkUnknownAsync(Guid attemptId) => db.InTransactionAsync(async c =>
    {
        var attempt = await c.QuerySingleAsync<Attempt>("select * from pay.attempt where id = @attemptId for update", new { attemptId });
        if (attempt.IsFinal) return; // A webhook was faster than our timeout.
        await c.ExecuteAsync("update pay.attempt set status = 'UNKNOWN', next_check_at = clock_timestamp() + @Delay where id = @attemptId",
            new { attemptId, Delay = Backoff(attempt.Checks) });
        await Handler(attempt).UnknownAsync(c, attempt);
    });

    /// <summary>
    /// The only place an outcome is applied. The synchronous reply, the webhook and the recovery lookup all come here,
    /// in any order and any number of times.
    /// </summary>
    /// <param name="together">Written in the same transaction as the outcome, whatever the result is.</param>
    public async Task<ApplyResult> ApplyAsync(ProviderOutcome outcome, Func<NpgsqlConnection, ApplyResult, Task>? together = null)
    {
        var (result, operation) = await db.InTransactionAsync(async c =>
        {
            var done = await DecideAsync(c, outcome);
            if (together is not null) await together(c, done.Result);
            return done;
        });

        if (result == ApplyResult.Applied) Telemetry.Outcomes.Add(1, new KeyValuePair<string, object?>("operation", operation), new("status", outcome.Status));
        if (result == ApplyResult.Conflict) Telemetry.Conflicts.Add(1, new KeyValuePair<string, object?>("operation", operation));
        return result;
    }

    /// <summary>
    /// Which of these outcomes are already recorded, word for word. A final attempt never changes again, so this needs no lock
    /// and writes nothing. Most webhooks end here, because the synchronous reply was faster.
    /// </summary>
    public async Task<HashSet<ProviderOutcome>> AlreadyRecordedAsync(IReadOnlyCollection<ProviderOutcome> outcomes, CancellationToken ct)
    {
        var recorded = (await db.QueryAsync<Attempt>("select * from pay.attempt where external_id = any(@Ids) and status in ('SUCCEEDED', 'DECLINED')",
            new { Ids = outcomes.Select(o => o.ExternalId).ToArray() }, ct)).ToDictionary(a => a.ExternalId);
        // Whole outcomes and not only their IDs: a second event about the same operation may say something else.
        return [.. outcomes.Where(o => recorded.TryGetValue(o.ExternalId, out var a) && IsRecorded(a, o))];
    }

    private static bool IsSameOperation(Attempt a, ProviderOutcome o) => o.Kind == a.Operation && o.AmountMinor == a.AmountMinor && o.Currency == a.Currency;
    private static bool IsRecorded(Attempt a, ProviderOutcome o) => a.IsFinal && IsSameOperation(a, o) && a.Status == o.Status && a.ProviderRef == o.ProviderRef;

    private async Task<(ApplyResult Result, string Operation)> DecideAsync(NpgsqlConnection c, ProviderOutcome outcome)
    {
        var attempt = await c.QuerySingleOrDefaultAsync<Attempt>("select * from pay.attempt where external_id = @ExternalId for update", new { outcome.ExternalId });
        if (attempt is null) return (ApplyResult.NotFound, outcome.Kind);

        var sameOperation = IsSameOperation(attempt, outcome);
        if (IsRecorded(attempt, outcome)) return (ApplyResult.AlreadyApplied, attempt.Operation);
        if (!sameOperation || (attempt.IsFinal && outcome.IsFinal))
        {
            await Audit.WriteAsync(c, Actor.System, "provider.outcome_conflict", $"attempt:{attempt.Id}", attempt.MerchantId, "CONFLICT",
                "The provider reported something that contradicts the recorded attempt. Nothing was changed.",
                new { recorded = new { attempt.Status, attempt.ProviderRef, attempt.AmountMinor, attempt.Currency, attempt.Operation }, received = outcome });
            return (ApplyResult.Conflict, attempt.Operation);
        }
        if (attempt.IsFinal) return (ApplyResult.AlreadyApplied, attempt.Operation); // A late "pending" says nothing new.
        if (!outcome.IsFinal)
        {
            await c.ExecuteAsync("update pay.attempt set next_check_at = clock_timestamp() + @Delay where id = @Id", new { attempt.Id, Delay = Backoff(attempt.Checks) });
            return (ApplyResult.StillPending, attempt.Operation);
        }

        await c.ExecuteAsync("""
            update pay.attempt set status = @Status, provider_ref = @ProviderRef, provider_processed_at = @ProcessedAt,
                   decline_reason = @Reason, completed_at = clock_timestamp()
            where id = @Id
            """, new { attempt.Id, outcome.Status, outcome.ProviderRef, outcome.ProcessedAt, outcome.Reason });
        if (outcome.Status == "SUCCEEDED") await Handler(attempt).SucceededAsync(c, attempt, outcome);
        else await Handler(attempt).DeclinedAsync(c, attempt, outcome);
        return (ApplyResult.Applied, attempt.Operation);
    }

    /// <summary>
    /// Resolves attempts nobody is working on. SKIP LOCKED plus a lease lets several workers share the queue;
    /// if a lease expires early, applying twice is still harmless.
    /// </summary>
    public async Task<int> RecoverAsync(int limit, CancellationToken ct)
    {
        var due = await db.QueryAsync<Attempt>("""
            update pay.attempt set checks = checks + 1, last_checked_at = clock_timestamp(), next_check_at = clock_timestamp() + interval '30 seconds'
            where id in (select id from pay.attempt where status in ('PENDING', 'UNKNOWN') and next_check_at <= clock_timestamp()
                         order by next_check_at limit @limit for update skip locked)
            returning *
            """, new { limit }, ct);
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (attempt, _) =>
        {
            using var activity = Telemetry.Source.StartActivity("provider.recover");
            activity?.SetTag("pse.operation", attempt.Operation).SetTag("pse.external_id", attempt.ExternalId);
            try
            {
                var reply = await provider.LookupAsync(attempt.ExternalId);
                // "Not found" is not a failure: the first request may still be on its way. Send the SAME external ID again,
                // so the provider performs the operation at most once whichever request arrives first.
                if (reply is ProviderReply.NotFound) reply = await provider.SubmitAsync(attempt);
                await ResolveAsync(attempt, reply);
            }
            // One attempt that cannot be booked must not hold back the others that were taken with it.
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "{Operation} {ExternalId} could not be resolved. It stays open and is looked up again", attempt.Operation, attempt.ExternalId); }
        });
        return due.Count;
    }

    private TimeSpan Backoff(int checks) =>
        TimeSpan.FromMilliseconds(Math.Min(options.MaxDelayMs, options.BaseDelayMs * Math.Pow(2, Math.Min(checks, 16))));

    private IOutcomeHandler Handler(Attempt a) => handlers.Single(h => h.Handles(a.Operation));
}
