#!/bin/sh
# Runs once, when the data volume is empty.
set -e
psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -v owner="$PSE_DB_OWNER_PASSWORD" -v provider="$PSE_DB_PROVIDER_PASSWORD" <<'SQL'
create role pse_owner login createrole password :'owner';
create role pse_provider login password :'provider';
create database pse owner pse_owner;
create database provider owner pse_provider;
revoke connect on database pse from public;
revoke connect on database provider from public;
-- Lets the load test see lock waits of all sessions.
grant pg_read_all_stats to pse_owner;
SQL
