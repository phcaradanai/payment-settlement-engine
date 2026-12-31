# ADR 0006: Keep query plans, and post the journal last

**Status:** accepted, after measuring

## Problem

The first load series missed the latency target at 100 and 250 requests per second in about half of its runs, and nobody knew why. Runs of the same code differed by more than ten times.

Latency on a shared laptop is a poor guide, because other programs change it from minute to minute. So the next step was to look at what the database does for **one payment flow**. The number of statements and commits varies much less from run to run than the time they take. That showed three things:

1. **Every connection was wiped after every use.** The database driver sends `DISCARD ALL` when a connection returns to the pool. That also throws away the plans PostgreSQL keeps for the functions, `ledger.post_journal` above all. Every journal was planned from the beginning.
2. **Statements were sent as text each time** and planned each time.
3. **The balance rows were locked too early.** The journal was posted first, and the event, the stored answer and the webhook followed in the same transaction. The balance rows, which many payments share, stayed locked through all those round trips.

None of this is wrong in a result. It costs time in the one place where payments wait for each other, and the wait grows quickly once the CPU is busy.

## Decision

- **Connections are not reset** (`NoResetOnClose`), and the driver prepares statements it sees repeatedly (`MaxAutoPrepare`). Both live in one place, `src/Shared/Db.cs`.
- **Captures, refunds and payouts post their journal last.** The state, the event and the stored answer are written before it, so shared balance rows are locked only for the posting and the commit. One case has a statement after it: when a webhook brings the outcome first, because the reply was lost, that webhook's own row is closed after the journal, in the same transaction. Statement imports and manual corrections are rare and were left as they are.
- **Work that belongs together goes in one statement or one transaction:** a batch of webhooks that repeat a known outcome, a batch of notifications, and closing a webhook together with the outcome it carries.

## What this must not weaken

| Risk | Why it is safe |
|---|---|
| State left on a connection reaches the next request | Nothing here leaves any: no `SET`, no temporary tables, and only advisory locks that end with their transaction. New code has to keep to that. |
| A migration changes a table under a prepared statement | PostgreSQL refuses it with "cached plan must not change result type" and rolls back. `Db` then drops its idle connections and runs the work again. `A_running_system_survives_a_migration_that_adds_columns` fails without that. |
| The event is written before the journal it reports | Both are in one transaction. If the journal is refused, there is no event. |
| A webhook that contradicts the books is skipped as a repetition | Only an event that is equal in every field to what was recorded is skipped. `A_repeated_and_a_contradicting_event_in_one_batch_are_told_apart` |

## Rejected

- **A connection pooler such as PgBouncer.** It adds a part to run and does not remove the planning.
- **`synchronous_commit = off`.** Still no: a confirmed payment could disappear in a power cut.
- **Fewer durable commits by not storing the attempt before the provider is called.** That commit is the reason an interrupted payment can be recovered.

## Result

See [benchmarks](../benchmarks/README.md#what-made-it-slow).
