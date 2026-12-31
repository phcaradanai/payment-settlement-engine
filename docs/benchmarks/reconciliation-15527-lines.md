# Reconciliation report

Synthetic statement `stm_000001`, seed 11.

| | |
|---|---|
| Statement lines | 15527 |
| Planted errors | 300 |
| Expected cases (planted plus their knock-on effects) | 342 |
| Lines matched | 15235 |
| Import, match and book | 4112 ms |
| True positives / false positives / false negatives | 342 / 0 / 0 |
| Ledger invariants afterwards | all hold |

| Case | Expected | Opened | TP | FP | FN |
|---|--:|--:|--:|--:|--:|
| AMOUNT_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| CURRENCY_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| DUPLICATE | 50 | 50 | 50 | 0 | 0 |
| FEE_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| MISSING_INTERNAL | 50 | 50 | 50 | 0 | 0 |
| MISSING_PROVIDER | 50 | 50 | 50 | 0 | 0 |
| UNRESOLVED_STATUS | 42 | 42 | 42 | 0 | 0 |
