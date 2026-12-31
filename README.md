# Payment Settlement Engine

A simulated payment system with a double-entry ledger, refunds, merchant settlement and reconciliation, built to stay correct when a process, a network or the provider fails in the middle of a payment.

> **Lab project.** Every payment, merchant and statement is synthetic. It moves no real money, handles no card data, connects to no real gateway, and claims no compliance with any standard.

![The ledger page. The window shows a 3D town on endless ground, split by a white line: blue on the left for the money we hold, mango on the right for the merchants and fees it belongs to, with piles of coins beside each building. In front of it, a white panel lists the accounts and journals around the same kind of line, debits to the left and credits to the right](docs/images/ledger.png)

## What it does

- **Payments:** authorize, capture, void, partial refunds, against a simulated provider that can be slow, silent, wrong or repetitive on demand.
- **Ledger:** every movement of money is a balanced, append-only journal. PostgreSQL enforces that, not the application.
- **Settlement:** merchants are paid in batches that one person prepares and another approves, only from money that has arrived.
- **Reconciliation:** imports the provider's CSV statement, matches it line by line and opens a case for every disagreement. It never adjusts the books by itself. Where a person has to, [a second one approves it](docs/adr/0007-corrections.md), and neither can take money that a payment still needs.
- **Console:** a [till for merchants](docs/images/payment.png) that shows how far each payment's money has come, a ledger explorer that can replay the books journal by journal, [settlement](docs/images/settlement.png), [reconciliation](docs/images/reconciliation.png) and [operations](docs/images/operations.png). The town around it is drawn from the account balances and only illustrates them: every number is also on the page, which works the same without WebGL. Where the processor has to draw, the town is simpler and drawn only when something changed.

## Run it in five minutes

You need Docker with Compose. On Windows you also need Git, because the scripts use the shell that comes with it.

| Linux, macOS | Windows (PowerShell) | |
|---|---|---|
| `make up` | `scripts\pse.ps1 up` | Build and start. The first build downloads images and takes longer. |
| `make seed` | `scripts\pse.ps1 seed` | Create payments, a settlement and a statement with errors |

Open **http://127.0.0.1:18080** and pick a person on the sign-in page. The page lists only demo users with random keys made for your machine.

A tour:

1. **Mango Stall** (merchant): take a payment, let the provider "capture, then drop the connection", and watch the payment resolve itself.
2. **Olivia** (operator): open Ledger and follow that payment's journal. Open Reconciliation, get a statement with 6 mistakes and import it. Prepare a settlement.
3. **Anan** (approver): approve it. Olivia cannot, because she prepared it. In Ledger, press "Replay the books" to watch every journal so far, one after another.
4. **Olivia**, Operations: provider events, notifications, ledger checks and the audit trail.

| Command | What it shows |
|---|---|
| `make fault-demo` | Lost replies, duplicates, races, and a real broker outage, against the running system |
| `make reconcile-demo` | Plants errors in a statement and grades what the reconciler finds |
| `make restore-drill` | Backs up, restores into an empty server, compares the books, takes a payment there |
| `make verify` | Re-checks every financial rule from the raw rows |
| `make test`, `make integration`, `make e2e` | The test suites. `e2e` needs Node and runs in a copy of its own, which is removed afterwards. |
| `make bench` | The load test |
| `make up ARGS=--observe` | Adds Grafana with a dashboard, traces and alerts on port 18030 |
| `make down` | Stops everything and keeps the data. `ARGS=--volumes` deletes it. |

On Windows, arguments follow directly: `scripts\pse.ps1 up --observe`.

## How it works

```mermaid
flowchart LR
  M[Merchant] -->|idempotency key| A[Api]
  C[Console] --> A
  A --> DB[(PostgreSQL<br/>payments + ledger + outbox)]
  W[Worker] --> DB
  A <-->|calls, signed webhooks| P[Simulated provider<br/>own database]
  W -->|look up, resend, pay out| P
  W -->|after commit| K{{Kafka, optional}}
  K --> W
  W -->|signed notifications| M
```

The core idea: write down what you are about to ask the provider, ask without holding a transaction, then apply the answer, the journal and the outgoing event in one transaction. If the answer is missing, the state is `UNKNOWN`, and only the provider can resolve it.

| Example: 100.00 baht, 3% fee | Debit | Credit |
|---|---|---|
| Capture | Provider clearing 100.00 | Merchant payable 97.00, fee revenue 3.00 |
| Provider statement matches | Bank 100.00 | Provider clearing 100.00 |
| Payout confirmed | Merchant payable 97.00 | Bank 97.00 |

Read more: [architecture and state diagrams](docs/architecture/README.md), [accounting model](docs/accounting-model/README.md), [security model](docs/architecture/security.md), [decisions](docs/adr), [runbooks](docs/runbooks/README.md), [case study](docs/case-study/README.md), [OpenAPI](contracts/openapi.json), [events](contracts/events.json).

## Evidence

Measured on 2026-12-30 and 31 on one laptop, with synthetic transactions.

| Check | Result |
|---|---|
| Automated tests | 274 passed: 65 unit, 161 integration on real PostgreSQL and Kafka, 19 contract, 10 crash, 19 browser |
| One capture sent 100 times at once | 1 capture at the provider, 1 journal |
| 34 load runs, up to 250 requests/s | 0 unbalanced journals, 0 duplicate captures, 0 broken invariants |
| Reconciling 15,527 statement lines with 300 planted errors | All 342 expected cases found, none missed, none extra, in 4.1 s. Version of 2026-12-30; the current one was checked with 262 lines: 26 of 26 cases, none extra. |
| The same with 24,134 lines, earlier version | All 338 found, none missed, in 11.2 s. Two extra cases turned out to be [real](docs/benchmarks/README.md#reconciliation). |
| Broker stopped during payments | 5 of 5 payments booked, every notification delivered after the restart |
| Restore into an empty server | Same ledger digest, next payment taken 29 s after the backup started |
| Going back one release and forward again | Same data, a payment taken at each step, all 19 ledger checks of that version passed. [Only for upgrades that add things](docs/runbooks/backup-restore.md#going-back-a-release). |
| **p95 below 500 ms, provider wait included** | **Met in 9 of 9 runs of the version of 2026-12-30: at most 90 ms at 25 requests/s, 72 at 100 and 179 at 250.** An earlier version missed it in 6 of 17. The series was not repeated after the [changes since](docs/benchmarks/README.md#setup). |
| Installing from a fresh copy of the source | Current version, on Windows: `up`, `seed`, `smoke`, `reconcile-demo`, `fault-demo`, `restore-drill` and the dashboards. An earlier version, on Linux as an ordinary user and without any cache: every command in the CI workflow except the browser tests and the web job. |

The earlier version threw away its query plans after every request and held shared rows locked for too long. Now one payment flow of about five requests needs 95 database statements where it needed 148, and about half the database CPU. Part of the difference between the two series may be luck, because the laptop was less busy during the second. [Benchmarks](docs/benchmarks/README.md) has every run, the raw data, a comparison in which both versions took turns, and what is still unexplained.

### Every failure has a test

| Failure | Required outcome | Proven by |
|---|---|---|
| Random journals with many lines, in parallel | All balanced, balances equal the sum of postings | `Random_multi_posting_journals_under_concurrency_stay_balanced` |
| One capture sent 100 times at once | One provider capture, one journal | `One_hundred_concurrent_captures_with_one_key_have_one_effect` |
| Same key, other amount | Refused, first request unchanged | `The_same_key_with_another_body_or_payment_is_refused_and_changes_nothing` |
| Refunds racing past the captured amount | Only the legal total succeeds | `Concurrent_refunds_cannot_exceed_the_capture` |
| Provider accepts, reply gets lost | Pending, then resolved once | `An_unknown_capture_is_reported_as_pending_and_resolved_exactly_once` |
| Webhooks twice, late or contradicting | One effect, no illegal state | `Duplicate_and_late_webhooks_change_nothing` |
| Process killed after the provider accepted | Recovered from the stored attempt | `Killing_the_api_during_a_capture_ends_in_exactly_one_capture` |
| Process killed after the journal, before the answer | A retry returns the stored answer | same test, other crash point |
| Statement or line imported twice | Detected, nothing paid twice | `The_same_lines_in_a_different_file_are_flagged_and_do_not_pay_twice` |
| Missing and wrong statement lines | Cases, no silent journal | `Planted_errors_are_found_exactly_across_two_statements` |
| A correction while a payout is under way | It cannot take what the payout needs | `A_correction_cannot_take_what_a_payout_under_way_needs` |
| A correction and a statement for the same payment at the same moment | Its money is booked once | `An_approval_and_an_import_never_book_the_same_payment_twice` |
| Two workers on one settlement | One payout, one journal | `Two_workers_and_an_unknown_payout_still_pay_once` |
| Broker down | Payments continue, notifications catch up | `make fault-demo` stops the real broker |
| Key revoked, foreign payment | Refused and audited | `A_revoked_key_stops_working_at_once_and_its_use_is_audited`, `Another_merchants_payment_does_not_exist_for_you` |
| Database lost | Restored with identical books | `make restore-drill` |

The crash tests start the real API and worker as processes and kill them at a chosen line, without any clean-up.

## Limitations

- **Simulated provider.** Its failures are the ones I thought of. A real one has others.
- **A credit to a merchant is recorded, not paid out.** Settlements contain payments only. Money marked as received by a correction cannot be marked back.
- **One currency** (THB), one capture per payment, no refund after a payout, no provider fees, no disputes, no tax.
- **Going back a release is only practised for upgrades that add things.** Migrations only go forward; see [going back a release](docs/runbooks/backup-restore.md#going-back-a-release).
- **Full dumps only.** The restore drill proves the backup works, not that nothing is lost since the last one.
- **No TLS, no single sign-on, no secret manager.** See [known gaps](docs/architecture/security.md#known-gaps).
- **Rate limits are kept per API process,** so two copies allow twice the rate. Behind a proxy, the limit per address needs [configuration first](docs/architecture/security.md#known-gaps).
- **Load numbers come from one laptop** that also ran the load generator and other work.

**Not done:** a demo video, a tagged release, a cloud deployment. The [CI workflow](.github/workflows/ci.yml) passes a linter and its commands ran locally, but it has not run on GitHub yet. macOS is untested. The [Kubernetes manifests](deploy/k8s/README.md) ran once on a throwaway single-node cluster.

## Layout

```
src/            Api, Worker, Payments, Ledger, Settlement, Reconciliation, ProviderSimulator, Tools (demos)
web/            operator and merchant console (React)
db/migrations/  schema, constraints, posting function, invariant checks
tests/          Unit, Integration, Contract, Fault (process kills), E2E (browser), Load (k6)
contracts/      OpenAPI and event contracts, checked by tests
deploy/         Compose (supported), Kubernetes manifests
observability/  Grafana dashboard and alert rules
fixtures/       a synthetic statement with planted errors and its answer key
docs/           architecture, decisions, accounting, runbooks, benchmarks, case study
```

## Reading behind it

Studied for their ideas; no code or design was copied.

- TigerBeetle on [financial accounting](https://github.com/tigerbeetle/tigerbeetle/blob/main/docs/coding/financial-accounting.md), [two-phase transfers](https://github.com/tigerbeetle/tigerbeetle/blob/main/docs/coding/two-phase-transfers.md) and [immutable transfers](https://github.com/tigerbeetle/tigerbeetle/blob/main/docs/reference/transfer.md). The [accounting model](docs/accounting-model/README.md#compared-with-tigerbeetle) says where this project differs.
- The [transactional outbox](https://microservices.io/patterns/data/transactional-outbox.html) pattern
- [k6 thresholds](https://grafana.com/docs/k6/latest/using-k6/thresholds/)
