# Database cost of one payment flow at 100 requests/s, old and new build in the order old new new old
export MSYS_NO_PATHCONV=1 COMPOSE_PROJECT_NAME=pse-bench PSE_PORT=18081
K="docker compose --env-file .env -f deploy/compose/compose.yml run --rm -T --no-deps"
P="docker exec pse-bench-db-1 psql -U postgres -At"
out=docs/benchmarks/raw/old-and-new/cost.txt
$P -c "alter system set shared_preload_libraries='pg_stat_statements'" -c "alter system set pg_stat_statements.track='all'" >/dev/null 2>&1 || $P -c "alter system set shared_preload_libraries='pg_stat_statements'"
docker restart pse-bench-db-1 >/dev/null; until docker exec pse-bench-db-1 pg_isready -q -U postgres; do sleep 1; done
for d in postgres; do $P -d $d -c "create extension if not exists pg_stat_statements" >/dev/null; done
$P -c "alter system set pg_stat_statements.track='all'" -c "alter system set pg_stat_statements.track_planning=on" -c "select pg_reload_conf()" >/dev/null
echo "# 100 requests/s, 20 flows per second for 15 s = 300 flows, after a warm-up. pg_stat_statements with track_planning was on, which costs time itself." > $out
i=0
for v in before latest latest before; do i=$((i+1))
  sh out/diag/variant.sh $v; sleep 1
  $K -e NAME=warm -e RUN_ID="$(date +%s)" -e RATE=100 -e SECONDS=4 -e WARMUP=4 -e SEED=1 k6 run --quiet --no-usage-report /load/payments.js >/dev/null 2>&1; sleep 2
  $P -c "select pg_stat_statements_reset()" >/dev/null
  c() { for x in db api worker; do docker exec pse-bench-$x-1 awk '/^usage_usec/{print $2}' /sys/fs/cgroup/cpu.stat; done | tr '\n' ' '; }
  a=$(c)
  l=$($K -e NAME=cost-$v-$i -e RUN_ID="$(date +%s)" -e RATE=100 -e SECONDS=10 -e WARMUP=5 -e SEED=100 k6 run --quiet --no-usage-report /load/payments.js 2>/dev/null | tr '\n' ' '); sleep 2
  b=$(c)
  { echo "$i $v: $l"
  echo "$a $b" | awk '{printf "  cpu ms per flow: db %.1f api %.1f worker %.1f\n",($4-$1)/3e5,($5-$2)/3e5,($6-$3)/3e5}'
  $P -F' ' -c "select '  per flow: statements', round(sum(calls) filter (where toplevel)/300.0,1), ' planning ms', round((sum(total_plan_time))::numeric/300,2), ' execution ms', round((sum(total_exec_time) filter (where toplevel))::numeric/300,2), ' commits', round(sum(calls) filter (where query ilike 'commit%')/300.0,1), ' connection resets', round(coalesce(sum(calls) filter (where query ilike 'discard all%'),0)/300.0,1) from pg_stat_statements s"
  $P -F' ' -c "select '  post_journal ms per call', round((sum(total_exec_time)/sum(calls))::numeric,2), ' calls per flow', round(sum(calls)/300.0,2) from pg_stat_statements where toplevel and query like '%post_journal(%'"; } | tee -a $out
done
