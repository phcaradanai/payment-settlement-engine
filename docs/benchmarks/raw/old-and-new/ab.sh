# name rate seconds warmup : one measured run with its cost and what the rest of the machine was doing
export MSYS_NO_PATHCONV=1 COMPOSE_PROJECT_NAME=pse-bench PSE_PORT=18081
n=$1; rate=$2; s=$3; w=$4
snap() { for c in db api worker provider kafka; do docker exec pse-bench-$c-1 sh -c 'cat /sys/fs/cgroup/cpu.stat' 2>/dev/null | awk -v c=$c '/^usage_usec/{print c, $2}'; done
  docker exec pse-bench-db-1 sh -c "awk '/^cpu /{print \"busy\", (\$2+\$3+\$4+\$7+\$8)*10000}' /proc/stat; awk '/some/{sub(\"total=\",\"\",\$5);print \"psi\",\$5}' /proc/pressure/cpu; awk '{print \"now\",\$1*1000000}' /proc/uptime"; }
snap > out/diag/$n-before.txt
line=$(docker compose --env-file .env -f deploy/compose/compose.yml run --rm -T --no-deps -e NAME="$n" -e RUN_ID="$(date +%s)" -e RATE="$rate" -e SECONDS="$s" -e WARMUP="$w" -e SEED="$rate" k6 run --quiet --no-usage-report /load/payments.js 2>/dev/null | tr '\n' ' ')
snap > out/diag/$n-after.txt
awk -v f=$(( (rate*(s+w))/5 )) -v l="$line" 'NR==FNR{a[$1]=$2;next}{d[$1]=$2-a[$1]}END{own=d["db"]+d["api"]+d["worker"]+d["provider"]+d["kafka"]; printf "%s| db %.1f api %.1f worker %.1f cpu-ms/flow | cores: ours %.1f others %.1f | cpu pressure %.0f%%\n", l, d["db"]/f/1000,d["api"]/f/1000,d["worker"]/f/1000, own/d["now"], (d["busy"]-own)/d["now"], 100*d["psi"]/d["now"]}' out/diag/$n-before.txt out/diag/$n-after.txt
