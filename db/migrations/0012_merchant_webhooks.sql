-- ADR 0010. A merchant can change the signing secret without losing a notification: for a while everything is signed with both.
alter table pay.merchant add column webhook_previous_until timestamptz;
create index delivery_merchant on ops.notification_delivery (merchant_id, created_at desc);
create index delivery_due on ops.notification_delivery (merchant_id, next_try_at) where status = 'PENDING';
-- So that a new copy of the API can tell whether the migrations it needs have been applied, and gets no traffic before.
grant select on public.schema_migration to pse_app;
