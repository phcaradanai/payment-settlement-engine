# ADR 0003: Refund, fee reversal and settlement policy

**Status:** accepted

## Fee

`fee = floor(amount * fee_bps / 10000)`, in satang. The merchant gets the remainder, so `fee + merchant share = amount` exactly. A fee of zero produces no fee posting.

## Refund limits

`PENDING` refunds count against the limit: `succeeded + pending + requested <= captured`, checked while holding the intent row lock. A `FAILED` refund releases its share. Two concurrent refunds therefore cannot both pass.

## Fee reversal

At posting time, under the intent lock:

```
reversal = floor(fee * cumulative_refunded / captured) - already_reversed
```

It is cumulative on purpose. Rounding each partial refund on its own drifts; this form always ends at exactly `fee` when the payment is fully refunded, in any number of parts.

## Refund after payout

Out of scope for the MVP. A payment that belongs to an active settlement batch rejects refunds with `409 payment_in_settlement`. There is no merchant receivable and no negative payable.

This includes batches still waiting for approval, so the approver signs exactly what was reviewed. The cost is that a refund must wait until the batch is cancelled. Cancelling an `OPEN` batch releases its payments.

## Settlement eligibility

A payment can enter a batch when **all** hold:

1. It is `CAPTURED` at or before the cutoff.
2. Its money arrived: its capture was matched against a provider statement, or [a correction](0007-corrections.md) booked it as received. Merchants are paid from money that arrived, so bank clearing cannot go negative.
3. It has no `PENDING` refund.
4. It is not in another active batch.
5. Its net amount is above zero.

Refund creation and batch creation both lock the intent row, so one of them always sees the other.

## Batch states

| From | Trigger | To |
|---|---|---|
| (none) | operator creates; items frozen | `OPEN` |
| `OPEN` | a **different** person approves | `LOCKED` |
| `OPEN` | cancel; items released | `CANCELLED` |
| `LOCKED` | worker starts payout | `PROCESSING` |
| `PROCESSING` | provider confirms | `PAID` + payout journal |
| `PROCESSING` | provider declines; items released | `FAILED` |
| `PROCESSING` | timeout | `UNKNOWN` |
| `UNKNOWN` | lookup resolves | `PAID` or `FAILED` |

- The payout reference is derived from the batch ID, so every retry of one batch uses the same reference.
- The payout journal is posted only on confirmation, never when the request is accepted. A failed payout therefore has nothing to reverse.
- `FAILED` is terminal. Its payments are released and go into a new batch with a new reference. A payment can appear in many batches over time, but in only one *active* batch: a partial unique index enforces it. The database also refuses to add a payment to an existing batch, and to release one before the batch is `CANCELLED` or `FAILED`.
