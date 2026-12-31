# Runbooks

| Signal | Runbook |
|---|---|
| A payment stays in `CAPTURE_PENDING`, or "Stuck calls" is above zero in Grafana | [Pending capture](pending-capture.md) |
| A webhook is marked `CONFLICT` or `UNMATCHED` | [Duplicate and contradicting events](duplicate-events.md) |
| Open reconciliation cases, a broken ledger invariant, or a ledger check that has stopped | [Reconciler discrepancy](reconciler-discrepancy.md) |
| An approved batch does not reach `PAID` or `FAILED` | [Stale settlement](stale-settlement.md) |
| The event backlog grows, or notifications are given up | [Broker outage](broker-outage.md) |
| PostgreSQL is down or its data is lost | [Database outage and restore](backup-restore.md) |

Rules for all of them:

1. **Never edit the database by hand.** The application role cannot, and the owner role is for migrations. A wrong amount is corrected with an adjustment: one person proposes it with a reason, another approves it, and it is posted as a new journal.
2. **Never decide an unknown outcome yourself.** Only the provider knows it.
3. Commands below are written for `make`. On Windows, `scripts/pse.ps1 verify` is the same as `make verify`.
4. "Console" is the operator console at `http://127.0.0.1:18080`. Alerts are visible in Grafana when the system was started with `up --observe`.
