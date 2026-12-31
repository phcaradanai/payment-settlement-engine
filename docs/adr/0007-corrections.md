# ADR 0007: What a manual correction may do

**Status:** accepted, after a review found that corrections knew nothing about payouts and statements

## Problem

Every journal except one kind belongs to a payment, a refund, a statement or a payout, and is checked against it. A correction belongs to nothing. Two people had to agree on it, and it could not make a balance negative. That was the whole protection, and it left three ways to do harm with a correction that both people thought was right:

1. **It could take money that was already on its way out.** A batch of 9,700 is approved, a correction takes 100 from the same merchant, and the provider pays 9,700. The payout is real and its journal is refused, because the merchant's balance would go below zero. The batch then stays open until somebody posts the opposite correction.
2. **It could give away a fee that a refund still returns.** The next full refund makes fee revenue negative.
3. **It could book money that a statement books too.** A correction moves a mismatched payment from provider clearing to the bank. The payment itself was still "not received", so the merchant was never paid, and the provider's corrected line later moved the same money again. `verify` stayed green, because it took corrections at their word.

## Decision

**A correction may only take what no payment needs.** After posting, one statement compares each account that lost something with what unfinished payments still need from it:

| Account | Needed |
|---|---|
| Merchant payable | The net of every captured payment that is not paid out |
| Fee revenue | The fee, less what was returned, of the same payments |
| Bank clearing | For received payments not paid out: everything that has not been refunded yet. For paid ones: refunds the provider has not taken yet. |
| Merchant receivable (since [ADR 0008](0008-refunds-after-payout.md)) | What unfinished batches keep back |

What is left is what the platform has earned, and what earlier corrections added. So a merchant's balance can be reduced only by as much as earlier corrections increased it.

**Provider clearing changes only when one payment's money arrives.** A correction that touches it has to come from the reconciliation case of that payment, for the full amount, and only once. Approving it marks the payment or refund as received, exactly like a matched line. The payment can then be paid out, and a line that arrives later becomes a `DUPLICATE` case. If the bank received less, the difference is booked on fee revenue in the same journal: the platform bears it, not the merchant.

**One at a time.** Imports, reruns and approvals take the same advisory lock. They all decide whether money that arrived is already booked.

All of this is checked when a correction is proposed, so the person who made the mistake hears about it, and enforced when it is approved.

## Checked afterwards

`verify` now takes corrections from the approved proposals and not from the ledger, so a correction journal that nobody approved is reported. `received_from_one_source` counts matched lines and corrections per operation: the sum has to be one for received money and zero for the rest.

## What this costs

- Approving reads every captured payment while it holds the balances. That is acceptable for something two people do by hand, and wrong for anything automatic.
- **Marking money as received cannot be undone.** If it never arrived, the loss can still be booked against earned fees. Whoever proposes or approves it has to look at the bank account first, and the console tells both.
- Money the provider sent by mistake, such as a payment transferred twice, cannot be parked in provider clearing.
- A credit to a merchant is not paid out. Batches contain payments only.

## Proven by

`CorrectionReserveTests` and `CorrectionReceiptTests`, among them `A_correction_cannot_take_what_a_payout_under_way_needs` and `An_approval_and_an_import_never_book_the_same_payment_twice`.
