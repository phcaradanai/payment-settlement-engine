# Reconciliation report

Synthetic statement `stm_000004`, seed 7.

| | |
|---|---|
| Statement lines | 36 |
| Planted errors | 12 |
| Expected cases (planted plus their knock-on effects) | 15 |
| Lines matched | 23 |
| Import, match and book | 45 ms |
| True positives / false positives / false negatives | 15 / 0 / 0 |
| Ledger invariants afterwards | all hold |

| Case | Expected | Opened | TP | FP | FN |
|---|--:|--:|--:|--:|--:|
| AMOUNT_MISMATCH | 2 | 2 | 2 | 0 | 0 |
| CURRENCY_MISMATCH | 2 | 2 | 2 | 0 | 0 |
| DUPLICATE | 2 | 2 | 2 | 0 | 0 |
| FEE_MISMATCH | 2 | 2 | 2 | 0 | 0 |
| MISSING_INTERNAL | 2 | 2 | 2 | 0 | 0 |
| MISSING_PROVIDER | 2 | 2 | 2 | 0 | 0 |
| UNRESOLVED_STATUS | 3 | 3 | 3 | 0 | 0 |
