#!/bin/sh
# The one entry point behind `make` and scripts/pse.ps1. Needs Docker with Compose, nothing else.
set -eu
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1
[ "$(uname)" = Linux ] && export PSE_USER="$(id -u):$(id -g)"
mkdir -p out

setting() { [ ! -f .env ] || sed -n "s/^$1=//p" .env; }
# The backup is part of the system once it is switched on. Starting without it would leave a database that waits for an archive nobody writes.
compose() {
  if [ "${PSE_BACKUP-$(setting PSE_BACKUP)}" = on ]; then docker compose --env-file .env -f deploy/compose/compose.yml -f deploy/compose/backup.yml "$@"
  else docker compose --env-file .env -f deploy/compose/compose.yml "$@"; fi
}
tools() { compose run --rm -T --no-deps tools "$@"; }
lab() { docker compose -f deploy/compose/test.yml "$@"; }
in_lab() {
  # Docker refuses a container that asks for more processors than the computer has.
  cpus=$(docker info --format '{{.NCPU}}'); [ "$cpus" -ge 8 ] || export PSE_TEST_CPUS="$cpus"
  said=$(lab up -d --wait 2>&1) || { echo "$said"; exit 1; }
  lab exec -T dev sh -c "$1"
}
need_running() { [ -f .env ] && [ -n "$(compose ps -q api 2>/dev/null)" ] || { echo "The system is not running. Start it with: up"; exit 1; }; }
port() { echo "${PSE_PORT:-$(setting PSE_PORT)}"; }

command="${1:-help}"; [ $# -gt 0 ] && shift

case "$command" in
  up)
    sh scripts/init-env.sh
    profile=""
    if [ "${1:-}" = --observe ]; then export PSE_OTLP=http://otel:4317; profile="--profile observability"; fi
    compose $profile build -q
    # A new release may change tables that the old copies still use. On one machine a few seconds of silence are the simple answer.
    compose stop api worker >/dev/null 2>&1 || true
    compose $profile up -d --wait --wait-timeout 180
    echo "Console and API: http://127.0.0.1:$(port)"
    [ -z "$profile" ] || echo "Grafana:         http://127.0.0.1:${PSE_GRAFANA_PORT:-18030}"
    ;;
  seed)           need_running; tools demo ;;
  smoke)          need_running; tools smoke ;;
  verify)         need_running; tools verify ;;
  reconcile-demo) need_running; tools reconcile-demo "$@" ;;
  fault-demo)
    need_running
    tools fault-demo
    echo "Stopping the broker"
    compose stop kafka >/dev/null 2>&1
    trap 'compose start kafka >/dev/null 2>&1' EXIT
    tools broker-down
    compose start kafka >/dev/null 2>&1
    tools broker-back
    ;;
  restore-drill) need_running; . scripts/restore-drill.sh ;;
  pitr-drill)
    # Kills a database, so it uses a copy of the system with its own port and data.
    sh scripts/init-env.sh
    export COMPOSE_PROJECT_NAME=pse-pitr PSE_PORT="${PSE_PITR_PORT:-18083}" PSE_BACKUP=on
    [ -n "${KEEP:-}" ] || trap 'b --profile drill --profile tools down --volumes --remove-orphans >/dev/null 2>&1' EXIT
    compose --profile tools build -q
    . scripts/pitr-drill.sh
    ;;
  scan)
    sh scripts/init-env.sh
    compose --profile tools build -q api worker provider tools
    . scripts/scan.sh
    ;;
  shop-drill) . scripts/shop-drill.sh ;;
  production-drill)
    # Builds the images, starts them the way production has to run, and checks it from outside. Leaves nothing behind unless KEEP=1.
    sh scripts/init-env.sh
    compose --profile tools build -q api worker provider tools
    rehearsal() { docker compose -f deploy/production/compose.yml --profile check "$@"; }
    [ -n "${KEEP:-}" ] || trap 'rehearsal down --volumes --remove-orphans >/dev/null 2>&1' EXIT
    rehearsal up -d --wait --wait-timeout 180 proxy worker || { rehearsal logs --no-color --tail 40; exit 1; }
    rehearsal run --rm -T check || { rehearsal logs --no-color --tail 40 api worker keycloak; exit 1; }
    for one in api worker; do
      seen=$(rehearsal exec -T "$one" bash -c 'ls /made/secrets' | tr '\n' ' ')
      case "$seen" in *Owner*|*POSTGRES*|*Rehearsal*|*tls.key*) echo "FAILED: the $one can read $seen"; exit 1 ;; esac
      echo "ok    the $one can read its own secrets only: $seen"
    done
    # The other half of a safe default: what is not fit for production does not start.
    if said=$(rehearsal run --rm -T --no-deps -e Access__StaffKeys=true -e Provider__BaseUrl=http://provider:8080 api 2>&1); then echo "FAILED: the API started with settings that are not fit for production"; exit 1; fi
    case "$said" in *"Access:StaffKeys"*) echo "ok    the API refuses to start with unfit settings and names them" ;; *) echo "$said"; exit 1 ;; esac
    ;;
  test)        in_lab 'sh scripts/dev.sh && sh scripts/test.sh Unit' ;;
  integration) in_lab 'sh scripts/dev.sh && sh scripts/test.sh Integration Contract && sh scripts/test.sh Fault' ;;
  e2e)
    # A copy of the system on its own port and data: these tests take payments, pay out and correct the books.
    sh scripts/init-env.sh
    export COMPOSE_PROJECT_NAME=pse-e2e PSE_PORT="${PSE_E2E_PORT:-18082}" PSE_BACKUP=
    # KEEP=1 leaves the copy running, to look at it or to run the tests again.
    [ -n "${KEEP:-}" ] || trap 'compose down --volumes --remove-orphans >/dev/null 2>&1' EXIT
    compose build -q
    compose up -d --wait --wait-timeout 180
    tools demo
    result=0
    # Arguments go to Playwright, for example: e2e screenshots
    (cd tests/E2E && npm ci --no-audit --no-fund && PSE_URL="http://127.0.0.1:$PSE_PORT" npx playwright test "$@") || result=$?
    tools verify || result=1
    [ "$result" = 0 ] || { mkdir -p out/e2e; compose logs --no-color --tail 300 > out/e2e/logs.txt; echo "Logs of the copy: out/e2e/logs.txt"; }
    exit "$result"
    ;;
  bench)
    # A copy of the system on its own port and data, so a thousand synthetic merchants never end up in the one you look at.
    sh scripts/init-env.sh
    export COMPOSE_PROJECT_NAME=pse-bench PSE_PORT="${PSE_BENCH_PORT:-18081}" PSE_BACKUP=
    compose build -q
    compose up -d --wait --wait-timeout 180
    . scripts/bench.sh
    # KEEP=1 leaves the copy running for another round.
    [ -n "${KEEP:-}" ] || { compose down --volumes --remove-orphans; rm -f out/bench/keys.json; }
    ;;
  down)
    # Keeps the data. `down --volumes` also deletes the sandbox's databases.
    [ ! -f .env ] || compose --profile observability --profile drill down --remove-orphans "$@"
    lab down --remove-orphans "$@"
    ;;
  *)
    cat <<'HELP'
up [--observe]     build and start everything; --observe adds Grafana with metrics, traces and alerts
seed               create synthetic payments, a settlement and reconciliation cases
fault-demo         timeouts, duplicates, races and a real broker outage against the running system
reconcile-demo     plant errors in a provider statement and grade what the reconciler finds
pitr-drill         kill a database under load and restore it, then restore to the moment before a mistake
production-drill   run it all in Production mode with TLS, a real identity provider and a second factor, and check it from outside
shop-drill         the installation for one shop from the first start to the internet, in a separate copy
restore-drill      back up, restore into an empty server, verify the ledger, take a payment there
scan               list what is inside the images and look for known vulnerabilities
smoke | verify     one payment end to end | re-check every ledger invariant
test | integration unit tests | integration, contract and crash tests on real PostgreSQL
e2e                browser tests in a separate copy that is removed afterwards (needs Node)
bench              load test, reconciliation at volume, query comparison, all in a separate copy that is removed afterwards
down [--volumes]   stop; --volumes also deletes the sandbox data
HELP
    ;;
esac
