# Sourced by pse.sh, on a copy of the system. Two disasters: the database dies in the middle of the work, and a person destroys data.
folder=out/pitr; mkdir -p "$folder"
b() { compose "$@"; }
now() { date +%s; }
restore() { # a time, or nothing for everything there is
  b --profile drill rm -sfv db-pitr >/dev/null 2>&1 || true
  PSE_RESTORE_TO="$1" b --profile drill up -d --no-deps --wait db-pitr >/dev/null 2>&1 || { b --profile drill logs --no-color --tail 40 db-pitr; exit 1; }
  b --profile drill logs --no-color --no-log-prefix db-pitr | grep -m1 "^Restoring"
}
on_restored() ( export PSE_DB_HOST=db-pitr; tools "$@" )

export PSE_BACKUP_SYNC=pse_backup
b up -d --wait --wait-timeout 180 api worker backup-wal >/dev/null 2>&1 || { b logs --no-color --tail 40; exit 1; }
b run --rm -T backup-base 0 1 2>/dev/null
tools demo >/dev/null
tools verify > "$folder/before-mistake.txt" || { cat "$folder/before-mistake.txt"; exit 1; }
moment=$(b exec -T db psql -U postgres -d pse -Atc "select to_char(clock_timestamp() at time zone 'utc', 'YYYY-MM-DD HH24:MI:SS.US')")
echo "Books noted at $moment UTC"

# First disaster. Payments keep coming in, and the database is gone from one moment to the next.
tools pitr-load --seconds 14 > "$folder/confirmed.txt" 2>/dev/null &
load=$!
sleep 9
b kill -s KILL db >/dev/null 2>&1
died=$(now)
wait $load || true
b stop -t 5 backup-wal api worker provider >/dev/null 2>&1
[ -z "$(b ps -q --status running db)" ] || { echo "The database is running again, so this would prove nothing"; exit 1; }
confirmed=$(grep -c '^confirmed' "$folder/confirmed.txt" || true)
[ "$confirmed" -gt 20 ] || { echo "Only $confirmed payments were confirmed before the crash, which proves nothing"; exit 1; }
restoring=$(now)
restore ""
on_restored pitr-compare < "$folder/confirmed.txt" > "$folder/after-crash.txt" || { cat "$folder/after-crash.txt"; exit 1; }
cat "$folder/after-crash.txt"
on_restored verify > "$folder/after-crash-books.txt" || { cat "$folder/after-crash-books.txt"; exit 1; }
recovered=$(now)
echo "All ledger checks pass on the restored server. Restore and checks took $((recovered - restoring)) s"

# Second disaster: the same archive, but only up to the moment before the mistake. Here everything that came later counts as the mistake.
restore "$moment"
on_restored verify > "$folder/after-mistake.txt" || { cat "$folder/after-mistake.txt"; exit 1; }
diff "$folder/before-mistake.txt" "$folder/after-mistake.txt"
echo "Restored to $moment UTC: same ledger digest and row counts as noted then"
{
  echo "# Point-in-time recovery drill"; echo
  echo "Run on $(date -u +%Y-%m-%dT%H:%MZ). The database was killed under load. $(cat "$folder/after-crash.txt")"
  echo "Restore on another server and all ledger checks: $((recovered - restoring)) s. Restored to $moment UTC as well: same digest and row counts as noted at that moment."; echo
  echo '```'; cat "$folder/after-mistake.txt"; echo '```'
} > "$folder/report.md"
echo "Report: $folder/report.md"
