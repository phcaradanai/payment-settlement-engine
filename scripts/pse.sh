#!/bin/sh
# The one entry point behind `make` and scripts/pse.ps1. Needs Docker with Compose, nothing else.
set -eu
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1
[ "$(uname)" = Linux ] && export PSE_USER="$(id -u):$(id -g)"
mkdir -p out

compose() { docker compose --env-file .env -f deploy/compose/compose.yml "$@"; }
tools() { compose run --rm -T --no-deps tools "$@"; }
lab() { docker compose -f deploy/compose/test.yml "$@"; }
in_lab() {
  # Docker refuses a container that asks for more processors than the computer has.
  cpus=$(docker info --format '{{.NCPU}}'); [ "$cpus" -ge 8 ] || export PSE_TEST_CPUS="$cpus"
  said=$(lab up -d --wait 2>&1) || { echo "$said"; exit 1; }
  lab exec -T dev sh -c "$1"
}
need_running() { [ -f .env ] && [ -n "$(compose ps -q api 2>/dev/null)" ] || { echo "The system is not running. Start it with: up"; exit 1; }; }
port() { echo "${PSE_PORT:-$(sed -n 's/^PSE_PORT=//p' .env)}"; }

command="${1:-help}"; [ $# -gt 0 ] && shift

case "$command" in
  up)
    sh scripts/init-env.sh
    profile=""
    if [ "${1:-}" = --observe ]; then export PSE_OTLP=http://otel:4317; profile="--profile observability"; fi
    compose $profile build -q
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
  test)        in_lab 'sh scripts/dev.sh && sh scripts/test.sh Unit' ;;
  integration) in_lab 'sh scripts/dev.sh && sh scripts/test.sh Integration Contract && sh scripts/test.sh Fault' ;;
  e2e)
    # A copy of the system on its own port and data: these tests take payments, pay out and correct the books.
    sh scripts/init-env.sh
    export COMPOSE_PROJECT_NAME=pse-e2e PSE_PORT="${PSE_E2E_PORT:-18082}"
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
    export COMPOSE_PROJECT_NAME=pse-bench PSE_PORT="${PSE_BENCH_PORT:-18081}"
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
restore-drill      back up, restore into an empty server, verify the ledger, take a payment there
smoke | verify     one payment end to end | re-check every ledger invariant
test | integration unit tests | integration, contract and crash tests on real PostgreSQL
e2e                browser tests in a separate copy that is removed afterwards (needs Node)
bench              load test, reconciliation at volume, query comparison, all in a separate copy that is removed afterwards
down [--volumes]   stop; --volumes also deletes the sandbox data
HELP
    ;;
esac
