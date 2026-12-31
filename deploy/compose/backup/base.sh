#!/bin/sh
# base.sh EVERY_SECONDS KEEP: a full copy every EVERY_SECONDS. 0 makes one copy and stops.
set -eu
newest() { ls -1 /archive/base | sort | tail -1; }
while :; do
  # A restart must not make a copy before it is due. Each new one pushes out the oldest, and seven restarts in a day would leave a day.
  if [ "$1" != 0 ] && [ -n "$(newest)" ]; then
    age=$(($(date -u +%s) - $(date -u -D %Y%m%dT%H%M%SZ -d "$(newest)" +%s)))
    if [ "$age" -lt "$1" ]; then echo "The newest base backup is $age s old. The next one is due in $(($1 - age)) s"; sleep $(($1 - age)); fi
  fi
  rm -rf /archive/base/.unfinished
  pg_basebackup -D /archive/base/.unfinished -X none --checkpoint=fast --no-password
  # A copy that does not match its own checksums is not a backup. The changes since then are only proved by restoring, see the drill.
  pg_verifybackup -q -n /archive/base/.unfinished
  # Named after the moment it was complete: it can be restored to any time after that.
  name=$(date -u +%Y%m%dT%H%M%SZ)
  mv /archive/base/.unfinished "/archive/base/$name"
  echo "Base backup $name"
  ls -1 /archive/base | sort -r | tail -n +$(($2 + 1)) | while read -r old; do rm -rf "/archive/base/${old:?}"; echo "Removed base backup $old"; done
  oldest=$(ls -1 /archive/base | sort | head -1)
  first=$(sed -n 's/^START WAL LOCATION: .*(file \([0-9A-F]*\)).*/\1/p' "/archive/base/$oldest/backup_label")
  pg_archivecleanup /archive/wal "${first:?}"
  [ "$1" != 0 ] || exit 0
done
