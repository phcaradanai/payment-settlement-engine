# Every load run of the second series

Written by `tools bench-report` from the files in [raw](raw). The number after `r` is requests per second, the last one is the repetition. The first series is in [first-series/runs.md](first-series/runs.md).

## Every run

Times in ms. *Total* is what the client waited; *own* leaves out the wait for the simulated provider. CPU is the average in percent of one core.

| Run | Flows done / due | Accepted requests/s | Journals/s | Total p50 | Total p95 | Total p99 | Own p95 | Own p99 | Other containers' CPU | Target |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|---|
| r100-1 | 900 / 900 | 100.0 | 24.7 | 9 | 68 | 87 | 20 | 33 | 153 | met |
| r100-2 | 901 / 900 | 100.1 | 20.8 | 9 | 71 | 91 | 24 | 37 | 130 | met |
| r100-3 | 900 / 900 | 100.0 | 24.2 | 10 | 72 | 114 | 25 | 57 | 101 | met |
| r25-1 | 226 / 225 | 25.1 | 6.3 | 7 | 62 | 65 | 16 | 19 | 72 | met |
| r25-2 | 226 / 225 | 25.1 | 6.2 | 8 | 66 | 75 | 20 | 28 | 48 | met |
| r25-3 | 226 / 225 | 25.1 | 6.3 | 13 | 90 | 133 | 39 | 65 | 111 | met |
| r250-1 | 2251 / 2250 | 250.1 | 62.0 | 40 | 179 | 278 | 106 | 186 | 136 | met |
| r250-2 | 2251 / 2250 | 250.1 | 62.2 | 23 | 131 | 175 | 65 | 99 | 11 | met |
| r250-3 | 2251 / 2250 | 250.1 | 62.2 | 18 | 110 | 163 | 53 | 98 | 164 | met |

## What the system was doing

*Lock waiters* is the average number of sessions waiting for a row lock, which equals seconds spent waiting per second. *To final* runs from the durable attempt to its final outcome. *Drain* is the time after the load until nothing was in flight.

| Run | Lock waiters | To final p50 | To final p95 | To final p99 | To final max | Oldest unpublished event (s) | Drain (s) | CPU db | CPU api | CPU worker | CPU provider | Memory db / api / worker (MiB) | Duplicate captures | Broken invariants |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| r100-1 | 0.02 | 49 | 58 | 75 | 145 | 0.2 | 0.1 | 54 | 53 | 9 | 23 | 187 / 94 / 63 | 0 | 0 |
| r100-2 | 0.03 | 49 | 58 | 71 | 300 | 0.2 | 0.1 | 55 | 36 | 7 | 16 | 497 / 119 / 63 | 0 | 0 |
| r100-3 | 0.05 | 49 | 61 | 88 | 127 | 0.3 | 0.1 | 70 | 56 | 9 | 23 | 321 / 128 / 64 | 0 | 0 |
| r25-1 | 0.00 | 48 | 51 | 56 | 318 | 0.3 | 0.1 | 19 | 25 | 6 | 13 | 149 / 85 / 59 | 0 | 0 |
| r25-2 | 0.01 | 49 | 55 | 73 | 237 | 0.4 | 0.1 | 21 | 14 | 6 | 9 | 482 / 116 / 65 | 0 | 0 |
| r25-3 | 0.01 | 51 | 87 | 109 | 171 | 0.3 | 0.1 | 31 | 20 | 7 | 10 | 248 / 128 / 65 | 0 | 0 |
| r250-1 | 0.17 | 61 | 165 | 263 | 433 | 0.5 | 0.1 | 217 | 127 | 25 | 53 | 543 / 117 / 65 | 0 | 0 |
| r250-2 | 0.11 | 51 | 95 | 124 | 363 | 0.3 | 0.2 | 161 | 113 | 18 | 50 | 546 / 132 / 65 | 0 | 0 |
| r250-3 | 0.15 | 54 | 103 | 143 | 267 | 0.3 | 0.1 | 165 | 109 | 18 | 48 | 590 / 138 / 67 | 0 | 0 |

## By operation

Median over the runs of each kind.

| Runs | Operation | Requests | Total p50 | Total p95 | Total p99 | Own p95 | Own p99 |
|---|---|--:|--:|--:|--:|--:|--:|
| r100 | create | 2701 | 6 | 13 | 35 | 13 | 35 |
| r100 | authorize | 2701 | 58 | 77 | 99 | 27 | 44 |
| r100 | capture | 2701 | 61 | 80 | 104 | 30 | 46 |
| r100 | duplicate | 675 | 14 | 73 | 92 | 25 | 43 |
| r100 | refund | 675 | 63 | 84 | 120 | 34 | 55 |
| r100 | read | 2701 | 3 | 6 | 11 | 6 | 11 |
| r100 | list | 1351 | 2 | 4 | 7 | 4 | 7 |
| r25 | create | 678 | 6 | 9 | 14 | 9 | 14 |
| r25 | authorize | 678 | 57 | 64 | 74 | 17 | 22 |
| r25 | capture | 678 | 61 | 70 | 80 | 23 | 34 |
| r25 | duplicate | 171 | 24 | 71 | 81 | 25 | 34 |
| r25 | refund | 168 | 62 | 73 | 119 | 26 | 61 |
| r25 | read | 678 | 3 | 5 | 9 | 5 | 9 |
| r25 | list | 339 | 2 | 3 | 5 | 3 | 5 |
| r250 | create | 6753 | 8 | 42 | 66 | 42 | 66 |
| r250 | authorize | 6753 | 64 | 146 | 178 | 74 | 112 |
| r250 | capture | 6753 | 69 | 158 | 200 | 84 | 127 |
| r250 | duplicate | 1689 | 21 | 120 | 166 | 62 | 95 |
| r250 | refund | 1686 | 74 | 166 | 219 | 95 | 136 |
| r250 | read | 6753 | 4 | 19 | 31 | 19 | 31 |
| r250 | list | 3378 | 3 | 13 | 24 | 13 | 24 |
