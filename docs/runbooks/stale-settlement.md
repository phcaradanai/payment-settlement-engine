# Stale settlement

**Signal:** alert "Settlement not finishing", or a batch that stays in `LOCKED`, `PROCESSING` or `UNKNOWN`.

| State | Meaning | Act |
|---|---|---|
| `OPEN` | Nobody has approved it. | Someone other than its creator approves or cancels it. Its payments cannot be refunded meanwhile. |
| `LOCKED` | Approved, not picked up. | Start the worker. |
| `PROCESSING` | The payout request is on its way. | Wait. If the worker died, another one takes over with the same reference. |
| `UNKNOWN` | The request was sent and the answer is missing. | Restore the connection to the provider. The worker looks the reference up and finishes the batch. |
| `FAILED` | The provider declined. Nothing was posted and the payments are free again. | Read the reason, fix the cause, create a new batch. |

## Never

- Do not create a second batch for the same payments while one is `UNKNOWN`. The database refuses it, and that is the point.
- Do not cancel an approved batch. Only `OPEN` can be cancelled, because after that the money may already be moving.

## Proven by

`Concurrent_creation_and_two_workers_pay_once`, `An_unknown_payout_posts_nothing_until_it_is_confirmed`, `Killing_the_worker_during_a_payout_ends_in_exactly_one_payout`.
