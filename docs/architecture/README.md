# Architecture

## The parts

```mermaid
flowchart LR
  subgraph clients [Clients]
    M[Merchant system]
    C[Operator console<br/>React]
  end
  subgraph engine [Payment settlement engine]
    A[Api]
    W[Worker]
    DB[(PostgreSQL<br/>payments, ledger, outbox)]
  end
  K{{Kafka<br/>optional}}
  subgraph provider [Simulated provider]
    P[ProviderSimulator]
    PDB[(its own database)]
  end
  M -->|API key, idempotency key| A
  C -->|company sign-in or demo key| A
  S[Shop's till] -->|name and password| A
  R[Customer's phone] -->|address of one receipt| A
  I[Company's<br/>identity provider] -.->|who, which role,<br/>second factor| A
  A --> DB
  W --> DB
  A -->|authorize, capture, void, refund| P
  P -->|signed webhooks| A
  W -->|look up, resend, pay out| P
  W -->|events after commit| K
  K --> W
  W -->|signed notifications| M
  P --> PDB
  C -.->|CSV statement| A
```

| Part | Does | Does not |
|---|---|---|
| `Api` | Merchant API, console API, webhook intake, serves the console | Run background work |
| `Worker` | Finds the outcome of unanswered calls, processes stored webhooks, pays out approved batches, publishes events, notifies merchants, re-checks the ledger every minute | Listen on any port |
| `ProviderSimulator` | Plays an external payment provider with its own data, delays and failures | Share tables or business code with the engine, only helpers such as request signing |
| PostgreSQL | Holds the truth and enforces the financial rules | |
| Kafka | Carries events that have already been committed | Take part in any financial decision |

One deployable engine in two processes, several modules. Dependencies point one way:

```
Api, Worker, Tools -> Composition -> Settlement, Reconciliation -> Payments -> Ledger -> Shared
```

## A capture, step by step

```mermaid
sequenceDiagram
  participant M as Merchant
  participant A as Api
  participant D as PostgreSQL
  participant P as Provider
  M->>A: POST /capture, Idempotency-Key: k1
  rect rgb(237,244,237)
    note over A,D: transaction 1
    A->>D: claim k1, lock payment, check the transition
    A->>D: store attempt (external_id), payment is CAPTURE_PENDING
  end
  A->>P: capture(external_id), no transaction open, 2 s limit
  alt the provider answers
    P-->>A: approved
    rect rgb(237,244,237)
      note over A,D: transaction 2, all or nothing
      A->>D: attempt SUCCEEDED, payment CAPTURED
      A->>D: event in the outbox, stored answer for k1
      A->>D: journal capture:{attempt}
    end
    A-->>M: 200 CAPTURED
  else no answer in time
    A->>D: attempt UNKNOWN, payment stays CAPTURE_PENDING
    A-->>M: 202 CAPTURE_PENDING
    note over D,P: a webhook or the worker's lookup brings the outcome,<br/>and runs the same transaction 2
  end
```

What each failure leaves behind:

| Where it fails | What is stored | How it ends |
|---|---|---|
| Before transaction 1 commits | Nothing | The client retries, and it is a first attempt |
| After it, before the provider hears of it | An open attempt | The worker looks it up, is told "not found", and sends it again with the same `external_id` |
| After the provider accepted | An open attempt | The worker looks it up and applies the outcome |
| After transaction 2, before the answer reaches the client | Everything | The client retries with the same key and gets the stored answer |

## States

```mermaid
stateDiagram-v2
  direction LR
  state "Payment" as payment {
    [*] --> CREATED
    CREATED --> AUTH_PENDING: authorize
    CREATED --> VOIDED: void
    AUTH_PENDING --> AUTHORIZED: approved
    AUTH_PENDING --> FAILED: declined
    AUTHORIZED --> CAPTURE_PENDING: capture
    AUTHORIZED --> VOID_PENDING: void
    CAPTURE_PENDING --> CAPTURED: approved, journal
    CAPTURE_PENDING --> AUTHORIZED: declined
    VOID_PENDING --> VOIDED: approved
    VOID_PENDING --> AUTHORIZED: declined
  }
```

```mermaid
stateDiagram-v2
  direction LR
  state "Provider attempt" as attempt {
    [*] --> PENDING: stored before the call
    PENDING --> SUCCEEDED
    PENDING --> DECLINED
    PENDING --> UNKNOWN: no answer
    UNKNOWN --> SUCCEEDED: webhook or lookup
    UNKNOWN --> DECLINED: webhook or lookup
  }
```

```mermaid
stateDiagram-v2
  direction LR
  state "Settlement batch" as batch {
    [*] --> OPEN: payments frozen
    OPEN --> LOCKED: approved by someone else
    OPEN --> CANCELLED: payments released
    LOCKED --> PROCESSING: worker starts the payout
    PROCESSING --> PAID: confirmed, journal
    PROCESSING --> FAILED: declined, payments released
    PROCESSING --> UNKNOWN: no answer
    UNKNOWN --> PAID
    UNKNOWN --> FAILED
  }
```

`UNKNOWN` exists on the attempt and on the batch, never on the payment: nothing has been decided about the payment, so it stays where it was. The transition tables are in [ADR 0002](../adr/0002-provider-outcomes.md) and [ADR 0003](../adr/0003-refunds-and-settlement.md).

## From captured money to a paid merchant

```mermaid
flowchart LR
  CAP[Payment captured] --> ST[Provider statement, CSV]
  ST -->|line agrees| MATCH[Matched<br/>journal: bank from clearing]
  ST -->|line disagrees| CASE[Case for a person<br/>no journal]
  CASE -->|corrected line| MATCH
  CASE -->|money is in the bank:<br/>correction by two people| EL
  MATCH --> EL[Eligible]
  EL --> B[Batch, frozen]
  B -->|second person approves| PO[Payout]
  PO -->|confirmed| PAID[Journal: payable from bank]
```

If the merchant owes us for [refunds after an earlier payout](../adr/0008-refunds-after-payout.md), the batch keeps that back. If the bank account does not hold enough, the payout waits.

A merchant is only paid from money that has arrived: a provider statement confirmed it, or two people booked it with a [correction](../adr/0007-corrections.md) for exactly that payment.

## Data

Cash and PromptPay transfers go straight to the shop. They are sales in `pay`, and never touch the ledger, which holds only money that passes through us. See [ADR 0011](../adr/0011-shops-of-ordinary-people.md).

| Schema | Holds |
|---|---|
| `ledger` | Accounts, journals, postings, balance projection. Written only through `ledger.post_journal`. |
| `pay` | Merchants, their products, sales, cash drawers and people, API keys, staff and their sessions, payments, refunds, provider attempts, idempotency keys, inbound webhooks |
| `settle` | Batches and their frozen items |
| `recon` | Statements, lines, runs, cases |
| `ops` | Outbox, inbox, notification deliveries, adjustments, audit trail, `verify_invariants()` |

What expires, removed by the worker every ten minutes:

| Rows | Kept for |
|---|---|
| Finished idempotency keys | 72 hours after they finished |
| Published events and their inbox marks, delivered notifications, webhooks that were processed or ignored | 30 days, longer than Kafka keeps its messages |
| Sessions of staff | 30 days after they expired |
| Unfinished keys, unpublished events, notifications that gave up, contradicting or unknown webhooks | Until someone has dealt with them |
| Journals, payments, attempts, refunds, settlements, statements, cases, audit trail | For good. The application role has no right to delete them. |

Lock order, the same everywhere: attempt, then payment or batch, then balance rows by account ID and slot. Many payments share the balance rows, so captures, refunds and payouts write everything else first and post the journal at the end. Imports and approved corrections take one advisory lock before all of these.

## Decisions

| ADR | About |
|---|---|
| [0001](../adr/0001-stack-and-boundaries.md) | One modular monolith on PostgreSQL; the ledger is not a separate service |
| [0002](../adr/0002-provider-outcomes.md) | Provider calls and unknown outcomes |
| [0003](../adr/0003-refunds-and-settlement.md) | Refunds, fees and settlement |
| [0004](../adr/0004-reconciliation.md) | Reconciliation |
| [0005](../adr/0005-balance-slots.md) | Spreading the two busiest balances |
| [0006](../adr/0006-keep-plans-and-post-last.md) | Keeping query plans and posting the journal last |
| [0007](../adr/0007-corrections.md) | What a manual correction may do |
| [0008](../adr/0008-refunds-after-payout.md) | Refunding a payment that was already paid out |
| [0009](../adr/0009-staff-sign-in.md) | Staff sign in with their company account |
| [0010](../adr/0010-merchant-webhooks.md) | Notifications to any merchant on the internet |
| [0011](../adr/0011-shops-of-ordinary-people.md) | A till for ordinary people: cash, PromptPay, receipts, accounts and the installation |

For use outside the demo: [a shop on its own computer](../shop/README.md), [running it for real](production.md) and [connecting a payment provider](provider-adapter.md).
