# Duplicate and contradicting events

**Signal:** Console, Operations, "Provider events" shows more than one delivery, or the status `CONFLICT` or `UNMATCHED`.

## A repeated or late event

Normal. Providers deliver at least once and in any order. The event is stored once by its event ID, its delivery count goes up, and an outcome that is already applied changes nothing. **Do nothing.**

## `CONFLICT`

The provider reported a *different* final outcome for something that is already final, for example "declined" after "captured". Nothing was changed.

1. Read the event and the payment's provider attempts side by side.
2. Ask the provider for its current state of that `external_id`.
3. Wait for the statement. It lists what the provider really did, and the reconciler raises a case if that differs from our record.
4. If our record is wrong, propose the correction from that case and name the event in its reason. A second person approves it. Without a case, a correction cannot change provider clearing.

## `UNMATCHED`

The event names an `external_id` we do not know, and retrying did not help. Either the provider mixed up accounts, or our database was restored to a point before the attempt. In the second case follow [Database outage and restore](backup-restore.md).

## Invalid signatures

Rejected with `401`, counted in `pse_webhooks_received_total{result="mismatch"}` and not stored. A sudden stream of them means a rotated secret on the provider's side: put the new secret in `PSE_WEBHOOK_SECRET`, the old one in `PSE_WEBHOOK_SECRET_PREVIOUS`, and restart the API. Both are accepted until you remove the old one.

## Proven by

`Duplicate_and_late_webhooks_change_nothing`, `A_signed_event_that_contradicts_the_record_changes_nothing_and_is_kept_for_people`, `Webhook_intake_checks_signature_age_and_reuse`.
