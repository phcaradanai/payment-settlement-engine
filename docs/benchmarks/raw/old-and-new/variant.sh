# tag : run api, worker and provider from this build
export MSYS_NO_PATHCONV=1 COMPOSE_PROJECT_NAME=pse-bench PSE_PORT=18081
printf 'services:\n  api: { image: "pse-api:%s" }\n  worker: { image: "pse-worker:%s" }\n  provider: { image: "pse-provider:%s" }\n' $1 $1 $1 > out/diag/ov.yml
docker compose --env-file .env -f deploy/compose/compose.yml -f out/diag/ov.yml up -d --wait --no-build --no-deps api worker provider > out/diag/up.log 2>&1 || tail -5 out/diag/up.log
