#!/bin/sh
set -eu
mkdir -p /archive/wal /archive/base
chown postgres:postgres /archive /archive/wal /archive/base
psql -q -v ON_ERROR_STOP=1 -d postgres <<'SQL'
\getenv password BACKUP_PASSWORD
\getenv sync SYNC
select 'create role pse_backup login replication' where not exists (select 1 from pg_roles where rolname = 'pse_backup') \gexec
alter role pse_backup password :'password';
select 1 as made from pg_create_physical_replication_slot('pse_backup', true) where not exists (select 1 from pg_replication_slots where slot_name = 'pse_backup');
alter system set synchronous_standby_names = :'sync';
select pg_reload_conf();
SQL
