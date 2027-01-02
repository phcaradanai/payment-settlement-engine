# Sourced by pse.sh. The shop installation from the first start to the last: open a shop, sell, back up, lose something, restore, close, open again,
# and put it on the internet behind TLS. Everything goes through the same script that a person starts by double-clicking.
clean() { docker compose -p pse-shop-drill down --volumes --remove-orphans >/dev/null 2>&1; }
clean # whatever an interrupted drill left behind
rm -rf out/shop-drill; mkdir -p out/shop-drill
folder="$(cd out/shop-drill && { pwd -W 2>/dev/null || pwd; })"
export COMPOSE_PROJECT_NAME=pse-shop-drill PSE_SHOP_FILES="$folder" PSE_SHOP_TLS=local_certs PSE_SHOP_HTTP_PORT=18480 PSE_SHOP_HTTPS_PORT=18443 PSE_SHOP_EDGE=10.213.10.0/24
kit() { sh deploy/shop/shop.sh "$@"; }
all() { PSE_SHOP_DOMAIN=shop.localhost PSE_SHOP_SETUP_CODE=x docker compose --env-file "$folder/shop.env" -f deploy/shop/compose.yml -f deploy/shop/online.yml "$@"; }
[ -n "${KEEP:-}" ] || trap 'clean' EXIT
fail() { echo "FAILED: $1"; [ ! -f "$folder/answer" ] || head -c 600 "$folder/answer"; all logs --no-color --tail 20 api migrate backup | tail -60; exit 1; }
jar="$folder/cookies"; password="drill-$(od -An -N9 -tx1 /dev/urandom | tr -d ' \n')"
# ask STATUS METHOD PATH [BODY]
ask() {
  got=$(curl -sS -k -o "$folder/answer" -w '%{http_code}' -b "$jar" -c "$jar" -X "$2" -H 'Content-Type: application/json' -H 'Sec-Fetch-Site: same-origin' -H "Idempotency-Key: $(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')" ${4:+--data "$4"} --resolve shop.localhost:18443:127.0.0.1 "$at$3") || fail "$2 $3: no answer"
  [ "$got" = "$1" ] || fail "$2 $3 answered $got instead of $1"
}
says() { grep -q "$1" "$folder/answer" || fail "expected $1"; }
sale='{"lines":[{"quantity":2,"name":"Boat noodles","unit_minor":5000}],"method":"%s","total_minor":10000}'

kit start | tee "$folder/start.txt"
[ -f "$folder/shop.env" ] && ! grep -q 'could not be updated' "$folder/start.txt" || fail "the program cannot be built, see $folder/last-start.txt"
at="http://localhost:$(sed -n 's/^PSE_SHOP_PORT=//p' "$folder/shop.env")"
ask 200 GET /v1/session/options; says '"needs_setup":true'; says '"sandbox":false'
ask 204 POST /v1/setup "{\"shop_name\":\"Drill noodles\",\"category\":\"noodles\",\"owner_name\":\"Noi\",\"login\":\"noi\",\"password\":\"$password\",\"promptpay_id\":\"0812345678\"}"
ask 409 POST /v1/setup "{\"shop_name\":\"Second\",\"category\":\"noodles\",\"owner_name\":\"X\",\"login\":\"second\",\"password\":\"$password\"}"
ask 201 POST /v1/shop/sales "$(printf "$sale" CASH)"
ask 201 POST /v1/shop/sales "$(printf "$sale" PROMPTPAY)"; says 0066812345678
ask 409 POST /v1/shop/sales "$(printf "$sale" CARD)"; says cards_off
echo "A shop was opened, and it sold for cash and by transfer"

kit backup >/dev/null || fail "no backup"
backup=$(ls "$folder/backups" | grep -- '-by-hand\.dump$' | tail -1)
ask 201 POST /v1/shop/sales "$(printf "$sale" CASH)"
ask 200 GET /v1/shop/sales; says '"number":3'
kit restore "$backup" >/dev/null || fail "no restore"
ask 200 GET /v1/shop/sales; says '"number":2'; ! grep -q '"number":3' "$folder/answer" || fail "the restored shop knows a sale from after the backup"
ls "$folder/backups" | grep -q -- '-before-restore\.dump$' || fail "what was there before the restore is gone"
# A damaged file must change nothing, also when only its end is missing and the list of what is in it still reads well.
for bytes in 3000 "$(($(wc -c < "$folder/backups/$backup") - 200))"; do
  head -c "$bytes" "$folder/backups/$backup" > "$folder/backups/damaged.dump"
  ! kit restore damaged.dump >/dev/null 2>&1 || fail "a damaged file of $bytes bytes was restored"
  ask 200 GET /v1/shop/sales; says '"number":2'
done
echo "A backup brought back the shop, and a damaged one changed nothing"

# A backup that did not work says so and leaves nothing that looks like one.
files() { ls -A "$folder/backups" | wc -l; }
before=$(files)
! all exec -T -e PGHOST=nowhere backup sh /backup.sh now by-hand >/dev/null 2>&1 || fail "a backup without a database claims to have worked"
! all exec -T backup sh -c 'mkdir -p /tmp/bin && printf "#!/bin/sh\n/usr/local/bin/pg_dump \"\$@\"\nfor last; do :; done\ntruncate -s -200 \"\$last\"\n" > /tmp/bin/pg_dump && chmod +x /tmp/bin/pg_dump && PATH=/tmp/bin:$PATH sh /backup.sh now by-hand' >/dev/null 2>&1 || fail "a file that was cut off counts as a backup"
[ "$(files)" = "$before" ] || fail "an unfinished backup was left behind"
# Two at once do not write into each other's file.
all exec -T backup sh -c 'sh /backup.sh now one >/dev/null & sh /backup.sh now two >/dev/null & wait' || fail "two backups at once"
[ "$(ls "$folder/backups" | grep -c -- '-one\.dump$\|-two\.dump$')" = 2 ] || fail "two backups at once left one"
all exec -T backup sh -c 'for d in $(seq 1 120); do : > "/backups/shop-$(date -d "@$(($(date +%s) - d * 86400))" +%Y-%m-%d)_08-00-00-daily.dump"; done; sh /backup.sh thin; ls /backups | grep -c -- "-daily\.dump$"' > "$folder/answer" || fail "old backups cannot be deleted"
[ "$(cat "$folder/answer")" = 22 ] || fail "two weeks of days and eight weeks are 22 daily files"
rm -f "$folder"/backups/*_08-00-00-daily.dump
echo "A backup that failed left nothing behind, and old ones make room"

new=$(kit password noi | sed -n 's/^  รหัสผ่านใหม่: //p')
ask 401 GET /v1/shop # A new password ends every open session.
ask 401 POST /v1/session/shop "{\"login\":\"noi\",\"password\":\"$password\"}"
ask 204 POST /v1/session/shop "{\"login\":\"noi\",\"password\":\"$new\"}"
kit stop >/dev/null
kit start >/dev/null || fail "it does not open again"
ls "$folder/backups" | grep -q -- '-before-start\.dump$' || fail "no backup before the start"
ask 200 GET /v1/shop/sales; says '"number":2'
echo "A new password works, and after closing and opening everything is there"

# A new computer: no data, other secrets, and only the file. This one is on the internet, where strangers knock too.
clean; rm "$folder/shop.env"
kit online shop.localhost > "$folder/online.txt" || fail "it does not start on the internet"
grep -q 'https://shop.localhost/#code=' "$folder/online.txt" || fail "no link for the first shop"
at=https://shop.localhost:18443; : > "$jar"
ask 403 POST /v1/setup "{\"shop_name\":\"Stranger\",\"category\":\"other\",\"owner_name\":\"X\",\"login\":\"stranger\",\"password\":\"$password\"}"; says wrong_code
kit restore "$backup" >/dev/null || fail "the backup does not work on a new computer"
ask 204 POST /v1/session/shop "{\"login\":\"noi\",\"password\":\"$password\"}"
grep -q "TRUE.*pse-shop" "$jar" || fail "the cookie would travel without TLS"
ask 200 GET /v1/shop/sales; says '"number":2'
[ "$(curl -sS -o /dev/null -w '%{http_code}' -H 'Host: shop.localhost' http://127.0.0.1:18480/)" = 308 ] || fail "plain http is not sent on to https"
echo "The backup opens the shop on a new computer, over https"
echo "The shop drill passed"
