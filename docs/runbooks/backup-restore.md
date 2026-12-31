# Database outage and restore

## PostgreSQL is down

**Signal:** alert "API is failing"; `/health/ready` answers `503`.

- Nothing is accepted while it is down. There is no fallback that could invent a result.
- Requests that were waiting for the provider when it went down are safe: the attempt was stored *before* the provider was asked, and the worker finishes it later.
- Start the database. The first request on each old connection may still get a `503`. Clients retry with the same idempotency key.

## Which copy to restore from

| You have | You lose | Practised by |
| --- | --- | --- |
| Continuous backup, synchronous | Nothing that was confirmed to a merchant | `make pitr-drill` |
| Continuous backup, not synchronous | The last moments before the crash | not measured |
| A dump | Everything after the dump | `make restore-drill` |

The continuous backup is off until you write `PSE_BACKUP=on` into `.env` and run `make up`. From then on it belongs to the system: every `up`, `down` and drill includes it. Do not start the parts by hand without `backup.yml`.

- `backup-wal` receives every change as it happens. `backup-base` makes a full copy once a day, checks it against its own checksums and keeps seven. A restart does not make one before it is due, so seven copies are seven days.
- With `PSE_BACKUP_SYNC=pse_backup` a payment only counts as recorded once the archive has it as well. **The price:** while the archive is down, no payment can be recorded. Decide this before you need it. Two receivers, or a managed database with a synchronous standby, remove that price.
- On one machine the archive dies with the machine. For real use it belongs in another building, encrypted, where the database's own administrator cannot delete it.

- **To switch it off:** remove the line from `.env`, run `make up`, then give up the place in the archive: `docker compose --env-file .env -f deploy/compose/compose.yml exec db psql -U postgres -c "select pg_drop_replication_slot('pse_backup')"`. Until you do, the database keeps up to 8 GB for a receiver that never comes, and the alert stays.

**Signals:** alert "Backup is not receiving" (nothing is connected) and "Backup is falling behind" (more than 256 MB). The database keeps at most 8 GB for a receiver that is away. After that the receiver can never catch up: the alert stays, and the way out is a new slot and a new base backup.

## The database is lost: restore everything there is

1. **Stop the API, the worker and `backup-wal`** so that only one system is alive and the archive stays as it is.
2. Start the restored server: `docker compose --env-file .env -f deploy/compose/compose.yml -f deploy/compose/backup.yml --profile drill up -d --wait db-pitr`. The drill keeps its data in memory. For the real thing give `db-pitr` a volume. [restore.sh](../../deploy/compose/backup/restore.sh) shows each step.
3. Run `verify` against it with `PSE_DB_HOST=db-pitr`. It must show no violation.
4. Start the worker first and let it empty its list of open attempts. Then start the API.
5. Start a new continuous backup of the new server at once. Until its first base backup is complete you have only the old archive.

## A person or a release destroyed data: go back to a moment

The same, with `PSE_RESTORE_TO='2026-12-31 09:21:04'` (UTC) before step 2. Everything after that moment is gone from this server, so first try to keep the damaged database and to repair it with corrections. If you do go back, use the next section for what happened in between.

## Restore from a dump

`make restore-drill` does all of this against a second, empty server and proves the result. Read `scripts/restore-drill.sh` for the exact commands.

1. **Stop the API and the worker** that point at the old database, so that only one system is alive.
2. Create the roles on the new server. A dump does not contain them.
3. `pg_restore --exit-on-error` the newest dump.
4. Run `setup` (in production `migrate`) with the new server's address. It applies missing migrations and sets the application password.
5. Run `make verify`. It must show no violation. Compare its "Ledger digest" with the one stored at backup time.
6. Start the worker first and let it empty its list of open attempts. Then start the API.

## What was lost in between

Everything after the restored moment is gone **from our side**, but the provider still has it:

1. Webhooks for operations we no longer know end as `UNMATCHED`.
2. The next provider statement raises `MISSING_INTERNAL` for each of them.
3. Those cases are the exact list of what to rebuild. Each needs a correction with a second person's approval: debit bank clearing with what arrived, credit the merchant and fee revenue. Batches contain payments only, so the merchant's share has to be paid outside this system.

The restore drill shows this on a small scale. It takes a payment on the restored copy, which the original system never hears of. The next statement imported into the original raises exactly two `MISSING_INTERNAL` cases, one for the capture and one for the refund.

## What the drills measured

**Continuous backup, 2026-12-31.** The database was killed (`SIGKILL`) while eight clients took payments, with the synchronous backup on. All 303 payments that the API had confirmed were on the restored server with their journal, and all 28 ledger checks passed. The same archive was then restored to a moment before those payments: same ledger digest and row counts as noted at that moment. Replaying took under a second, but this was a small database (about 2 MB of changes). A large one needs time for copying its base backup and for replaying up to a day of changes, and that was not measured.

## Going back a release

Migrations only go forward, and an applied migration must never be edited: `setup` refuses to start if its checksum changed.

1. Take a dump **before** every upgrade.
2. Look at the migrations of the new release. If each one only **adds** something (an index, a column with a default, a permission), start the old images again. `setup` of the old release skips migrations it does not know, and the data stays.
3. If one changes or removes something the old code uses, do not go back. Prepare a corrected new release instead.
4. Run `make smoke` and `make verify` after either step.
5. The last resort is to restore the dump from step 1. Everything after it is lost on our side and has to be rebuilt as described above.

Practised on 2026-12-30: the release with migrations 0007 and 0008 was started on a copy with 28,888 journals, then the release before it on the same data, then the new one again. Each time a payment was taken and refunded, and all 19 ledger checks passed. Both migrations only add, so this proves step 2 for them and not for every future migration. No payment was in progress during the switch.

**Migrations 0009 to 0012 are not such a case.** 0009 adds rules for settlement items and replaces an index, 0010 changes which accounts may be negative, and going back across them was not practised. **0010 cannot be applied under running copies either**, forward: the release before it looks for the one account of a merchant and then finds two. Stop its API and worker first; `make up` does. The way forward across 0009 was: on a copy of a running installation it kept the ledger digest, and all 26 checks passed on the old rows.

## Record

Write down: time of the backup or the moment you went back to, time of the restore, both digests, the number of `MISSING_INTERNAL` cases, and who approved the corrections. The drills write the first part to `out/restore/report.md` and `out/pitr/report.md`.
