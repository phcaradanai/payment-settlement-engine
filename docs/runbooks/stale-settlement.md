# Stale settlement

**Signal:** alert "Settlement not finishing", or a batch that stays in `LOCKED`, `PROCESSING` or `UNKNOWN`.

| State | Meaning | Act |
|---|---|---|
| `OPEN` | Nobody has approved it. | Someone other than its creator approves or cancels it. Its payments cannot be refunded meanwhile. |
| `LOCKED` | Approved, not picked up. | Is the alert "Payout waits for money" on? Then see below. Otherwise start the worker. |
| `PROCESSING` | The payout request is on its way. | Wait. If the worker died, another one takes over with the same reference. |
| `UNKNOWN` | The request was sent and the answer is missing. | Restore the connection to the provider. The worker looks the reference up and finishes the batch. |
| `FAILED` | The provider declined. Nothing was posted and the payments are free again. | Read the reason, fix the cause, create a new batch. |

## A payout waits for money

**Signal:** alert "Payout waits for money", or "Payouts waiting for money in the bank" on the Operations page.

The bank account, less the payouts under way, holds less than this payout needs. Usually late refunds took money that merchants have not paid back yet. The provider was not asked, so nothing can go wrong by waiting.

1. Is a statement missing? Import it. Money that has arrived counts from then on, and the payout leaves by itself.
2. Otherwise look at Operations, Merchants: who owes us, and how much?
3. If merchants should not wait for that, transfer our own money to the account. **When it has arrived**, book it with a correction: debit bank clearing, credit platform funds. A second person approves it.
4. Lower the limit of a merchant whose debt grows and who sells nothing.

## Never

- Do not create a second batch for the same payments while one is `UNKNOWN`. The database refuses it, and that is the point.
- Do not book platform money that has not arrived. The next payout would then be sent from an empty account.
- Do not cancel an approved batch. Only `OPEN` can be cancelled, because after that the money may already be moving.

## Proven by

`Concurrent_creation_and_two_workers_pay_once`, `An_unknown_payout_posts_nothing_until_it_is_confirmed`, `Killing_the_worker_during_a_payout_ends_in_exactly_one_payout`, `A_payout_waits_until_the_bank_account_holds_enough_for_it`.
