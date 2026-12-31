# ADR 0005: Spread the balance rows of the two busiest accounts

**Status:** accepted, after measuring

## Problem

Every capture and refund updates the balance of provider clearing, and almost all of them fee revenue. With one balance row per account, every capture in the system waits for the same row lock, and the lock is held until the transaction before it has committed. Those two rows alone limit the whole system, however many cores it has.

The first load trial showed it: at 100 requests per second, up to 60 sessions queued for a row lock at once, and answers took longer and longer for as long as the load lasted.

## Decision

- `ledger.account.hot` marks the two platform accounts that every payment touches.
- Their balance is spread over 16 rows in `ledger.balance_slot`. A journal picks its slot from a hash of its business event ID.
- `ledger.account_balance` is now a view that adds the slots up. Every reader keeps working and always sees one number per account.
- Merchant accounts keep a single row, because their "never negative" rule is checked on that row. Bank clearing keeps one as well: only statements and payouts touch it.

## What a slot must not weaken

| Rule | Why it still holds |
|---|---|
| Balance = sum of postings | Same transaction as before. `verify` compares the postings with the sum of the slots. |
| Merchant accounts never negative | They are not spread. The `CHECK` on their row is unchanged. |
| No correction takes fee revenue or bank clearing below zero | Since [ADR 0008](0008-refunds-after-payout.md) facts may: a late refund that the provider has made is booked, also when that is bad. A single slot of fee revenue may be negative in any case; only the sum has a meaning. A manual adjustment is a decision and may not, so an adjustment locks **all** slots in order and is checked against the total, and since [ADR 0007](0007-corrections.md) also against the fees that refunds may still return. |
| No deadlocks | One lock order for everyone: account ID, then slot. |

Two tests cover this: `Hot_accounts_spread_over_slots_and_still_add_up` and `Racing_adjustments_cannot_overdraw_fee_revenue_although_its_balance_is_spread`.

## Rejected

- **Updating balances later, in batches.** Faster still, but the balance would be out of date, and "the projection equals the postings" would only be true sometimes.
- **`synchronous_commit = off`.** It would hide the problem by accepting that a confirmed payment can disappear in a power cut.
- **No balance row for hot accounts, always add up the postings.** Reading would get slower with every payment.

## Result

Measured with the same code and data, one slot against sixteen, taking turns: see [benchmarks](../benchmarks/README.md#one-balance-row-against-sixteen).
