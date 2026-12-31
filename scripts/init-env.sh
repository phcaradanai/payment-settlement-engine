#!/bin/sh
# Creates .env from .env.example with random secrets. Leaves an existing .env alone.
set -e
[ -f .env ] && exit 0
umask 077
while IFS= read -r line || [ -n "$line" ]; do
  case "$line" in
    '#'*) ;;
    *generate) line="${line%generate}$(od -An -N24 -tx1 /dev/urandom | tr -d ' \n')" ;;
  esac
  printf '%s\n' "$line"
done < .env.example > .env.new
mv .env.new .env
echo "Created .env with random sandbox secrets"
