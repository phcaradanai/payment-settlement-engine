#!/bin/sh
# Runs inside the backup container. The files go to the folder shop-files/backups of the shop.
#   daily            one file a day, for as long as the shop is open
#   now [reason]     one file at once
#   thin             deletes daily files that nobody needs any more, which `daily` also does
#   restore FILE     puts the shop back to how it was in that file, or changes nothing at all
set -eu
export PGOPTIONS='-c client_min_messages=warning'
umask 077
folder=/backups

# Prints the name of the file, or nothing if there is no shop yet. Every step says for itself what happens when it fails: `set -e` does not reach
# into a function whose result somebody looks at, and the half of a backup must never look like a whole one.
write() {
  known=$(psql -Atc "select to_regclass('pay.merchant') is not null") || return 1
  [ "$known" = t ] || return 0
  known=$(psql -Atc "select exists (select 1 from pay.merchant)") || return 1
  [ "$known" = t ] || return 0
  # A name of its own, because the daily one and one by hand can run at the same time.
  part=$(mktemp "$folder/.unfinished.XXXXXX") || return 1
  # Reads every row back. The list at the beginning of a file is complete even when half of the file is missing.
  if pg_dump -Fc -f "$part" && pg_restore -f /dev/null "$part" && pg_restore -l "$part" | grep -q 'TABLE DATA pay sale ' && chown "$(stat -c %u:%g "$folder")" "$part"; then
    name="shop-$(date +%Y-%m-%d_%H-%M-%S)$1.dump"
    mv "$part" "$folder/$name" && echo "$name"
  else
    rm -f -- "$part"
    echo "The backup is not complete" >&2
    return 1
  fi
}
# The last ten of one kind.
tidy() { ls -1 "$folder" | grep -E "$1" | sort -r | tail -n +11 | while read -r old; do rm -f -- "$folder/$old"; done; }
# Of the daily ones, two weeks of days and before that eight weeks with one day each. Every file holds all photos, so sixty of them would fill the disk.
thin() {
  days=0; weeks=0; last=
  ls -1 "$folder" | grep -E '^shop-[0-9_-]+-daily\.dump$' | sort -r | while read -r file; do
    day=${file#shop-}; week=$(date -d "${day%%_*} 12:00:00" +%G-%V)
    if [ "$days" -lt 14 ]; then days=$((days + 1)); last=$week
    elif [ "$week" != "$last" ] && [ "$weeks" -lt 8 ]; then weeks=$((weeks + 1)); last=$week
    else rm -f -- "$folder/$file"; fi
  done
}

case "${1:-daily}" in
  daily)
    while :; do
      ls "$folder" | grep -q "^shop-$(date +%Y-%m-%d)_.*-daily\.dump$" || write -daily || echo "The backup did not work. Trying again in ten minutes."
      thin
      # What a run left behind that was switched off in the middle.
      find "$folder" -maxdepth 1 -name '.unfinished*' -mmin +720 -exec rm -f {} +
      sleep 600
    done ;;
  thin) thin ;;
  now)
    write "${2:+-$2}"
    [ -z "${2:-}" ] || tidy "^shop-[0-9_-]+-$2\\.dump$" ;;
  restore)
    file="$folder/$(basename "$2")"
    [ -f "$file" ] || { echo "There is no such file: $2"; exit 1; }
    trap 'rm -f /tmp/drop.sql /tmp/shop.sql' EXIT
    pg_restore -f /tmp/shop.sql "$file"
    # The way back, if this turns out to be the wrong file.
    write -before-restore || exit 3
    tidy '^shop-[0-9_-]+-before-restore\.dump$'
    psql -Atc "select format('drop schema %I cascade;', nspname) from pg_namespace where nspowner = 'pse_owner'::regrole" > /tmp/drop.sql
    echo 'drop table if exists public.schema_migration;' >> /tmp/drop.sql
    psql -q -v ON_ERROR_STOP=1 --single-transaction -f /tmp/drop.sql -f /tmp/shop.sql >/dev/null
    echo "Restored from $(basename "$2")" ;;
esac
