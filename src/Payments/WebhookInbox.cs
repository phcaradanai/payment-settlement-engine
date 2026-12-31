using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using Pse.Shared;

namespace Pse.Payments;

public sealed record ProviderEvent(string EventId, string ExternalId, string Kind, string Status, string ProviderRef, long AmountMinor, string Currency, string? Reason, DateTime? ProcessedAt)
{
    public ProviderOutcome ToOutcome() => new(ExternalId, Kind, Status, ProviderRef, AmountMinor, Currency, Reason, ProcessedAt);
}

public enum IntakeResult { Accepted, Duplicate }

/// <summary>
/// Intake verifies and stores, then the caller acknowledges. Processing happens later from the stored row,
/// so an acknowledged event can never be lost by a crash.
/// </summary>
public sealed class WebhookInbox(Db db, AttemptEngine attempts, ProviderOptions provider, TimeProvider clock, ILogger<WebhookInbox> log)
{
    private const int MaxTries = 6;

    public async Task<IntakeResult> ReceiveAsync(byte[] rawBody, string? signature)
    {
        var check = Signatures.Verify(rawBody, signature, provider.WebhookSecrets, clock.GetUtcNow());
        if (check != SignatureResult.Valid)
        {
            Telemetry.Webhooks.Add(1, new KeyValuePair<string, object?>("result", check.ToString().ToLowerInvariant()));
            throw new DomainException(401, check == SignatureResult.Expired ? "signature_expired" : "signature_invalid", "The webhook signature was not accepted.");
        }

        ProviderEvent e;
        try
        {
            e = Json.Read<ProviderEvent>(Encoding.UTF8.GetString(rawBody));
            if (string.IsNullOrEmpty(e.EventId) || string.IsNullOrEmpty(e.ExternalId) || string.IsNullOrEmpty(e.ProviderRef)) throw new JsonException("missing field");
        }
        catch (JsonException) { throw DomainException.Invalid("invalid_event", "The event body could not be read."); }

        var hash = SHA256.HashData(rawBody);
        var stored = await db.SingleOrDefaultAsync<(byte[] Hash, int Deliveries)>("""
            insert into pay.webhook_event (provider, event_id, payload_hash, payload, status) values ('mock', @EventId, @hash, @Payload::jsonb, 'RECEIVED')
            on conflict (provider, event_id) do update set deliveries = webhook_event.deliveries + 1
            returning payload_hash, deliveries
            """, new { e.EventId, hash, Payload = Encoding.UTF8.GetString(rawBody) });
        if (!CryptographicOperations.FixedTimeEquals(stored.Hash, hash))
        {
            await using var c = await db.OpenAsync();
            await Audit.WriteAsync(c, Actor.System, "webhook.event_id_reused", $"webhook:{e.EventId}", outcome: "CONFLICT", reason: "Same event ID, different body. The first one is kept.");
            Telemetry.Webhooks.Add(1, new KeyValuePair<string, object?>("result", "conflict"));
            throw DomainException.Conflict("event_id_reused", "This event ID was already received with a different body.");
        }
        var result = stored.Deliveries == 1 ? IntakeResult.Accepted : IntakeResult.Duplicate;
        Telemetry.Webhooks.Add(1, new KeyValuePair<string, object?>("result", result.ToString().ToLowerInvariant()));
        return result;
    }

    public async Task<int> ProcessAsync(int limit, CancellationToken ct)
    {
        var due = await db.QueryAsync<(string EventId, string Payload, int Tries)>("""
            update pay.webhook_event set tries = tries + 1, next_try_at = clock_timestamp() + interval '15 seconds'
            where (provider, event_id) in (select provider, event_id from pay.webhook_event where status = 'RECEIVED' and next_try_at <= clock_timestamp()
                                           order by next_try_at limit @limit for update skip locked)
            returning event_id, payload::text, tries
            """, new { limit }, ct);
        if (due.Count == 0) return 0;
        var events = due.Select(row => (row.EventId, row.Tries, Outcome: Json.Read<ProviderEvent>(row.Payload).ToOutcome())).ToList();
        var recorded = await attempts.AlreadyRecordedAsync([.. events.Select(e => e.Outcome)], ct);
        if (recorded.Count > 0)
            await db.ExecuteAsync("update pay.webhook_event set status = 'IGNORED', note = 'Outcome was already applied', processed_at = clock_timestamp() where provider = 'mock' and event_id = any(@Ids)",
                new { Ids = events.Where(e => recorded.Contains(e.Outcome)).Select(e => e.EventId).ToArray() }, ct);

        // Everything else changes something. The event is closed in the transaction that applies it.
        await Parallel.ForEachAsync(events.Where(e => !recorded.Contains(e.Outcome)), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (e, _) =>
        {
            try { await ApplyAsync(e.EventId, e.Tries, e.Outcome); }
            // One event that cannot be applied must not hold back the others that were taken with it.
            catch (Exception error) when (!ct.IsCancellationRequested) { log.LogError(error, "Webhook {EventId} could not be applied. It is tried again", e.EventId); }
        });
        return due.Count;
    }

    private Task ApplyAsync(string eventId, int tries, ProviderOutcome outcome) => attempts.ApplyAsync(outcome, (c, result) =>
    {
        var (status, note) = result switch
        {
            ApplyResult.Applied => ("PROCESSED", "Outcome applied"),
            ApplyResult.AlreadyApplied => ("IGNORED", "Outcome was already applied"),
            ApplyResult.StillPending => ("IGNORED", "Not a final outcome"),
            ApplyResult.Conflict => ("CONFLICT", "Contradicts the recorded outcome; nothing changed"),
            // Kept and retried rather than dropped, in case the event is ahead of us.
            _ => tries >= MaxTries ? ("UNMATCHED", "No attempt with this external ID") : ("RECEIVED", "No attempt with this external ID yet"),
        };
        return c.ExecuteAsync("""
            update pay.webhook_event set status = @status, note = @note, processed_at = case when @status = 'RECEIVED' then null else clock_timestamp() end,
                   next_try_at = clock_timestamp() + make_interval(secs => power(2, tries))
            where provider = 'mock' and event_id = @eventId
            """, new { status, note, eventId });
    });
}
