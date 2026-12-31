using Pse.Payments;
using Pse.Shared;

namespace Pse.Worker;

/// <summary>
/// Removes finished operational rows. Anything a person may still have to look at stays: unpublished events, notifications that
/// gave up, and webhooks that contradicted the record or matched nothing. Financial records are not touched at all.
/// </summary>
public sealed class Retention(Db db, WorkerOptions options)
{
    /// <returns>Rows removed. The caller repeats until nothing is left, so no single transaction gets large.</returns>
    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var removed = await Idempotency.PurgeAsync(db, TimeSpan.FromHours(options.IdempotencyRetentionHours), ct);
        var age = new { Age = TimeSpan.FromDays(options.EventRetentionDays) };
        removed += await db.ExecuteAsync("delete from ops.outbox where id in (select id from ops.outbox where created_at < now() - @Age and published_at is not null limit 1000)", age, ct);
        removed += await db.ExecuteAsync("delete from ops.inbox where (consumer, event_id) in (select consumer, event_id from ops.inbox where received_at < now() - @Age limit 1000)", age, ct);
        removed += await db.ExecuteAsync("delete from ops.notification_delivery where id in (select id from ops.notification_delivery where created_at < now() - @Age and status = 'DELIVERED' limit 1000)", age, ct);
        removed += await db.ExecuteAsync("""
            delete from pay.webhook_event where (provider, event_id) in (
                select provider, event_id from pay.webhook_event where received_at < now() - @Age and status in ('PROCESSED', 'IGNORED') limit 1000)
            """, age, ct);
        // Who signed in and when stays in the audit trail.
        removed += await db.ExecuteAsync("delete from pay.staff_session where id in (select id from pay.staff_session where expires_at < now() - @Age limit 1000)", age, ct);
        return removed;
    }
}
