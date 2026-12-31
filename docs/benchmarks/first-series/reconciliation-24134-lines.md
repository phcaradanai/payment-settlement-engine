# Reconciliation report

Synthetic statement `stm_000011`, seed 11.

| | |
|---|---|
| Statement lines | 24134 |
| Planted errors | 300 |
| Expected cases (planted plus their knock-on effects) | 338 |
| Lines matched | 23844 |
| Import, match and book | 11248 ms |
| True positives / false positives / false negatives | 338 / 2 / 0 |
| Ledger invariants afterwards | all hold |

| Case | Expected | Opened | TP | FP | FN |
|---|--:|--:|--:|--:|--:|
| AMOUNT_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| CURRENCY_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| DUPLICATE | 50 | 50 | 50 | 0 | 0 |
| FEE_MISMATCH | 50 | 50 | 50 | 0 | 0 |
| MISSING_INTERNAL | 50 | 52 | 50 | 2 | 0 |
| MISSING_PROVIDER | 50 | 50 | 50 | 0 | 0 |
| UNRESOLVED_STATUS | 38 | 38 | 38 | 0 | 0 |
