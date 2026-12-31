# Database outage and restore

## PostgreSQL is down

**Signal:** alert "API is failing"; `/health/ready` answers `503`.

- Nothing is accepted while it is down. There is no fallback that could invent a result.
- Requests that were waiting for the provider when it went down are safe: the attempt was stored *before* the provider was asked, and the worker finishes it later.
- Start the database. The first request on each old connection may still get a `503`. Clients retry with the same idempotency key.

## The data is lost: restore

`make restore-drill` does all of this against a second, empty server and proves the result. Read `scripts/restore-drill.sh` for the exact commands.

1. **Stop the API and the worker** that point at the old database, so that only one system is alive.
2. Create the roles on the new server. A dump does not contain them.
3. `pg_restore --exit-on-error` the newest dump.
4. Run `setup` with the new server's address. It applies missing migrations and sets the application password.
5. Run `make verify`. It must show no violation. Compare its "Ledger digest" with the one stored at backup time.
6. Start the worker first and let it empty its list of open attempts. Then start the API.

## What was lost between the backup and the outage

This lab makes full dumps, not continuous archiving. Everything after the dump is gone **from our side**, but the provider still has it:

1. Webhooks for operations we no longer know end as `UNMATCHED`.
2. The next provider statement raises `MISSING_INTERNAL` for each of them.
3. Those cases are the exact list of what to rebuild. Each needs a correction with a second person's approval: debit bank clearing with what arrived, credit the merchant and fee revenue. Batches contain payments only, so the merchant's share has to be paid outside this system.

The drill shows this on a small scale. It takes a payment on the restored copy, which the original system never hears of. The next statement imported into the original raises exactly two `MISSING_INTERNAL` cases, one for the capture and one for the refund.

A real deployment would use continuous archiving with point-in-time recovery and would measure the possible loss. This lab does not claim one.

## Going back a release

Migrations only go forward, and an applied migration must never be edited: `setup` refuses to start if its checksum changed.

1. Take a dump **before** every upgrade.
2. Look at the migrations of the new release. If each one only **adds** something (an index, a column with a default, a permission), start the old images again. `setup` of the old release skips migrations it does not know, and the data stays.
3. If one changes or removes something the old code uses, do not go back. Prepare a corrected new release instead.
4. Run `make smoke` and `make verify` after either step.
5. The last resort is to restore the dump from step 1. Everything after it is lost on our side and has to be rebuilt as described above.

Practised on 2026-12-30: the release with migrations 0007 and 0008 was started on a copy with 28,888 journals, then the release before it on the same data, then the new one again. Each time a payment was taken and refunded, and all 19 ledger checks passed. Both migrations only add, so this proves step 2 for them and not for every future migration. No payment was in progress during the switch.

**Migration 0009 is not such a case.** It adds rules for settlement items and replaces an index, and going back across it was not practised. The way forward was: on a copy of a running installation it kept the ledger digest, and all 26 checks passed on the old rows.

## Record

Write down: time of the dump, time of the restore, both digests, the number of `MISSING_INTERNAL` cases, and who approved the corrections. The drill writes the first part to `out/restore/report.md`.
