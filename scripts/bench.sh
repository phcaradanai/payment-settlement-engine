# Sourced by pse.sh. Settings: RATES="25 100 250" RUNS=3 SECONDS_EACH=45 FAULTS=0 VOLUME=1 COMPARE_SLOTS= FIRST_RUN=1 PATIENCE=60 QUIET=400 KEEP=
folder=out/bench; mkdir -p "$folder"
rates="${RATES:-25 100 250}"; runs="${RUNS:-3}"; length="${SECONDS_EACH:-45}"; warmup="${WARMUP:-10}"; label="${LABEL:-r}"
[ -f "$folder/keys.json" ] && [ -z "${RESEED:-}" ] || tools bench-seed --merchants 1000

source_hash() { find src db web/src web/package-lock.json deploy/compose Directory.Packages.props tests/Load -type f -not -path '*/bin/*' -not -path '*/obj/*' | LC_ALL=C sort | xargs sha256sum | sha256sum | cut -c1-16; }
{
  echo "date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "commit: $(git rev-parse HEAD 2>/dev/null || echo 'none, the tree was not committed')"
  echo "source hash (src, db, web, compose, load script): $(source_hash)"
  echo "cpu: $(compose exec -T db grep -m1 'model name' /proc/cpuinfo | cut -d: -f2 | xargs)"
  echo "docker: $(docker info --format '{{.NCPU}} logical CPUs, {{.MemTotal}} bytes memory, server {{.ServerVersion}}, {{.OperatingSystem}}')"
  echo "postgres: $(compose exec -T db postgres --version | xargs), fsync=$(compose exec -T db psql -U postgres -Atc 'show fsync'), synchronous_commit=$(compose exec -T db psql -U postgres -Atc 'show synchronous_commit')"
  echo "k6: $(compose run --rm -T --no-deps k6 version 2>/dev/null | head -1)"
  echo "simulated provider delay: $(sed -n 's/^PSE_PROVIDER_LATENCY_MS=//p' .env | grep . || echo 40) ms per call"
  echo "load generator: same machine as the system under test"
} > "$folder/environment.txt"

# Other containers on this machine distort latency, so a run starts only when they are quiet, and their load is recorded next to ours.
stats() { docker stats --no-stream --format '{{.Name}},{{.CPUPerc}},{{.MemUsage}}' | awk -F, -v t="$(date +%s)" '{ sub("%","",$2); if ($1 ~ /^pse-bench-/) { sub("^pse-bench-","",$1); print t "," $1 "," $2 "," $3 } else other += $2 } END { print t ",others," other+0 "," }'; }
watch_containers() { while :; do stats; done; }
wait_for_quiet() {
  for i in $(seq 1 "${PATIENCE:-60}"); do
    busy="$(stats | awk -F, '$2 == "others" { print int($3) }')"
    [ "$busy" -lt "${QUIET:-400}" ] && return 0
    [ "$i" = 1 ] && echo "Waiting: other containers use $busy% CPU"
    sleep 8
  done
  echo "Still busy, measuring anyway: other containers use $busy% CPU"
}
set_slots() { compose exec -T db psql -q -U postgres -d pse -c "create or replace function ledger.slots() returns int language sql stable as 'select $1'"; }

one_run() { # name rate
  wait_for_quiet
  since="$(date -u +%Y-%m-%dT%H:%M:%S.000Z)"
  watch_containers > "$folder/$1-containers.csv" & watcher=$!
  tools bench-sample --name "$1" --seconds $((length + warmup)) > /dev/null 2>&1 & sampler=$!
  compose run --rm -T --no-deps -e NAME="$1" -e RUN_ID="$(date +%s)" -e RATE="$2" -e SECONDS="$length" -e WARMUP="$warmup" -e FAULTS="${FAULTS:-0}" -e SEED="$2" k6 run --quiet --no-usage-report /load/payments.js 2>/dev/null || true
  kill "$watcher" 2>/dev/null || true; wait "$watcher" 2>/dev/null || true; wait "$sampler" || true
  tools bench-drain --name "$1" --since "$since" 2>/dev/null
}

if [ -z "${ONLY_VOLUME:-}" ]; then
  if [ -n "${COMPARE_SLOTS:-}" ]; then
    # The same code and data with one balance row per account and with sixteen, taking turns.
    trap 'set_slots 16' EXIT
    for run in $(seq "${FIRST_RUN:-1}" "$runs"); do for rate in $rates; do for slots in 1 16; do set_slots "$slots"; one_run "slots$slots-$rate-$run" "$rate"; done; done; done
  else
    for run in $(seq "${FIRST_RUN:-1}" "$runs"); do for rate in $rates; do one_run "$label$rate-$run" "$rate"; done; done
  fi
fi
if [ "${VOLUME:-1}" = 1 ]; then
  tools reconcile-demo --payments 0 --errors 300 --seed 11
  cp out/reconciliation/report.md "$folder/reconciliation.md"
  tools bench-queries
fi
ls "$folder"/*-k6.json >/dev/null 2>&1 && tools bench-report || true
