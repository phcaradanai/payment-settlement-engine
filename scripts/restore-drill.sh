# Sourced by pse.sh. Proves that a backup can become a working system on a server that has never seen this data.
folder=out/restore; mkdir -p "$folder"
now() { date +%s; }
cleanup() { docker rm -f pse-drill-api pse-drill-worker >/dev/null 2>&1 || true; compose --profile drill rm -sfv db-restore >/dev/null 2>&1 || true; }
trap cleanup EXIT
cleanup

tools verify > "$folder/before.txt" || { cat "$folder/before.txt"; exit 1; }
start=$(now)
compose exec -T db pg_dump -U postgres -Fc pse > "$folder/pse.dump"
dumped=$(now)
echo "Backup: $(wc -c < "$folder/pse.dump" | tr -d ' ') bytes in $((dumped - start)) s"

compose --profile drill up -d --wait db-restore >/dev/null 2>&1
restoring=$(now)
# Roles are not part of a dump. The owner comes from the server's own set-up; the application role is created before its grants are restored.
compose --profile drill exec -T db-restore psql -q -v ON_ERROR_STOP=1 -U postgres -d pse -c "set role pse_owner; create role pse_app login"
compose --profile drill exec -T db-restore pg_restore -U postgres -d pse --exit-on-error -j 4 "/$folder/pse.dump"
export PSE_DB_HOST=db-restore
tools setup
restored=$(now)
echo "Restored in $((restored - restoring)) s"

tools verify > "$folder/after.txt" || { cat "$folder/after.txt"; exit 1; }
diff "$folder/before.txt" "$folder/after.txt" && echo "Same ledger digest and row counts as the original, all invariants hold"

compose run -d --no-deps --name pse-drill-api api >/dev/null
PSE_BROKERS="" compose run -d --no-deps --name pse-drill-worker worker >/dev/null
for i in $(seq 1 30); do [ "$(docker inspect -f '{{.State.Health.Status}}' pse-drill-api)" = healthy ] && break; sleep 1; done
PSE_TOOLS_API=http://pse-drill-api:8080 tools smoke --scenario authorize:no_webhook,capture:no_webhook,refund:no_webhook
finished=$(now)
{
  echo "# Restore drill"; echo
  echo "Run on $(date -u +%Y-%m-%dT%H:%MZ). Backup $((dumped - start)) s, restore and re-key $((restored - restoring)) s, backup to first payment on the restored system $((finished - start)) s."; echo
  echo '```'; cat "$folder/after.txt"; echo '```'
} > "$folder/report.md"
echo "The drill's payment now exists at the provider but not in the original system. Its next statement lists a capture and a refund we do not know, and the reconciler opens two MISSING_INTERNAL cases. That is correct."
echo "Payment taken on the restored system $((finished - start)) s after the backup started. Report: $folder/report.md"
