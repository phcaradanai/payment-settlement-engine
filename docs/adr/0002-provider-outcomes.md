# ADR 0002: Provider calls and unknown outcomes

**Status:** accepted

## The three steps

1. **Transaction 1** locks the intent, checks the transition, writes an `attempt` row with a unique `external_id`, and moves the intent to `*_PENDING`. Commit.
2. **Call the provider** with no database transaction open and a bounded timeout.
3. **Transaction 2** applies the outcome: attempt, intent, journal, outbox event and stored idempotent response, all or nothing.

## One path applies outcomes

The synchronous response, the webhook and the recovery lookup all end in the same function, `AttemptEngine.ApplyAsync`. It locks the attempt first. A second delivery of the same outcome finds the attempt already final and does nothing. The journal's unique `business_event_id` is the second barrier.

## A timeout is not a failure

- A timeout, a dropped connection or a 5xx marks the **attempt** `UNKNOWN`. The **intent** stays `*_PENDING`, because nothing has been decided about it.
- The worker looks the attempt up by `external_id`.
  - Found and final: apply it.
  - Found and still pending: check again later.
  - **Not found:** also not a failure, since the first request may still be in flight. The worker resends with the *same* `external_id`; the provider deduplicates on it.
- An attempt is never failed because of age. After `Recovery:StuckAfter` it is reported as stuck, in metrics and in the console, and stays `UNKNOWN`.

## Contradicting outcomes

If an attempt is already final and a *different* final outcome arrives, nothing is changed. The event is stored as `CONFLICT`, audited and counted.

## Intent transitions

| From | Trigger | To |
|---|---|---|
| `CREATED` | authorize requested | `AUTH_PENDING` |
| `CREATED` | void (no provider call, nothing was reserved) | `VOIDED` |
| `AUTH_PENDING` | provider approved | `AUTHORIZED` |
| `AUTH_PENDING` | provider declined | `FAILED` |
| `AUTHORIZED` | capture requested | `CAPTURE_PENDING` |
| `AUTHORIZED` | void requested | `VOID_PENDING` |
| `CAPTURE_PENDING` | provider approved | `CAPTURED` + journal |
| `CAPTURE_PENDING` | provider **declined** | `AUTHORIZED` |
| `VOID_PENDING` | provider approved | `VOIDED` |
| `VOID_PENDING` | provider declined | `AUTHORIZED` |

`FAILED`, `VOIDED` and `CAPTURED` are terminal for the intent. Refund progress is derived from the refund rows.

A declined capture returns to `AUTHORIZED` because the provider still holds the reservation. Moving to `FAILED` would strand it with no way to void it.

Each intent has at most one successful capture. It may be for less than the authorized amount; the rest is not captured later.
