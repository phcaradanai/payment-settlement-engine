-- pse_app is the only role the running services use. It owns nothing.
grant usage on schema ledger, pay, ops, settle, recon to pse_app;

grant select on all tables in schema ledger to pse_app;
grant insert (id, code, type, normal_side, currency, merchant_id, allow_negative) on ledger.account to pse_app;
grant execute on function ledger.post_journal(text, text, text, jsonb, uuid, uuid, uuid, uuid, uuid) to pse_app;
-- Opening an account creates its zero balance; run that trigger as the owner.
alter function ledger.open_balance() security definer set search_path = pg_catalog, pg_temp;

grant select, insert, update on all tables in schema pay to pse_app;
grant delete on pay.idempotency to pse_app;                       -- retention only
grant select, insert, update on ops.outbox, ops.notification_delivery, ops.adjustment to pse_app;
grant select, insert on ops.inbox, ops.audit to pse_app;
grant select, insert, update on settle.batch, settle.item to pse_app;
grant select, insert, update on recon.run, recon.statement_line, recon.reconciliation_case to pse_app;
grant select, insert on recon.statement_import to pse_app;
grant execute on function ops.verify_invariants() to pse_app;
