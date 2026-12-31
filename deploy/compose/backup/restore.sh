#!/bin/sh
# Starts a server from the newest base backup that is old enough and replays the archived changes: all of them, or up to TARGET_TIME (UTC).
set -eu
data=/var/lib/postgresql/data
limit=99999999T999999Z
[ -z "${TARGET_TIME:-}" ] || limit="$(echo "$TARGET_TIME" | tr -d ':-' | cut -c1-15 | tr ' ' 'T')Z"
base=$(ls -1 /archive/base | sort | awk -v limit="$limit" '$0 < limit' | tail -1)
[ -n "$base" ] || { echo "No base backup is older than ${TARGET_TIME:-now}"; exit 1; }
echo "Restoring from base backup $base${TARGET_TIME:+ up to $TARGET_TIME UTC}"
cp -a "/archive/base/$base/." "$data/"
# The last value counts. The copy brought the original's settings with it, and nobody receives the changes of this server yet.
cat >> "$data/postgresql.auto.conf" <<'CONF'
synchronous_standby_names = ''
restore_command = 'cp /archive/wal/%f %p 2>/dev/null || cp /archive/wal/%f.partial %p'
recovery_target_timeline = 'latest'
recovery_target_action = 'promote'
CONF
[ -z "${TARGET_TIME:-}" ] || echo "recovery_target_time = '$TARGET_TIME+00'" >> "$data/postgresql.auto.conf"
touch "$data/recovery.signal"
chown -R postgres:postgres "$data"
chmod 700 "$data"
exec gosu postgres postgres -c shared_buffers=256MB -c max_connections=200
