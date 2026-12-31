# Benchmarks

Synthetic load on one laptop. The numbers compare versions of this system with each other and with the targets below. They are not a claim about production.

There are two series. The **first** missed the latency target in many runs, and its cause was unknown. The **second** ran after that cause had been looked for and part of it removed. They ran hours apart on a machine that was doing other work, so the difference between them is **not** a measurement of the change. The [direct comparison](#what-made-it-slow) is.

## Setup

| | |
|---|---|
| Machine | Laptop, AMD Ryzen AI 7 350, 16 logical CPUs, Docker Desktop on Windows 11 with 16 GB for Docker |
| Database | PostgreSQL 17.12 in a container, with its safe defaults (`fsync` and `synchronous_commit` on) and a 2 GiB memory limit |
| Load generator | k6 2.4.0, on the same machine |
| Second series | 2026-12-30, 16:53 to 17:07 UTC, source hash `5807da15bb945245` |
| First series | 2026-12-30, 13:50 to 14:57 UTC, source hash `1c55821a4e14d3ca` |

- The hash covers `src`, `db`, `web`, the Compose files and the load script. The tree had no commit yet, so it stands in for one.
- **The code has changed since.** Later work changed manual corrections, reconciliation, the ledger check and the console, and added guards to settlement. On the path measured here, from creating a payment to refunding it, one thing is different: the index on idempotency keys now follows the time a request finished. Matching statements changed more. Neither series was repeated, so the numbers belong to the hash above.
- **The laptop was not idle.** Other containers, unrelated to this project, used the CPU at the same time. A run waited for them to use less than four cores, up to a limit, and then started anyway. Their load during each run is in the tables. Read the spread and not only the best run.

## Workload

`tests/Load/payments.js` starts payment flows at a fixed rate, whether or not the system keeps up. Slowness therefore shows up as waiting time and unfinished flows, and is never hidden by a client that waits politely.

One flow is five requests on average:

| Request | How often | Share |
|---|---|--:|
| Create, authorize, capture, read | every flow | 80% |
| List the merchant's payments | every 2nd flow | 10% |
| Refund a third of the amount | every 4th flow | 5% |
| The same capture again, at the same moment, with the same key | every 4th flow | 5% |

- 1,000 merchants. A fifth of the flows goes to ten of them.
- Fixed seed: every run at one rate draws the same merchants, amounts and choices. Idempotency keys are new for every run.
- The simulated provider waits 40 ms before each answer and sends a webhook for each operation. Nearly every flow makes two calls to it, and each refund a third.
- *Total* is what the client waited. *Own* subtracts the time spent waiting for the provider, which the API reports in a `Server-Timing` header.

## Targets

| Target | Set before measuring |
|---|---|
| Unbalanced journals, duplicate effects | 0 |
| Planted statement errors found | 100%, with no false alarm |
| p95 of accepted requests, provider wait **included** | below 500 ms |
| Flows started and finished in time | at least 99% |

## Results

### Financial targets: met in every run

Across all 34 runs of both series: **0** unbalanced journals, **0** duplicate captures, **0** broken invariants, **0** unexpected answers. That includes every deliberate pair of captures sent at the same moment with one key.

### Latency target

p95 in ms, provider wait included:

| Requests/s | Second series: runs | Target met | p95 of each run | Other containers (cores) |
|--:|--:|--:|--:|--:|
| 25 | 3 | **3 of 3** | 62, 66, 90 | 0.5 to 1.1 |
| 100 | 3 | **3 of 3** | 68, 71, 72 | 1.0 to 1.5 |
| 250 | 3 | **3 of 3** | 179, 131, 110 | 0.1 to 1.6 |

| Requests/s | First series: runs | Target met | Best, median, worst p95 | Other containers (cores) |
|--:|--:|--:|--:|--:|
| 25 | 3 | **3 of 3** | 93, 109, 157 | 0.7 to 2.3 |
| 100 | 5 | **3 of 5** | 136, 321, 945 | 1.3 to 5.6 |
| 250 | 9 | **5 of 9** | 98, 450, 1546 | 1.0 to 5.7 |

**The second version met the 500 ms target in all nine runs.** The laptop was also quieter during them than during the first series, so the two tables must not be read as before and after. For that, see the [direct comparison](#what-made-it-slow), where the old and the new build took turns.

What is not shown: longer runs than 45 seconds, more than 250 requests per second, and a machine as busy as in the worst moments of the first series.

Every run in one table: [runs.md](runs.md).

### What made it slow

Runs of the first series differed by more than ten times, and two guesses about the reason had [led nowhere](#from-the-first-series). So the next step was to count what one payment flow costs the database, instead of timing whole runs.

Both builds, taking turns at 100 requests per second, 300 flows per run, in the order old, new, new, old:

| Per payment flow | Old build, both runs | New build, both runs |
|---|--:|--:|
| Statements sent to PostgreSQL | 148, 148 | **95, 95** |
| Of these, connection resets | 36, 37 | **0, 0** |
| `COMMIT`s | 14.8, 14.9 | **11.2, 11.2** |
| Time spent planning (ms) | 10.2, 12.5 | **1.3, 0.5** |
| Time spent executing (ms) | 15.9, 19.9 | **11.9, 11.1** |
| One call of `ledger.post_journal` (ms) | 4.2, 5.4 | **1.9, 1.6** |
| CPU of the database container (ms) | 53, 66 | **30, 28** |

A flow is about five requests. The counts cover the whole database server, so the simulated provider and the worker's regular polling are in them too. In these four runs they repeat to within one percent; earlier runs on a busier machine counted more, 171 to 177 statements for the old build and 104 for the new one. The times vary more, and the statistics extension that measured them costs time itself.

Three things changed together. Their shares were not measured separately:

- **Connections were wiped after every use.** The driver's default sends `DISCARD ALL` when a connection returns to the pool. PostgreSQL then forgets the plans of its functions, and `ledger.post_journal` was planned again for every journal.
- **Shared balance rows were locked too early.** The journal was posted first, and the rest of the transaction followed while other payments waited for those rows.
- **Webhooks and notifications were handled one at a time**, each in transactions of its own.

[ADR 0006](../adr/0006-keep-plans-and-post-last.md) describes the change. In a separate comparison, the old and the new build took turns on the same data, 250 requests per second for 15 seconds each:

| Pair | Old build, p95 (ms) | New build, p95 (ms) | Database CPU per flow, old (ms) | new (ms) | Other CPU use, old run (cores) | new run |
|--:|--:|--:|--:|--:|--:|--:|
| 1 | 123 | **84** | 72.7 | **43.0** | 2.7 | 3.5 |
| 2 | 188 | **71** | 59.9 | **37.2** | 3.1 | 2.7 |
| 3 | 2745 | **189** | 106.5 | **41.3** | 2.1 | 2.4 |
| 4 | 718 | **97** | 74.1 | **54.7** | 6.5 | 2.7 |

- The new build was faster in every pair, and every new run used less database CPU than any old one.
- The old build missed the target twice, once finishing only 680 of 750 flows. The new build met it every time.
- Four pairs do not give an exact factor. In pair 4 the old build also had more competition.
- This comparison ran before the cost measurement above, with a new build that did not yet have order search, "send all again" and migration 0008. The hash of the second series does not cover it.
- *Other CPU use* is everything in the Docker machine except this system. Unlike in the tables above, it includes the load generator.

**What this does not explain.** The new build still has slow seconds. In a run sampled four times a second, they mostly came with a queue of sessions waiting for the write-ahead log to reach the disk (`WALWrite`) and with more disk pressure, not with lock waits. That disagrees with the earlier experiment in which [not waiting for the disk](#waiting-for-the-disk) did not help. The old build may have hidden the effect behind its other costs. This was not tested again.

Raw data: [the alternating runs](raw/old-and-new/runs.txt), [the cost per flow](raw/old-and-new/cost.txt), [one run second by second](raw/old-and-new/one-run-by-second.txt), and the [scripts](raw/old-and-new) that measured them. The old build was never committed, so this comparison cannot be repeated from the repository.

### Reconciliation

| Series and statement | Planted errors | Cases expected | Found | Missed | Extra | Time to import, match and book |
|---|--:|--:|--:|--:|--:|--:|
| Second, 15,527 lines | 300 | 342 | 342 | 0 | 0 | 4.1 s |
| First, 24,134 lines | 300 | 338 | 338 | 0 | **2** | 11.2 s |
| First, 4,076 lines | 300 | 334 | 334 | 0 | 0 | 0.9 s |

One planted error can cause a second case. For example, a line that is swallowed leaves an operation without its line.

**The two extra cases of the first series were real.** They are the capture and the refund that the [restore drill](../runbooks/backup-restore.md) had made on the restored copy an hour earlier. The provider knew them and this system did not, so `MISSING_INTERNAL` is the right answer. The answer key only knew about the planted errors. Full reports: [15,527 lines](reconciliation-15527-lines.md), [24,134 lines](first-series/reconciliation-24134-lines.md), [4,076 lines](first-series/reconciliation-4076-lines.md).

### Projection and indexes

The same question on the same data, with and without the structure that exists for it. Second series, median of 15 runs, warm cache, 46,433 postings, 12,387 payments, 27,864 provider attempts.

| Question | With | ms | Without | ms | Ratio |
|---|---|--:|---|--:|--:|
| Balance of the busiest account (15,478 postings) | balance projection | 1.20 | sum of its postings, indexed | 5.81 | 4.9x |
| Newest 50 ledger entries of a quiet merchant | index `posting_account` | 1.06 | no index | 4.13 | 3.9x |
| Newest 50 payments of a quiet merchant | index `intent_merchant` | 0.91 | no index | 2.26 | 2.5x |
| Provider calls due for a lookup | partial index `attempt_open` | 1.49 | no index | 6.69 | 4.5x |

The right-hand column grows with the data, the left one hardly does: the first series had nearly twice the data, and its right-hand times were 1.2 to 2.3 times as long. For the *busiest* account the index on postings makes no difference to the newest entries, because they are at the end of the table anyway.

## From the first series

These experiments used the older source (`1c55821a4e14d3ca`) and were not repeated. Each compares two variants of that version. The second version locks the balance rows for a shorter time, so sixteen rows may help it less than they helped the old one. Every run: [first-series/runs.md](first-series/runs.md).

### Reaching a final outcome

From the stored attempt to its final result, with the simulated provider's 40 ms included:

| Run | p50 | p95 | p99 | Longest |
|---|--:|--:|--:|--:|
| 100 requests/s | 54 | 220 | 3,082 | 3,236 |

In this run 3% of the captures lost both the provider's reply and its webhook. Those take about 3 seconds: 2 seconds until the call times out, then the worker's first lookup finds the result. Nothing was left open 0.1 seconds after the load stopped. Events never waited longer than 2.8 seconds to be published in any run of the final design.

### One balance row against sixteen

Same code, same data, taking turns. *Waiting sessions* is the average number of database sessions queueing for a row lock.

| Requests/s | Balance rows per busy account | p95 of each run (ms) | Waiting sessions in each run | Flows finished in time |
|--:|--:|---|---|---|
| 100 | 1 | 1078, 145 | 9.3, 0.2 | all |
| 100 | 16 | 184, 136 | 0.15, 0.04 | all |
| 250 | 1 | 2373, 382, **13555** | 46, 19, 33 | 98%, 100%, **0.3%** |
| 250 | 16 | 204, 1546, 98 | 0.5, 3.2, 0.1 | 100%, 98%, 100% |

Latency jumps around between runs, so three runs cannot say how much faster the change is. The queue is clearer: at 250 requests per second, every run with one row had more waiting sessions than any run with sixteen, on average 33 against 1.3. In the last run with one row the system never caught up with the load. That run also had the most competition, with other containers using up to twelve cores at one moment. Reasoning and consequences: [ADR 0005](../adr/0005-balance-slots.md).

### Waiting for the disk

One flow made a dozen or more commits. With `synchronous_commit` off, commits no longer wait for the disk. If that wait were the main cause of the slow runs, those runs should be clearly faster. They were not:

| 250 requests/s, taking turns | p95 of each run (ms) |
|---|---|
| Commits wait for the disk (the default) | 450, 194 |
| Commits do not wait | 1178, 337 |

Two pairs are few, given how much runs differ anyway. The experiment was planned with three and stopped early. It gives no support to the disk as the main cause, but does not rule it out.

## Mistakes in measuring

Two results were thrown away:

- A run with p95 of 12 ms. It reused the name of an earlier run, and with it the idempotency keys, so the API was only returning stored answers. Keys now contain the start time, and the script counts any stored answer it did not ask for as an error.
- The first trials, taken while another container used more than five cores and nothing recorded it. Every run now records what the rest of the machine was doing.

## Repeat it

```sh
make bench                                        # 25, 100, 250 requests/s, three times each, then reconciliation and queries
RATES="100" RUNS=1 SECONDS_EACH=15 make bench     # a short look
COMPARE_SLOTS=1 RATES="250" make bench            # one balance row against sixteen
```

`make bench` builds a separate copy of the system on port 18081, measures it, and removes it afterwards. Your demo and its data are not involved. `KEEP=1` leaves the copy running.

Results are written to `out/bench`. Raw data: [second series and comparison](raw), [first series](first-series/raw).
