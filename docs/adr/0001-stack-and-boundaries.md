# ADR 0001: C#/.NET modular monolith on PostgreSQL

**Status:** accepted

## Decision

- C# on .NET 10 (LTS). One language for every backend process.
- PostgreSQL is the only authority for payment state and balances.
- One modular monolith, compiled into two processes that share a database:
  - `Api`: HTTP for merchants, the operator console and inbound webhooks.
  - `Worker`: recovery of unknown outcomes, webhook processing, settlement execution, outbox relay, merchant notifications.
- `ProviderSimulator` is a **separate process with its own database**. If it shared state with the engine, the crash tests and the "one provider operation" tests would prove nothing.
- SQL is written by hand (Npgsql + Dapper). Locking order and constraints are the core of this project, so they stay visible instead of sitting behind an ORM.

## Module dependencies

```
Api, Worker, Tools -> Settlement, Reconciliation -> Payments -> Ledger -> Shared
```

`Ledger` knows nothing about payments. It accepts balanced postings with a business event ID.

## Why the ledger is not a separate service

Posting a journal and moving the payment state are one local transaction. Splitting them would replace that with a cross-service recovery protocol and gain nothing at this scale. If it is ever split, `business_event_id` is already the idempotency key such a protocol needs.

## Kafka is not on the correctness path

Events leave through a transactional outbox after commit. If the broker is down, payments continue and notifications catch up later.
