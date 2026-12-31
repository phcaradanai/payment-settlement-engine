# Every load run of the third series

Written by `tools bench-report` from the files in [raw](raw). The number after `r` is requests per second, the last one is the repetition. While they ran, the names began with `p`, so the files still contain those names.

## Every run

Times in ms. *Total* is what the client waited; *own* leaves out the wait for the simulated provider. CPU is the average in percent of one core.

| Run | Flows done / due | Accepted requests/s | Journals/s | Total p50 | Total p95 | Total p99 | Own p95 | Own p99 | Other containers' CPU | Target |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|---|
| r100-1 | 900 / 900 | 99.9 | 24.8 | 52 | 241 | 745 | 177 | 563 | 264 | met |
| r100-2 | 901 / 900 | 100.1 | 24.6 | 36 | 274 | 948 | 194 | 944 | 138 | met |
| r100-3 | 900 / 900 | 100.0 | 25.0 | 51 | 317 | 587 | 200 | 531 | 96 | met |
| r25-1 | 226 / 225 | 25.1 | 6.2 | 42 | 233 | 732 | 163 | 502 | 123 | met |
| r25-2 | 226 / 225 | 25.0 | 6.3 | 12 | 132 | 479 | 78 | 407 | 79 | met |
| r25-3 | 226 / 225 | 25.1 | 6.3 | 22 | 184 | 1016 | 113 | 887 | 63 | met |
| r250-1 | 2251 / 2250 | 249.6 | 58.2 | 59 | 563 | 1065 | 465 | 940 | 335 | **missed: p95** |
| r250-2 | 2251 / 2250 | 250.1 | 61.6 | 27 | 153 | 273 | 88 | 166 | 90 | met |
| r250-3 | 2251 / 2250 | 250.1 | 62.4 | 28 | 181 | 488 | 130 | 374 | 62 | met |

## What the system was doing

*Lock waiters* is the average number of sessions waiting for a row lock, which equals seconds spent waiting per second. *To final* runs from the durable attempt to its final outcome. *Drain* is the time after the load until nothing was in flight.

| Run | Lock waiters | To final p50 | To final p95 | To final p99 | To final max | Oldest unpublished event (s) | Drain (s) | CPU db | CPU api | CPU worker | CPU provider | Memory db / api / worker (MiB) | Duplicate captures | Broken invariants |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| r100-1 | 0.31 | 52 | 246 | 457 | 3798 | 2.0 | 0.1 | 118 | 66 | 17 | 23 | 500 / 103 / 68 | 0 | 0 |
| r100-2 | 0.08 | 50 | 207 | 336 | 2223 | 2.8 | 0.1 | 99 | 59 | 10 | 23 | 695 / 137 / 77 | 0 | 0 |
| r100-3 | 0.12 | 49 | 188 | 281 | 2641 | 2.5 | 0.1 | 100 | 57 | 10 | 23 | 661 / 131 / 80 | 0 | 0 |
| r25-1 | 0.01 | 53 | 150 | 511 | 2831 | 2.8 | 0.1 | 83 | 50 | 19 | 28 | 253 / 93 / 66 | 0 | 0 |
| r25-2 | 0.00 | 49 | 96 | 243 | 2774 | 2.4 | 0 | 28 | 16 | 6 | 9 | 666 / 129 / 77 | 0 | 0 |
| r25-3 | 0.02 | 50 | 135 | 254 | 2773 | 2.1 | 0.1 | 23 | 15 | 6 | 9 | 755 / 125 / 80 | 0 | 0 |
| r250-1 | 0.49 | 65 | 262 | 544 | 3899 | 2.9 | 0.2 | 179 | 95 | 21 | 46 | 625 / 123 / 74 | 0 | 0 |
| r250-2 | 0.19 | 51 | 133 | 278 | 506 | 0.7 | 0.1 | 139 | 109 | 16 | 43 | 746 / 134 / 79 | 0 | 0 |
| r250-3 | 0.21 | 49 | 137 | 265 | 935 | 0.9 | 0.1 | 128 | 106 | 14 | 43 | 749 / 149 / 79 | 0 | 0 |

## By operation

Median over the runs of each kind.

| Runs | Operation | Requests | Total p50 | Total p95 | Total p99 | Own p95 | Own p99 |
|---|---|--:|--:|--:|--:|--:|--:|
| r100 | create | 2701 | 6 | 479 | 784 | 479 | 784 |
| r100 | authorize | 2701 | 58 | 483 | 877 | 342 | 728 |
| r100 | capture | 2700 | 61 | 378 | 617 | 260 | 419 |
| r100 | duplicate | 675 | 56 | 240 | 560 | 188 | 392 |
| r100 | refund | 675 | 69 | 312 | 704 | 207 | 600 |
| r100 | read | 2700 | 4 | 53 | 134 | 53 | 134 |
| r100 | list | 1350 | 2 | 21 | 75 | 21 | 75 |
| r25 | create | 678 | 6 | 267 | 1258 | 267 | 1258 |
| r25 | authorize | 678 | 58 | 307 | 1265 | 165 | 586 |
| r25 | capture | 677 | 63 | 217 | 291 | 136 | 170 |
| r25 | duplicate | 171 | 11 | 143 | 1305 | 84 | 1251 |
| r25 | refund | 168 | 73 | 183 | 384 | 124 | 262 |
| r25 | read | 677 | 4 | 21 | 52 | 21 | 52 |
| r25 | list | 338 | 2 | 7 | 17 | 7 | 17 |
| r250 | create | 6753 | 7 | 102 | 484 | 102 | 484 |
| r250 | authorize | 6753 | 61 | 297 | 504 | 184 | 350 |
| r250 | capture | 6745 | 65 | 316 | 623 | 208 | 456 |
| r250 | duplicate | 1687 | 15 | 169 | 425 | 148 | 340 |
| r250 | refund | 1684 | 74 | 266 | 489 | 181 | 333 |
| r250 | read | 6745 | 4 | 43 | 259 | 43 | 259 |
| r250 | list | 3373 | 2 | 21 | 61 | 21 | 61 |
