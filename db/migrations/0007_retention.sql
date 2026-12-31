-- Finished operational rows can now expire. Journals, payments, attempts, statements, cases and the audit trail never do,
-- and pse_app still cannot delete any of them.
grant delete on ops.outbox, ops.inbox, ops.notification_delivery, pay.webhook_event to pse_app;

-- BRIN: these tables grow in time order, so a few bytes per 128 pages are enough to find the old end, and inserts stay as cheap as before.
create index outbox_age on ops.outbox using brin (created_at);
create index inbox_age on ops.inbox using brin (received_at);
create index webhook_age on pay.webhook_event using brin (received_at);
