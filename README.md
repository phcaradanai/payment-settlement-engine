# Payment Settlement Engine

A till for small shops, on top of a payment system with a double-entry ledger, refunds, settlement and reconciliation that stays correct when a process, a network or the provider fails in the middle of a payment. In Thai and English.

**ใช้กับร้านของคุณได้เลย:** [คู่มือติดตั้งทีละขั้น ภาษาไทย](docs/shop/README.th.md) รับเงินสดและพร้อมเพย์ ออกใบเสร็จ ดูยอดขาย ไม่มีค่าใช้จ่าย

![The selling page of a fruit stall in Thai: products with pictures and prices on the left, the basket on the right](docs/images/shop/sell.png)

| I want to | Go to |
|---|---|
| **Use it in my shop.** Cash and PromptPay transfers to your own account, receipts, takings. No programming. | [Open a shop on your own computer](docs/shop/README.md) |
| **Try all of it,** cards and settlement included, with made-up money | [Run the demo](#run-the-demo) |
| **See how it works** and how it was tested | [How it works](#how-it-works), [Evidence](#evidence) |

> **What is real and what is not.** Cash and PromptPay work for real, because they go straight to the shop and need nobody in between. Everything about cards is **simulated**: no real card is charged, no real gateway is connected, no real settlement is paid, and the shops in the demo are invented. Nothing here is certified by anybody. [What is missing before real card money](docs/architecture/production.md#what-is-missing-before-real-money).

The other side, for the people who look after everybody's money:

![The ledger page. The window shows a 3D town on endless ground, split by a white line: blue on the left for the money we hold, mango on the right for the merchants and fees it belongs to, with piles of coins beside each building. In front of it, a white panel lists the accounts and journals around the same kind of line, debits to the left and credits to the right](docs/images/ledger.png)

## What it does

- **Till:** pictures of products, change to give back, a QR code with the amount for each PromptPay transfer, baskets that wait, discounts, card payments or a payment link (simulated).
- **Receipts:** on the screen, on paper, as a picture for a chat, or behind an address that only the customer has. With a photo of the transfer slip, if you want to keep one.
- **For the owner:** takings by day and by way to pay, best sellers, a file for Excel, a count of the cash drawer, and cashiers who see none of that.
- **Payments:** authorize, capture, void, partial refunds, against a simulated provider that can be slow, silent, wrong or repetitive on demand.
- **Ledger:** every movement of money is a balanced, append-only journal. PostgreSQL enforces that, not the application.
- **Settlement:** merchants are paid in batches that one person prepares and another approves, only from money that has arrived. If a customer returns something after that, [the merchant owes us their share](docs/adr/0008-refunds-after-payout.md) and the next payout is smaller by it.
- **Notifications:** merchants name their own server, get signed messages in the [Standard Webhooks](https://www.standardwebhooks.com/) format, and see what was delivered. [Names that lead into our own network](docs/adr/0010-merchant-webhooks.md) are never connected to.
- **Staff sign-in:** with the [company's own accounts](docs/adr/0009-staff-sign-in.md) over OpenID Connect, with a second factor and exactly one role per person. The demo uses keys instead.
- **Reconciliation:** imports the provider's CSV statement, matches it line by line and opens a case for every disagreement. It never adjusts the books by itself. Where a person has to, [a second one approves it](docs/adr/0007-corrections.md), and neither can take money that a payment still needs.
- **Console:** a ledger explorer that can replay the books journal by journal, [settlement](docs/images/settlement.png), [reconciliation](docs/images/reconciliation.png), [operations](docs/images/operations.png), and [every step of a card payment](docs/images/payment.png). The town around it is drawn from the account balances: each shop is a building of its kind, larger if it sells more. It only illustrates them: every number is also on the page, which works the same without WebGL. Where the processor has to draw, the town is simpler and drawn only when something changed.

## Run the demo

You need Docker with Compose. On Windows you also need Git, because the scripts use the shell that comes with it.

| Linux, macOS | Windows (PowerShell) | |
|---|---|---|
| `make up` | `scripts\pse.ps1 up` | Build and start. The first build downloads images and takes longer. |
| `make seed` | `scripts\pse.ps1 seed` | Eight shops with products and four weeks of sales, payments, a settlement and a statement with errors |

Open **http://127.0.0.1:18080** and pick a person on the sign-in page. The page lists only demo users with random keys made for your machine.

A tour:

1. **Mango Stall** (a shop): press some fruit, take cash, and look at the receipt. Then sell by PromptPay and by card. The QR codes of the demo lead to nobody. "Open a shop of my own" starts with an empty one.
2. **Olivia** (operator): open Ledger and follow the journal of that card payment. Open Reconciliation, get a statement with 6 mistakes and import it. Prepare a settlement.
3. **Anan** (approver): approve it. Olivia cannot, because she prepared it. In Ledger, press "Replay the books" to watch every journal so far, one after another.
4. **Olivia**, Operations: provider events, notifications, ledger checks and the audit trail.
5. **Mango Stall** again, Settings, For programmers: take a payment through the API, let the provider "capture, then drop the connection", and watch it resolve itself.

| Command | What it shows |
|---|---|
| `make fault-demo` | Lost replies, duplicates, races, and a real broker outage, against the running system |
| `make reconcile-demo` | Plants errors in a statement and grades what the reconciler finds |
| `make restore-drill` | Backs up, restores into an empty server, compares the books, takes a payment there |
| `make pitr-drill` | Kills the database while payments come in, restores from the continuous backup, and counts what is missing |
| `make shop-drill` | Installs a shop, sells, restores a backup, moves to a new computer and serves it over https |
| `make production-drill` | Starts everything with production settings, TLS and a real identity provider (Keycloak), and tries it from outside |
| `make scan` | Lists what is inside the images and looks for known vulnerabilities |
| `make verify` | Re-checks every financial rule from the raw rows |
| `make test`, `make integration`, `make e2e` | The test suites. `e2e` needs Node and runs in a copy of its own, which is removed afterwards. |
| `make bench` | The load test |
| `make up ARGS=--observe` | Adds Grafana with a dashboard, traces and alerts on port 18030 |
| `make down` | Stops everything and keeps the data. `ARGS=--volumes` deletes it. |

On Windows, arguments follow directly: `scripts\pse.ps1 up --observe`.

## How it works

```mermaid
flowchart LR
  S[Till] -->|cash, PromptPay, card| A[Api]
  M[Web shop] -->|idempotency key| A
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

Read more: [architecture and state diagrams](docs/architecture/README.md), [accounting model](docs/accounting-model/README.md), [security model](docs/architecture/security.md), [a shop on its own computer](docs/shop/README.md), [running it for real](docs/architecture/production.md), [decisions](docs/adr), [runbooks](docs/runbooks/README.md), [case study](docs/case-study/README.md), [OpenAPI](contracts/openapi.json), [events](contracts/events.json).

## Evidence

Measured from 2026-12-30 to 2027-01-01 on one laptop, with synthetic transactions. The load runs are from the version before the till. Since then, the path of a card payment gained one check of a setting.

| Check | Result |
|---|---|
| Automated tests | 489 passed: 174 unit, 236 integration on real PostgreSQL and Kafka, 27 contract, 10 crash, 42 browser |
| A shop, from installing to moving to another computer | Sold, backed up, refused two damaged backups and noticed two failed ones, restored, opened again elsewhere with every sale, served over https |
| One capture sent 100 times at once | 1 capture at the provider, 1 journal |
| 43 load runs, up to 250 requests/s | 0 unbalanced journals, 0 duplicate captures, 0 broken invariants |
| Reconciling 15,514 statement lines with 300 planted errors | All 349 expected cases found, none missed, none extra, in 3.1 s |
| The same with 24,134 lines, earlier version | All 338 found, none missed, in 11.2 s. Two extra cases turned out to be [real](docs/benchmarks/README.md#reconciliation). |
| Broker stopped during payments | 5 of 5 payments booked, every notification delivered after the restart |
| Restore into an empty server | Same ledger digest, next payment taken 66 s after the backup started |
| Database killed while eight clients paid | All 303 confirmed payments were on the restored server, 28 of 28 ledger checks passed. The archive received every change synchronously. |
| Production settings, TLS, Keycloak with one-time codes | 21 of 21 checks from outside passed: what has to work works, and what has to be refused is refused |
| Going back one release and forward again | Same data, a payment taken at each step, all 19 ledger checks of that version passed. [Only for upgrades that add things](docs/runbooks/backup-restore.md#going-back-a-release). |
| **p95 below 500 ms, provider wait included** | **Missed in 1 of 9 runs of the current version** (563 ms at 250 requests/s). In the others at most 233 ms at 25 requests/s, 317 at 100 and 181 at 250. The version before it met it in 9 of 9, and the first one in 11 of 17. Taking turns, the last two cost the same; that day the laptop's disk [stood still for up to 3.4 s](docs/benchmarks/README.md#the-third-series-and-the-disk), also for an empty database. |
| Installing from a fresh copy of the source | Current version, on Windows: `up`, `seed`, `smoke`, `reconcile-demo`, `fault-demo`, `restore-drill` and the dashboards. An earlier version, on Linux as an ordinary user and without any cache: every command in the CI workflow except the browser tests and the web job. |

The earlier version threw away its query plans after every request and held shared rows locked for too long. Now one payment flow of about five requests needs 95 database statements where it needed 148, and about half the database CPU. Part of the difference between the first two series may be luck, because the laptop was less busy during the second. [Benchmarks](docs/benchmarks/README.md) has every run, the raw data, a comparison in which both versions took turns, and what is still unexplained.

### Every failure has a test

| Failure | Required outcome | Proven by |
|---|---|---|
| Random journals with many lines, in parallel | All balanced, balances equal the sum of postings | `Random_multi_posting_journals_under_concurrency_stay_balanced` |
| One capture sent 100 times at once | One provider capture, one journal | `One_hundred_concurrent_captures_with_one_key_have_one_effect` |
| Same key, other amount | Refused, first request unchanged | `The_same_key_with_another_body_or_payment_is_refused_and_changes_nothing` |
| Refunds racing past the captured amount | Only the legal total succeeds | `Concurrent_refunds_cannot_exceed_the_capture` |
| Provider accepts, reply gets lost | Pending, then resolved once | `An_unknown_capture_is_reported_as_pending_and_resolved_exactly_once` |
| A card is accepted after the till stopped waiting | The sale is still charged, once. After 15 minutes a person decides | `A_card_that_is_accepted_late_is_still_charged_although_nobody_is_waiting` |
| Webhooks twice, late or contradicting | One effect, no illegal state | `Duplicate_and_late_webhooks_change_nothing` |
| Process killed after the provider accepted | Recovered from the stored attempt | `Killing_the_api_during_a_capture_ends_in_exactly_one_capture` |
| Process killed after the journal, before the answer | A retry returns the stored answer | same test, other crash point |
| Statement or line imported twice | Detected, nothing paid twice | `The_same_lines_in_a_different_file_are_flagged_and_do_not_pay_twice` |
| Missing and wrong statement lines | Cases, no silent journal | `Planted_errors_are_found_exactly_across_two_statements` |
| A correction while a payout is under way | It cannot take what the payout needs | `A_correction_cannot_take_what_a_payout_under_way_needs` |
| A correction and a statement for the same payment at the same moment | Its money is booked once | `An_approval_and_an_import_never_book_the_same_payment_twice` |
| Two workers on one settlement | One payout, one journal | `Two_workers_and_an_unknown_payout_still_pay_once` |
| Refunds racing past what a paid merchant can cover | Only what is covered succeeds | `Refunds_at_the_same_moment_cannot_together_exceed_what_covers_them` |
| A late and an ordinary refund count on the same money | One of them is refused | `Late_and_ordinary_refunds_at_the_same_moment_cannot_count_on_the_same_money` |
| A payout while a late refund has no answer yet | Refused until it has one | `Nothing_is_paid_out_that_a_refund_without_an_answer_still_counts_on` |
| A debt written off while a settlement takes it back | One of them sees the other | `A_debt_cannot_be_given_up_and_taken_back_at_the_same_moment` |
| The same basket sent twice, or after a reload | Sold once | `The_same_basket_sent_many_times_is_sold_once` |
| A price changes while the customer waits | Refused, with the new price on the screen | `A_sale_that_does_not_add_up_or_is_out_of_date_is_refused` |
| Many tills write receipts at once | No number is missing or given twice | `Receipt_numbers_have_no_gap_and_no_double_when_many_tills_sell_at_once` |
| The answer to a sale gets lost, then the basket changes | Nothing is charged or dropped until a person says whether it is a new sale | `when the answer to a sale gets lost, a person decides whether the changed basket is a new one` |
| Two browser tabs sell from one basket | One sale, and the next customer starts with an empty basket and no discount | `two tabs are one counter, and a discount leaves with its customer` |
| Somebody finds the till open and signed in | Can sell, but not take over the shop or redirect its transfers | `Whoever_finds_a_till_open_can_neither_take_the_shop_over_nor_its_transfers` |
| A backup of a shop breaks off, or its file is damaged | It never counts as a backup, and restoring it changes nothing | `make shop-drill` |
| A payout when the bank account is too low | Waits, and is never requested | `A_payout_waits_until_the_bank_account_holds_enough_for_it` |
| A merchant's address leads into our network | Never connected to | `A_public_name_that_leads_into_our_network_is_never_connected_to` |
| One merchant's server hangs, with thousands of notifications waiting | The others get theirs | `A_receiver_that_hangs_does_not_hold_up_the_others` |
| Someone leaves a signed-in screen | Signed out after 15 minutes, and the password is asked for again | `After_a_session_ran_out_the_company_asks_again_who_this_is` |
| Broker down | Payments continue, notifications catch up | `make fault-demo` stops the real broker |
| Key revoked, foreign payment | Refused and audited | `A_revoked_key_stops_working_at_once_and_its_use_is_audited`, `Another_merchants_payment_does_not_exist_for_you` |
| Database lost | Restored with identical books | `make restore-drill`, `make pitr-drill` |

The crash tests start the real API and worker as processes and kill them at a chosen line, without any clean-up.

## Limitations

- **The till cannot see a bank account.** A person confirms each transfer. It keeps no stock, prints no tax invoice, and each browser has its own parked baskets.
- **For one computer, or a server you run yourself.** There is no hosted version. [What that means for many shops](docs/shop/README.md#many-shops-on-one-server).
- **Simulated provider.** Its failures are the ones I thought of. A real one has others.
- **A credit to a merchant is recorded, not paid out.** Settlements contain payments only. Money marked as received by a correction cannot be marked back.
- **One currency** (THB), one capture per payment, no provider fees, no disputes, no tax.
- **Going back a release is only practised for upgrades that add things.** Migrations only go forward; see [going back a release](docs/runbooks/backup-restore.md#going-back-a-release).
- **The demo is not a production installation.** `make up` has no TLS and uses keys for staff. `make production-drill` shows the other way, on one machine with one copy of everything.
- **No high availability was tried for the database,** and the continuous backup is on the same machine until somebody puts it elsewhere.
- **Rate limits are kept per API process,** so two copies allow twice the rate.
- **Load numbers come from one laptop** that also ran the load generator and other work.

**Not done:** a demo video, a tagged release, a cloud deployment. The [CI workflow](.github/workflows/ci.yml) runs on every push to `main`. macOS is untested. The [Kubernetes manifests](deploy/k8s/README.md) of the demo ran once on a throwaway single-node cluster; [those for production](deploy/k8s-production/README.md) were only checked against the schemas.

## Layout

```
src/            Api, Worker, Payments, Ledger, Settlement, Reconciliation, ProviderSimulator, Tools (demos)
web/            till, and console for merchants and staff (React)
db/migrations/  schema, constraints, posting function, invariant checks
tests/          Unit, Integration, Contract, Fault (process kills), E2E (browser), Load (k6)
contracts/      OpenAPI and event contracts, checked by tests
deploy/         Compose (supported), the installation for a shop, production rehearsal, continuous backup, Kubernetes manifests
observability/  Grafana dashboard and alert rules
fixtures/       a synthetic statement with planted errors and its answer key
docs/           architecture, decisions, accounting, runbooks, benchmarks, case study
```

## Reading behind it

Studied for their ideas; no code or design was copied.

- TigerBeetle on [financial accounting](https://github.com/tigerbeetle/tigerbeetle/blob/main/docs/coding/financial-accounting.md), [two-phase transfers](https://github.com/tigerbeetle/tigerbeetle/blob/main/docs/coding/two-phase-transfers.md) and [immutable transfers](https://github.com/tigerbeetle/tigerbeetle/blob/main/docs/reference/transfer.md). The [accounting model](docs/accounting-model/README.md#compared-with-tigerbeetle) says where this project differs.
- The [transactional outbox](https://microservices.io/patterns/data/transactional-outbox.html) pattern
- [k6 thresholds](https://grafana.com/docs/k6/latest/using-k6/thresholds/)
