# ADR 0008: Refunding a payment that was already paid out

**Status:** accepted. Replaces "Refund after payout" in [ADR 0003](0003-refunds-and-settlement.md).

## Problem

Customers return things weeks later. By then the merchant has the money, and until now such a refund was refused. No shop can work with that.

The money has to come from somewhere at once: the provider takes the whole refund out of what it sends us next, and the merchant's share is no longer with us. So for a while the merchant owes it to us. That is a loan, small or large, and a merchant who stops selling never pays it back.

## Decision

**The merchant owes us their share, in an account of its own.** `merchant_receivable:{merchant}` is an asset. A negative payable would have hidden the debt inside the sum we owe others.

| Event, for 100.00 with a 3% fee | Debit | Credit |
|---|---|---|
| Refund after payout | Merchant receivable 97.00, fee revenue 3.00 | Provider clearing 100.00 |
| Provider's statement takes it back | Provider clearing 100.00 | Bank 100.00 |
| Next payout, of payments worth 485.00 | Merchant payable 485.00 | Bank 388.00, merchant receivable 97.00 |

**The next payout is smaller by the debt.** A batch says what its payments are worth (`gross_minor`), what is kept back (`recovered_minor`) and what leaves the bank (`amount_minor`). The approver confirms the last one, as before. If the debt is as large as the payments, there is nothing to pay out and no batch: `422 owed_by_merchant`.

**Every debt needs cover, whatever happens next.** The rule for each merchant is one line:

> what we owe them (payments in unfinished settlements do not count) + the limit − what they owe us ≥ 0, with every refund that still waits for an answer counted as if it had succeeded.

Three things can break it, so three things check it, all under the same lock on the merchant:

- **A late refund** adds to the debt.
- **An ordinary refund** takes away what covers the debt. A merchant without a debt never notices this rule: what we owe them for a payment is always enough to refund it.
- **A settlement** takes payments out of what covers a late refund that the provider has not answered yet. Until it does, `409 refund_unconfirmed`.

A refund counts with the merchant's share, without the fee that goes back with it. Refused refunds answer `409 refund_not_covered`. The limit is zero for a new merchant, so nobody lends money by accident. Only an approver changes it, with a reason, and it is audited.

**A payout needs money in the bank.** Late refunds can leave less in the bank than merchants are owed. A payout is therefore sent only if the bank account, less the payouts under way, covers it. PostgreSQL checks that at the moment the request is about to leave, because after that the money may be gone. Until then the batch waits as `LOCKED`, and an alert says so.

**`platform_funds` is our own money in the pool.** Two people book it with a correction: when we put money in to bridge a shortage, and when we give up a debt. Giving up a debt takes the lock on the merchant too. Otherwise a settlement made at the same moment would take back a debt that is gone, and the payout that the provider then confirms could never be booked.

**While a settlement is under way, a refund still waits** (`409 payment_in_settlement`). The approver signs exactly what they saw.

## Consequences

- Bank clearing and fee revenue may now be negative in the ledger. It records what happened, also when that is bad. What must not happen is refused earlier: refunds without cover, payouts without money, and corrections that take what payments need.
- `verify` has new checks: a late refund belongs to a payment that was paid out (`late_refund_was_paid_out`), and nothing is kept back that is not owed (`recovery_is_owed`).
- Refunds of one merchant wait for each other for the moment it takes to write them down, not while the provider is asked. Those of different merchants do not wait.
- A late refund whose line in the provider's statement is wrong is booked with a correction. If the bank account holds less than the refund, the correction is refused until our own money has been put in. A correction is a decision, and may not take an account below zero.
- **The migration that brings this in is not one that old copies survive.** They look for "the account of this merchant" and would now find two. Stop the API and the worker of the release before it, migrate, start the new ones.
- Interest, collection letters and reserves held back in advance are not there. A merchant who owes money and sells nothing more has to be asked by a person.

## Proven by

`LateRefundTests`, among them `Refunds_at_the_same_moment_cannot_together_exceed_what_covers_them`, `Late_and_ordinary_refunds_at_the_same_moment_cannot_count_on_the_same_money`, `Nothing_is_paid_out_that_a_refund_without_an_answer_still_counts_on`, `A_debt_cannot_be_given_up_and_taken_back_at_the_same_moment`, `A_batch_that_is_cancelled_or_refused_leaves_the_debt_to_the_next_one`, `Two_batches_of_one_merchant_do_not_take_the_same_debt_back_twice` and `A_payout_waits_until_the_bank_account_holds_enough_for_it`. An independent review of the first version found the second, third and fourth of these cases, which that version got wrong.
