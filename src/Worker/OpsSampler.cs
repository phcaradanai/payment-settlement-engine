using System.Diagnostics;
using System.Diagnostics.Metrics;
using Dapper;
using Pse.Composition;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Worker;

/// <summary>Reads backlog and invariant numbers on a timer and exposes them as gauges.</summary>
public sealed class OpsSampler
{
    private readonly Db db;
    private readonly OpsQueries queries;
    private readonly ILogger<OpsSampler> log;
    private OpsSnapshot last = new();
    private List<InvariantResult> invariants = [];
    private IReadOnlyList<(string Status, long Count)> payments = [];
    // From the start of the process, so a check that never succeeds gets old as well.
    private long sampledAt = Stopwatch.GetTimestamp(), verifiedAt = Stopwatch.GetTimestamp();

    public OpsSampler(Db db, OpsQueries queries, WorkerOptions options, ILogger<OpsSampler> log)
    {
        (this.db, this.queries, this.log) = (db, queries, log);
        void Gauge(string name, Func<OpsSnapshot, double> read, string description) => Telemetry.Meter.CreateObservableGauge(name, () => read(last), description: description);
        Gauge("pse.attempts.unresolved", s => s.UnresolvedAttempts, "Provider attempts without a final outcome");
        Gauge("pse.attempts.stuck", s => s.StuckAttempts, "Unresolved attempts older than Recovery:StuckAfterMinutes");
        Gauge("pse.attempts.oldest_unresolved_seconds", s => s.OldestUnresolvedSeconds, "Age of the oldest unresolved attempt");
        Gauge("pse.outbox.backlog", s => s.OutboxBacklog, "Events not yet published");
        Gauge("pse.outbox.oldest_seconds", s => s.OutboxOldestSeconds, "Age of the oldest unpublished event");
        Gauge("pse.webhooks.waiting", s => s.WebhooksWaiting, "Stored webhooks not yet processed");
        Gauge("pse.webhooks.rejected", s => s.WebhooksRejected, "Webhooks that contradict our records or match nothing");
        Gauge("pse.notifications.pending", s => s.DeliveriesPending, "Merchant notifications waiting for delivery");
        Gauge("pse.notifications.dead", s => s.DeliveriesDead, "Merchant notifications that gave up");
        Gauge("pse.reconciliation.open_cases", s => s.OpenCases, "Reconciliation cases waiting for a person");
        Gauge("pse.settlement.unresolved", s => s.SettlementsUnresolved, "Approved batches without a final outcome");
        Gauge("pse.settlement.unfunded", s => s.SettlementsUnfunded, "Approved batches that the bank account cannot cover");
        Gauge("pse.settlement.lag_seconds", s => s.OldestSettlementSeconds, "Age of the oldest approved, unfinished batch");
        // No measurement at all without a backup: a zero would look like good news.
        void Backup(string name, Func<OpsSnapshot, long?> read, string description) => Telemetry.Meter.CreateObservableGauge(name, () => read(last) is { } value ? [new Measurement<long>(value)] : Array.Empty<Measurement<long>>(), description: description);
        Backup("pse.backup.receiving", s => s.BackupReceiving is { } on ? (on ? 1 : 0) : null, "1 while the continuous backup is connected");
        Backup("pse.backup.lag_bytes", s => s.BackupLagBytes, "Changes the continuous backup has not received yet");
        Telemetry.Meter.CreateObservableGauge("pse.payments", () => payments.Select(p => new Measurement<long>(p.Count, new KeyValuePair<string, object?>("status", p.Status))), description: "Payments by status");
        Telemetry.Meter.CreateObservableGauge("pse.ledger.invariant_violations", () => invariants.Select(i => new Measurement<long>(i.Violations, new KeyValuePair<string, object?>("check", i.Check))), description: "Rows that break a financial invariant. Anything above zero is an incident.");
        // After an error the numbers above keep their last value. These two tell how old that is.
        Telemetry.Meter.CreateObservableGauge("pse.sampler.age_seconds", () => Age(ref sampledAt), description: "Seconds since the backlog numbers were read");
        if (options.VerifySeconds > 0)
            Telemetry.Meter.CreateObservableGauge("pse.ledger.check_age_seconds", () => Age(ref verifiedAt), description: "Seconds since the start of the last complete ledger check");
    }

    private static double Age(ref long since) => Stopwatch.GetElapsedTime(Volatile.Read(ref since)).TotalSeconds;

    public async Task SampleAsync(CancellationToken ct)
    {
        var began = Stopwatch.GetTimestamp();
        last = await queries.SnapshotAsync(ct);
        Volatile.Write(ref sampledAt, began);
    }

    public async Task VerifyAsync(CancellationToken ct)
    {
        var began = Stopwatch.GetTimestamp();
        await using var c = await db.OpenAsync(ct);
        invariants = await Invariants.VerifyAsync(c, ct);
        // Counted here and not every few seconds, because both read whole tables.
        payments = [.. await c.QueryAsync<(string, long)>(new CommandDefinition("select status, count(*) from pay.payment_intent group by status", cancellationToken: ct))];
        Volatile.Write(ref verifiedAt, began);
        foreach (var broken in invariants.Where(i => i.Violations > 0))
            log.LogCritical("LEDGER INVARIANT BROKEN: {Check}, {Violations} violation(s), e.g. {Sample}", broken.Check, broken.Violations, broken.Sample);
    }
}
