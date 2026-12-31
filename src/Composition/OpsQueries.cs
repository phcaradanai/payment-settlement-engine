using Pse.Payments;
using Pse.Shared;

namespace Pse.Composition;

public sealed class OpsSnapshot
{
    public long UnresolvedAttempts { get; init; }
    public long StuckAttempts { get; init; }
    public double OldestUnresolvedSeconds { get; init; }
    public long OutboxBacklog { get; init; }
    public double OutboxOldestSeconds { get; init; }
    public long WebhooksWaiting { get; init; }
    public long WebhooksRejected { get; init; }
    public long DeliveriesPending { get; init; }
    public long DeliveriesDead { get; init; }
    public long OpenCases { get; init; }
    public long SettlementsAwaitingApproval { get; init; }
    public long SettlementsUnresolved { get; init; }
    public double OldestSettlementSeconds { get; init; }
}

/// <summary>Numbers behind both the console's status page and the exported gauges, so the two always agree.</summary>
public sealed class OpsQueries(Db db, RecoveryOptions recovery)
{
    public async Task<OpsSnapshot> SnapshotAsync(CancellationToken ct = default) => (await db.SingleOrDefaultAsync<OpsSnapshot>("""
        select a.*, o.*, w.*, d.*, s.*, (select count(*) from recon.reconciliation_case where status = 'OPEN') as open_cases
        from (select count(*) as unresolved_attempts, count(*) filter (where created_at < now() - @Stuck) as stuck_attempts,
                     coalesce(extract(epoch from now() - min(created_at)), 0)::float8 as oldest_unresolved_seconds from pay.attempt where status in ('PENDING', 'UNKNOWN')) a,
             (select count(*) as outbox_backlog, greatest(0, coalesce(extract(epoch from now() - min(created_at)), 0))::float8 as outbox_oldest_seconds from ops.outbox where published_at is null) o,
             (select count(*) filter (where status = 'RECEIVED') as webhooks_waiting, count(*) filter (where status in ('CONFLICT', 'UNMATCHED')) as webhooks_rejected
                from pay.webhook_event where status in ('RECEIVED', 'CONFLICT', 'UNMATCHED')) w,
             (select count(*) filter (where status = 'PENDING') as deliveries_pending, count(*) filter (where status = 'DEAD') as deliveries_dead
                from ops.notification_delivery where status <> 'DELIVERED') d,
             (select count(*) filter (where status = 'OPEN') as settlements_awaiting_approval, count(*) filter (where status in ('LOCKED', 'PROCESSING', 'UNKNOWN')) as settlements_unresolved,
                     coalesce(extract(epoch from now() - min(approved_at)), 0)::float8 as oldest_settlement_seconds from settle.batch where status in ('OPEN', 'LOCKED', 'PROCESSING', 'UNKNOWN')) s
        """, new { Stuck = TimeSpan.FromMinutes(recovery.StuckAfterMinutes) }, ct))!;
}
