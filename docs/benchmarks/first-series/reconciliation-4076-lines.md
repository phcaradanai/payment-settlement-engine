# Reconciliation report

Synthetic statement `stm_000012`, seed 11.

| | |
|---|---|
| Statement lines | 4076 |
| Planted errors | 300 |
| Expected cases (planted plus their knock-on effects) | 334 |
| Lines matched | 3792 |
| Import, match and book | 941 ms |
| True positives / false positives / false negatives | 334 / 0 / 0 |
| Ledger invariants afterwards | all hold |

| Case | Expected | Opened | TP | FP | FN |
|---|--:|--:|--:|--:|--:|
| AMOUNT_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| CURRENCY_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| DUPLICATE | 50 | 50 | 50 | 0 | 0 |
| FEE_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| MISSING_INTERNAL | 50 | 50 | 50 | 0 | 0 |
| MISSING_PROVIDER | 50 | 50 | 50 | 0 | 0 |
| UNRESOLVED_STATUS | 34 | 34 | 34 | 0 | 0 |
