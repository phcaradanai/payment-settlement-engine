#!/bin/sh
# Runs once, when the shop has no data yet.
set -e
psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -v owner="$PSE_DB_OWNER_PASSWORD" <<'SQL'
create role pse_owner login createrole password :'owner';
create database pse owner pse_owner;
revoke connect on database pse from public;
SQL
