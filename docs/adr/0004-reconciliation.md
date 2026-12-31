# ADR 0004: Reconciliation policy

**Status:** accepted

## What posts "provider settlement received"

A matched statement line. Each reconciliation run groups its newly matched lines by provider batch reference and posts one journal per group: debit bank clearing, credit provider clearing, for captures minus refunds. If refunds exceed captures the sides swap.

A line that does not match posts nothing. It raises a case.

## Matching

Key: provider reference and kind. Then currency, amount and fee must agree. Statements are accepted from configured sources only (`Reconciliation:Sources`), because the statements of a misspelled source would list none of our payments and report every one as missing.

| Case | Meaning |
|---|---|
| `MISSING_INTERNAL` | The statement has a line we have no record of. |
| `MISSING_PROVIDER` | We have a confirmed operation inside the statement's coverage, and no line for it. |
| `DUPLICATE` | A second line for an operation that is already received or already listed, or the same line again. A corrected line that keeps its reference is not a duplicate. |
| `AMOUNT_MISMATCH` | Gross, or gross - fee = net, disagrees. |
| `CURRENCY_MISMATCH` | Currency disagrees. |
| `FEE_MISMATCH` | The provider charged a fee. The simulated contract has none. |
| `UNRESOLVED_STATUS` | The provider reports it as final, but our attempt is not final yet. |

Coverage compares the **provider's** processing time with the statement's `coverage_through`, so clock differences between the two systems do not create false cases.

## Resolution

Resolving a case needs a reason and is audited. It **never** posts a journal and never marks a line as matched. When the provider sends a corrected line in a later statement, that line matches normally, also under its old reference.

Lines that waited for our own side (`MISSING_INTERNAL`, `UNRESOLVED_STATUS`) are looked at again in every run. If such a line now fails for another reason, its case changes to that reason and opens again, even if somebody had closed it. The audit trail keeps the earlier resolution.

If money really must move, an operator proposes a ledger adjustment and a different person approves it. It is posted as a new compensating journal. If it books the money of the payment behind the case, that payment counts as received from then on. [ADR 0007](0007-corrections.md) has the rules.

## Limitation

Provider fees are fixed at zero, because the accounting model has no provider-fee expense account. A non-zero fee is reported, not absorbed.
