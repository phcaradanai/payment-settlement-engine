#!/bin/sh
# The shop on a Mac, on Linux and on a server. People double-click open-shop.command, which runs this file without arguments.
#   shop.sh start | stop | backup | restore FILE | password NAME | online DOMAIN
set -eu
cd "$(dirname "$0")/../.."
files="${PSE_SHOP_FILES:-$(pwd -W 2>/dev/null || pwd)/shop-files}" # -W is for the shell that comes with Git for Windows.
export PSE_SHOP_FILES="$files"
secrets="$files/shop.env"; log="$files/last-start.txt"
project="${COMPOSE_PROJECT_NAME:-pse-shop}"

both() { printf '  %s\n  %s\n\n' "$1" "$2"; }
stop_here() { both "$1" "$2" >&2; exit 1; }
setting() { sed -n "s/^$1=//p" "$secrets" 2>/dev/null; }
secret() { od -An -N24 -tx1 /dev/urandom | tr -d ' \n'; }
compose() {
  if [ -n "$(setting PSE_SHOP_DOMAIN)" ]; then docker compose --env-file "$secrets" -f deploy/shop/compose.yml -f deploy/shop/online.yml "$@"
  else docker compose --env-file "$secrets" -f deploy/shop/compose.yml "$@"; fi
}
address() { if [ -n "$(setting PSE_SHOP_DOMAIN)" ]; then echo "https://$(setting PSE_SHOP_DOMAIN)"; else echo "http://localhost:$(setting PSE_SHOP_PORT)"; fi; }
has_data() { docker volume inspect "${project}_data" >/dev/null 2>&1; }
show() { if command -v open >/dev/null 2>&1; then open "$1"; elif command -v xdg-open >/dev/null 2>&1; then xdg-open "$1" >/dev/null 2>&1 || true; fi; }

need_docker() {
  command -v docker >/dev/null 2>&1 || stop_here 'ยังไม่มีโปรแกรม Docker ในเครื่องนี้ ติดตั้งก่อน แล้วเปิดไฟล์นี้อีกครั้ง https://docs.docker.com/get-started/get-docker/' 'Docker is not on this computer yet. Install it, then open this file again.'
  docker version >/dev/null 2>&1 && return # Fails when only the client is there.
  [ "$(uname)" = Darwin ] && { both 'กำลังเปิด Docker Desktop รอสักครู่' 'Starting Docker Desktop. This takes a moment.'; open -a Docker || true; for i in $(seq 1 90); do sleep 2; docker version >/dev/null 2>&1 && return; done; }
  stop_here 'Docker ยังไม่ทำงาน เปิดก่อนแล้วลองใหม่' 'Docker is not running. Start it, then try again.'
}
make_secrets() {
  [ -f "$secrets" ] && return
  # New passwords would not open the old data. Better to stop than to leave somebody in front of an empty shop.
  has_data && stop_here "ในเครื่องมีข้อมูลร้านอยู่แล้ว แต่ไม่พบไฟล์ $secrets ให้นำไฟล์เดิมกลับมาไว้ที่เดิมก่อน" "This computer has the data of a shop, but the file $secrets is missing. Put it back first."
  port=8090; while docker ps --format '{{.Ports}}' | grep -q ":$port->"; do port=$((port + 1)); done
  (umask 077; mkdir -p "$files/backups"; {
    echo "PSE_SHOP_PORT=$port"
    for n in DB_ADMIN_PASSWORD DB_OWNER_PASSWORD DB_APP_PASSWORD NOTIFICATION_SECRET SETUP_CODE; do echo "PSE_SHOP_$n=$(secret)"; done
  } > "$secrets")
}
need_shop() { need_docker; [ -f "$secrets" ] || stop_here 'ยังไม่ได้เปิดร้านในเครื่องนี้' 'There is no shop on this computer yet.'; }

start() {
  need_docker; make_secrets
  if has_data; then
    both 'กำลังสำรองข้อมูลก่อนเปิดร้าน' 'Saving a backup before the shop opens.'
    compose run --rm -T backup now before-start > "$log" 2>&1 || stop_here "สำรองข้อมูลไม่สำเร็จ จึงยังไม่เปิดร้าน ดูรายละเอียดใน $log" "The backup did not work, so nothing was changed. See $log"
  else both 'กำลังติดตั้งครั้งแรก ใช้เวลาประมาณ 5 ถึง 15 นาที ต้องต่ออินเทอร์เน็ต' 'Installing for the first time. This takes about 5 to 15 minutes and needs the internet.'; fi
  if ! compose --profile tools build >> "$log" 2>&1; then
    docker image inspect pse-shop-api pse-shop-worker pse-shop-tools >/dev/null 2>&1 || stop_here "ติดตั้งไม่สำเร็จ ดูว่าต่ออินเทอร์เน็ตอยู่ แล้วลองใหม่ รายละเอียดอยู่ใน $log" "The installation did not work. Check the internet connection and try again. Details are in $log"
    # A shop has to open on a morning without internet too.
    both 'อัปเดตโปรแกรมไม่ได้ จึงเปิดด้วยรุ่นที่มีอยู่' 'The program could not be updated, so the shop opens with the version that is here.'
  fi
  compose up -d --no-build --wait --wait-timeout 180 >> "$log" 2>&1 || stop_here "เปิดร้านไม่สำเร็จ รายละเอียดอยู่ใน $log" "The shop did not open. Details are in $log"
  both "ร้านเปิดแล้วที่ $(address)" "The shop is open at $(address)"
}
close() { need_shop; compose down >/dev/null 2>&1; both 'ปิดร้านแล้ว ข้อมูลยังอยู่ครบ' 'The shop is closed. All data is still there.'; }
save() {
  need_shop
  name=$(compose exec -T backup sh /backup.sh now by-hand 2>/dev/null) || stop_here 'สำรองข้อมูลไม่สำเร็จ ร้านต้องเปิดอยู่' 'The backup did not work. The shop has to be open.'
  [ -n "$name" ] || stop_here 'ยังไม่มีข้อมูลให้สำรอง' 'There is nothing to save yet.'
  both "สำรองข้อมูลแล้ว: $files/backups/$name" 'Saved. Copy this file to another place now and then. It holds everything about the shop, so keep it private.'
}
restore() {
  need_shop
  name=$(basename "$1"); [ -f "$files/backups/$name" ] || stop_here "ไม่พบไฟล์นี้ใน $files/backups" "This file is not in $files/backups"
  both 'กำลังกู้ข้อมูล ใช้เวลาประมาณหนึ่งนาที' 'Restoring. This takes about a minute.'
  compose stop api worker backup >/dev/null 2>&1
  worked=0; compose run --rm -T backup restore "$name" >/dev/null 2> "$log" || worked=$?
  compose up -d --no-build --wait --wait-timeout 180 >/dev/null 2>&1
  [ $worked != 3 ] || stop_here 'สำรองข้อมูลปัจจุบันไม่สำเร็จ จึงยังไม่ได้กู้ข้อมูล' 'The present data could not be saved first, so nothing was changed.'
  [ $worked = 0 ] || stop_here 'กู้ข้อมูลไม่สำเร็จ ข้อมูลเดิมยังอยู่เหมือนเดิม' 'The file could not be restored. The shop is as it was before.'
  both 'กู้ข้อมูลแล้ว ข้อมูลก่อนหน้านี้เก็บไว้ในไฟล์ที่ลงท้ายว่า before-restore' 'Restored. What was there before is kept in the file that ends in before-restore.'
}
password() {
  need_shop
  said=$(compose run --rm --no-deps -T tools shop-password --login "$1" 2>/dev/null) || stop_here 'ไม่พบชื่อนี้ หรือร้านยังไม่ได้เปิด' 'Nobody signs in with this name, or the shop is not open.'
  both "รหัสผ่านใหม่: ${said#New password: }" 'This is the new password. Change it under Settings, People after signing in.'
}
online() {
  echo "$1" | grep -Eq '^[a-z0-9-]+(\.[a-z0-9-]+)+$' || stop_here 'ใส่ชื่อโดเมน เช่น shop.example.com' 'Give a domain name such as shop.example.com, in small letters.'
  need_docker; make_secrets
  [ -n "$(setting PSE_SHOP_SETUP_CODE)" ] || echo "PSE_SHOP_SETUP_CODE=$(secret)" >> "$secrets"
  [ "$(setting PSE_SHOP_DOMAIN)" = "$1" ] || { grep -v '^PSE_SHOP_DOMAIN=' "$secrets" > "$secrets.new" || true; echo "PSE_SHOP_DOMAIN=$1" >> "$secrets.new"; chmod 600 "$secrets.new"; mv "$secrets.new" "$secrets"; }
  start
  both 'ถ้ายังไม่มีร้าน ให้เปิดร้านแรกด้วยลิงก์นี้ อย่าส่งต่อให้คนอื่น' 'If there is no shop yet, open the first one with this link. Do not pass it on.'
  printf '  %s/#code=%s\n\n' "$(address)" "$(setting PSE_SHOP_SETUP_CODE)"
}
menu() {
  start; show "$(address)"
  while :; do
    printf '  %s\n' '1  เปิดหน้าร้านในเบราว์เซอร์  /  Show the shop in the browser' '2  สำรองข้อมูลตอนนี้  /  Save a backup now' '3  กู้ข้อมูลจากไฟล์สำรอง  /  Restore a backup' '4  ลืมรหัสผ่าน ตั้งรหัสใหม่  /  Set a new password' '5  ปิดร้าน  /  Close the shop' 'Enter  ปิดหน้าต่างนี้ ร้านจะยังเปิดอยู่  /  Close this window, the shop stays open'
    printf '  > '; read -r choice || exit 0; echo
    # In a shell of its own, so that a step that stops does not end the menu.
    case "$choice" in
      1) show "$(address)" ;;
      2) (save) || true ;;
      3) ls -1r "$files/backups" | grep '^shop-.*\.dump$' | head -20 | nl; both 'พิมพ์เลขของไฟล์ที่ต้องการ ข้อมูลตอนนี้จะถูกแทนที่ (และเก็บสำรองไว้ก่อน)' 'Type the number of the file. It replaces what is there now, which is saved first.'
         printf '  > '; read -r n; case "$n" in ''|*[!0-9]*) ;; *) file=$(ls -1r "$files/backups" | grep '^shop-.*\.dump$' | head -20 | sed -n "${n}p"); [ -z "$file" ] || (restore "$file") || true ;; esac ;;
      4) printf '  ชื่อที่ใช้เข้าระบบ / Sign-in name: '; read -r login; [ -z "$login" ] || (password "$login") || true ;;
      5) close; exit 0 ;;
      '') exit 0 ;;
    esac
  done
}
case "${1:-menu}" in
  menu) menu ;; start) start ;; stop) close ;; backup) save ;;
  restore) restore "${2:?which file}" ;; password) password "${2:?which sign-in name}" ;; online) online "${2:?which domain name}" ;;
  *) echo "shop.sh start | stop | backup | restore FILE | password NAME | online DOMAIN"; exit 2 ;;
esac
