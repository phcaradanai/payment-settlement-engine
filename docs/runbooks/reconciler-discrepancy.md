# Reconciler discrepancy

## A reconciliation case is open

**Meaning:** a provider statement and our records disagree about one operation. No journal was posted for that line, and the payment cannot be paid out.

| Case | First question | Usual end |
|---|---|---|
| `MISSING_INTERNAL` | Is the reference ours at all? Was the database restored recently? | Provider corrects its statement. There is no payment to receive, so provider clearing cannot be corrected here. |
| `MISSING_PROVIDER` | Is it in the next statement? | A later line matches it, or a correction if the bank has the money |
| `DUPLICATE` | Did the provider really pay twice? Was the payment received through a correction? | Close with a reason; the money is already booked, or the first line has its own case |
| `AMOUNT_MISMATCH`, `CURRENCY_MISMATCH` | Which side does the payment's history support? | Corrected line, or a correction |
| `FEE_MISMATCH` | Did the contract change? The model has no provider fee. | Provider corrects it, or a correction that books the fee as our loss |
| `UNRESOLVED_STATUS` | Has the attempt finished since? | Press "Match open lines again" once it has |

Closing a case needs a reason and is audited. It **never** moves money and never marks the line as matched. A case whose line now fails for another reason opens again by itself; the audit trail has the earlier resolution.

### When the money arrived and no line will ever match it

1. **Look at the bank account.** This step cannot be undone later.
2. Press "Propose a correction" on the case and enter what really arrived. The journal takes the full amount out of provider clearing and books any difference on our fees.
3. A second person approves it. The payment then counts as received and can be paid out. A line that still arrives for it becomes a `DUPLICATE` case and moves nothing.

| Refused with | Meaning |
|---|---|
| `needed_by_payments` | The accounts do not hold that much beyond what open payments need. The message says how much is free. |
| `amount_must_match` | Provider clearing has to change by the full amount of the payment. |
| `already_received`, `capture_not_received`, `payment_unresolved` | The money is already booked, or its payment comes first, or the provider has not confirmed it to us. |
| `case_required`, `no_payment_behind_case` | Only the case of one of our payments can change provider clearing. |

## The ledger check has stopped

**Signal:** alert "Ledger check has stopped" or "Backlog numbers are old", or the console says "The books cannot be checked". Nothing is known to be wrong, and nothing would be reported if it were.

1. Run `make verify`. If it fails too, the database is the problem: see [Database outage and restore](backup-restore.md).
2. Otherwise read the worker's log: `docker compose --env-file .env -f deploy/compose/compose.yml logs --tail 50 worker`. "verify failed" and "sampler failed" name the reason.
3. The alerts end by themselves with the next complete check. Until then, no other alert can be trusted.

## A ledger invariant is broken

**Signal:** alert "Ledger invariant broken", or `make verify` lists a violation. This must never happen. Treat it as an incident.

1. **Stop money from leaving:** `docker compose --env-file .env -f deploy/compose/compose.yml stop worker`. Payouts stop. Payments continue.
2. Run `make verify` and keep the output. It names the check and one example.
3. Take a backup before touching anything.
4. Find the cause:
   - `journal_balanced`, `projection_exists`: someone with owner rights changed the database.
   - `projection_equals_postings`: the balance rows and the postings differ. The postings are the truth.
   - `control_account_matches_business`: a journal exists without its payment, or the other way round.
   - `received_from_one_source`: money was booked as received twice, or without a matched line or correction.
   - `adjustment_is_approved`: a correction was posted without a proposal that a second person approved.
5. Correct with an adjustment, not with SQL. If the projection alone is wrong, fix it in a reviewed migration that recomputes it from the postings.
6. Start the worker again when `make verify` is clean.

## Proven by

`Planted_errors_are_found_exactly_across_two_statements`, `A_mismatch_posts_nothing_blocks_payout_and_a_corrected_line_later_matches`, `A_correction_books_the_money_of_a_mismatched_payment_once_and_lets_it_be_paid_out`, `Verify_reports_damage_that_bypassed_every_constraint`, `Verify_names_the_check_for_each_kind_of_damage`, `The_age_of_the_last_ledger_check_grows_when_the_check_fails`, `make reconcile-demo`.
