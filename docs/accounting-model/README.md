# Accounting model

A simplified model for a lab. It is **not** accounting advice and not how any real business keeps its books.

## Rules

- Amounts are integers in minor units (satang). There is no floating point anywhere on the money path.
- A journal has at least two postings, one currency, and equal debits and credits.
- Journals and postings are append-only. A mistake is corrected with a new journal.
- `business_event_id` is unique. One business event can post once.

## Chart of accounts

| Account | Type | Normal side | May go negative |
|---|---|---|---|
| `provider_clearing:THB` | asset | debit | yes: a refund can post before the capture's money moves |
| `bank_clearing:THB` | asset | debit | no |
| `merchant_payable:{merchant}:THB` | liability | credit | no |
| `fee_revenue:THB` | revenue | credit | no |

A balance is signed towards the account's normal side: debits minus credits for assets, credits minus debits for the others.

## Worked example

Payment 10,000 satang (THB 100), fee 3% = 300.

| Event | `business_event_id` | Debit | Credit |
|---|---|---|---|
| Authorize | none | no posting: nothing has moved | |
| Capture | `capture:{attempt}` | Provider clearing 10,000 | Merchant payable 9,700; Fee revenue 300 |
| Statement matched | `provider-settlement:{run}:{batch}` | Bank clearing 10,000 | Provider clearing 10,000 |
| Payout confirmed | `payout:{batch}` | Merchant payable 9,700 | Bank clearing 9,700 |

At the end: provider clearing 0, merchant payable 0, bank clearing 300, fee revenue 300.

## Refund example with rounding

Payment 9,999, fee 3% = 299 (floor of 299.97), merchant share 9,700. Refunded in three parts of 3,333:

| Refund | Cumulative | Fee reversed | Merchant payable debit |
|---|---|---|---|
| 1 | 3,333 | floor(299 x 3333 / 9999) = 99 | 3,234 |
| 2 | 6,666 | 199 - 99 = 100 | 3,233 |
| 3 | 9,999 | 299 - 199 = 100 | 3,233 |
| **Total** | **9,999** | **299** | **9,700** |

Each refund posts: debit merchant payable and fee revenue, credit provider clearing.

## Where the rules are enforced

| Rule | In the database |
|---|---|
| Debits = credits, at least two postings | Deferred constraint trigger on `journal` and `posting` |
| No posting added to an old journal | Same trigger, using `posting_count` and `total_minor` stored on the journal |
| Append-only | Triggers that reject `UPDATE`, `DELETE` and `TRUNCATE` |
| One posting per event | Unique `business_event_id`; same event with different content raises an error |
| Only one way to write | The application role has `EXECUTE` on `post_journal` and `SELECT`; it cannot insert |
| No unintended negative balance | `CHECK` on the balance row; for fee revenue, whose balance is spread over several rows, see [ADR 0005](../adr/0005-balance-slots.md) |
| Projection = sum of postings | Same transaction; re-checked by `verify` |

## Compared with TigerBeetle

TigerBeetle is a database built only for debits and credits. Reading its documentation shaped this model, but the two make different choices:

| Topic | TigerBeetle | Here |
|---|---|---|
| Unit of record | A transfer moves one amount from one account to another | A journal has two or more lines, so a capture and its fee are one record |
| Money on hold | A pending transfer reserves it in the ledger, then is posted, voided or expires | An authorization is payment state and posts nothing, because no money has moved between our accounts |
| Corrections | A new transfer; the old one never changes | The same: a new journal |
| Repeated requests | The client chooses the transfer's ID | The same idea: a unique `business_event_id` |
| Where payment state lives | In another database | In the same PostgreSQL transaction, which is why no protocol between two systems is needed |

Its two-phase transfers are about reserving money. They are not a distributed two-phase commit, and nothing here is either.
