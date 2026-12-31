-- ADR 0007. A correction can book the money of one provider operation as received. No operation can be received that way twice.
alter table ops.adjustment
    add column settled_attempt_id uuid references pay.attempt (id),
    add constraint only_posted_settles check (settled_attempt_id is null or status = 'POSTED');
create unique index adjustment_settles_once on ops.adjustment (settled_attempt_id) where settled_attempt_id is not null;

-- A finished request expires by the time it finished, not by the time it started.
drop index pay.idempotency_age;
create index idempotency_age on pay.idempotency (completed_at) where status = 'COMPLETED';

-- "After creation, a batch keeps its items" was only true for changes and deletes. Rows could still be added,
-- and released while their payout was under way or done.
create function settle.guard_new_items() returns trigger language plpgsql as $$
begin
    if exists (select 1 from (select distinct batch_id from added) n join settle.batch b on b.id = n.batch_id
                where b.status <> 'OPEN' or not ((b.item_count, b.amount_minor) =
                      (select count(*)::int, coalesce(sum(t.net_minor), 0)::bigint from settle.item t where t.batch_id = b.id))) then
        raise exception 'the items of a settlement batch are added once and must add up to it' using errcode = 'restrict_violation';
    end if;
    return null;
end $$;
create trigger item_added after insert on settle.item referencing new table as added for each statement execute function settle.guard_new_items();

-- Judged at commit, because the items are released before the batch gets its final state.
create function settle.guard_release() returns trigger language plpgsql as $$
begin
    if not exists (select 1 from settle.batch b where b.id = new.batch_id and b.status in ('CANCELLED', 'FAILED')) then
        raise exception 'items are released only when their batch is cancelled or has failed' using errcode = 'restrict_violation';
    end if;
    return null;
end $$;
create constraint trigger item_released after update on settle.item deferrable initially deferred
    for each row when (old.released_at is null and new.released_at is not null) execute function settle.guard_release();

-- The checks of 0004 and seven more.
create or replace function ops.verify_invariants()
returns table (check_name text, violations bigint, sample text)
language sql stable as $$
with
j as (select j.id, j.business_event_id, j.purpose, j.posting_count, j.total_minor, j.payment_intent_id, j.refund_id,
             j.settlement_batch_id, count(p.id) as lines,
             coalesce(sum(p.amount_minor) filter (where p.side = 'D'), 0) as debit,
             coalesce(sum(p.amount_minor) filter (where p.side = 'C'), 0) as credit
        from ledger.journal j left join ledger.posting p on p.journal_id = j.id group by j.id),
sums as (select a.id, a.code, a.type, a.normal_side, a.allow_negative, a.merchant_id,
                coalesce(sum(p.amount_minor) filter (where p.side = 'D'), 0) as debit,
                coalesce(sum(p.amount_minor) filter (where p.side = 'C'), 0) as credit
           from ledger.account a left join ledger.posting p on p.account_id = a.id group by a.id),
signed as (select *, case normal_side when 'D' then debit - credit else credit - debit end as balance from sums),
-- What the business tables say each control account must hold.
cap as (select merchant_id, sum(captured_minor) as captured, sum(fee_minor) as fee
          from pay.payment_intent where status = 'CAPTURED' group by merchant_id),
ref as (select merchant_id, sum(amount_minor) as refunded, sum(fee_reversal_minor) as fee_back
          from pay.refund where status = 'SUCCEEDED' group by merchant_id),
paid as (select merchant_id, sum(amount_minor) as paid from settle.batch where status = 'PAID' group by merchant_id),
-- From the approved corrections and not from the ledger, so a correction journal that nobody approved does not explain itself.
adj as (select x.account_id, sum(case when x.side = a.normal_side then x.amount_minor else -x.amount_minor end) as amount
          from ops.adjustment o cross join lateral jsonb_to_recordset(o.postings) as x(account_id uuid, side text, amount_minor bigint)
          join ledger.account a on a.id = x.account_id where o.status = 'POSTED' group by x.account_id),
received as (select coalesce(sum(case kind when 'CAPTURE' then gross_minor else -gross_minor end), 0) as amount
               from recon.statement_line where status = 'MATCHED'),
expected as (
    select s.code, s.balance as actual, coalesce(adj.amount, 0) + case s.type
        when 'MERCHANT_PAYABLE' then coalesce(cap.captured - cap.fee, 0) - coalesce(ref.refunded - ref.fee_back, 0) - coalesce(paid.paid, 0)
        when 'FEE_REVENUE' then (select coalesce(sum(fee), 0) from cap) - (select coalesce(sum(fee_back), 0) from ref)
        when 'PROVIDER_CLEARING' then (select coalesce(sum(captured), 0) from cap) - (select coalesce(sum(refunded), 0) from ref) - (select amount from received)
        when 'BANK_CLEARING' then (select amount from received) - (select coalesce(sum(paid), 0) from paid)
        end as expected
      from signed s left join cap on cap.merchant_id = s.merchant_id left join ref on ref.merchant_id = s.merchant_id
           left join paid on paid.merchant_id = s.merchant_id left join adj on adj.account_id = s.id),
v as (
    select 'journal_balanced' as c, business_event_id as s from j
     where debit <> credit or debit <> total_minor or lines <> posting_count or lines < 2
    union all select 'projection_equals_postings', s.code from sums s join ledger.account_balance b on b.account_id = s.id
     where b.debit_minor <> s.debit or b.credit_minor <> s.credit
    union all select 'projection_exists', a.code from ledger.account a left join ledger.account_balance b on b.account_id = a.id where b.account_id is null
    union all select 'no_unintended_negative_balance', code from signed where balance < 0 and not allow_negative
    union all select 'control_account_matches_business', code || ': expected ' || expected || ', actual ' || actual from expected where expected <> actual
    union all select 'capture_posted_once', i.id::text from pay.payment_intent i
     left join (select payment_intent_id, count(*) n, sum(total_minor) t from j where purpose = 'CAPTURE' group by 1) c on c.payment_intent_id = i.id
     where (i.status = 'CAPTURED' and (coalesce(c.n, 0) <> 1 or c.t <> i.captured_minor)) or (i.status <> 'CAPTURED' and coalesce(c.n, 0) > 0)
    union all select 'refund_posted_once', r.id::text from pay.refund r
     left join (select refund_id, count(*) n, sum(total_minor) t from j where purpose = 'REFUND' group by 1) c on c.refund_id = r.id
     where (r.status = 'SUCCEEDED' and (coalesce(c.n, 0) <> 1 or c.t <> r.amount_minor)) or (r.status <> 'SUCCEEDED' and coalesce(c.n, 0) > 0)
    union all select 'payout_posted_once', b.id::text from settle.batch b
     left join (select settlement_batch_id, count(*) n, sum(total_minor) t from j where purpose = 'PAYOUT' group by 1) c on c.settlement_batch_id = b.id
     where (b.status = 'PAID' and (coalesce(c.n, 0) <> 1 or c.t <> b.amount_minor)) or (b.status <> 'PAID' and coalesce(c.n, 0) > 0)
    union all select 'captured_within_authorized', id::text from pay.payment_intent where captured_minor > authorized_minor or authorized_minor > amount_minor
    union all select 'refund_totals_agree', i.id::text from pay.payment_intent i
     left join (select intent_id, coalesce(sum(amount_minor) filter (where status = 'SUCCEEDED'), 0) ok,
                       coalesce(sum(amount_minor) filter (where status = 'PENDING'), 0) pend,
                       coalesce(sum(fee_reversal_minor) filter (where status = 'SUCCEEDED'), 0) fee from pay.refund group by 1) r on r.intent_id = i.id
     where i.refunded_minor <> coalesce(r.ok, 0) or i.refund_pending_minor <> coalesce(r.pend, 0) or i.fee_reversed_minor <> coalesce(r.fee, 0)
        or i.refunded_minor + i.refund_pending_minor > i.captured_minor
    union all select 'fee_reversal_exact', id::text from pay.payment_intent where captured_minor > 0
        and fee_reversed_minor <> div(fee_minor::numeric * refunded_minor, captured_minor)
    union all select 'success_has_provider_proof', a.external_id from pay.attempt a where a.status = 'SUCCEEDED' and (a.provider_ref is null or a.provider_processed_at is null)
    union all select 'captured_has_successful_attempt', i.id::text from pay.payment_intent i where i.status = 'CAPTURED'
        and not exists (select 1 from pay.attempt a where a.intent_id = i.id and a.operation = 'CAPTURE' and a.status = 'SUCCEEDED' and a.amount_minor = i.captured_minor)
    union all select 'pending_has_open_attempt', i.id::text from pay.payment_intent i where i.status in ('AUTH_PENDING', 'CAPTURE_PENDING', 'VOID_PENDING')
        and not exists (select 1 from pay.attempt a where a.intent_id = i.id and a.status in ('PENDING', 'UNKNOWN') and a.operation <> 'REFUND')
    union all select 'pending_has_open_attempt', r.id::text from pay.refund r where r.status = 'PENDING'
        and not exists (select 1 from pay.attempt a where a.refund_id = r.id and a.status in ('PENDING', 'UNKNOWN'))
    union all select 'pending_has_open_attempt', b.id::text from settle.batch b where b.status in ('PROCESSING', 'UNKNOWN')
        and not exists (select 1 from pay.attempt a where a.batch_id = b.id and a.status in ('PENDING', 'UNKNOWN'))
    union all select 'refund_has_successful_attempt', r.id::text from pay.refund r where r.status = 'SUCCEEDED'
        and not exists (select 1 from pay.attempt a where a.refund_id = r.id and a.status = 'SUCCEEDED' and a.amount_minor = r.amount_minor)
    union all select 'payout_has_successful_attempt', b.id::text from settle.batch b where b.status = 'PAID'
        and not exists (select 1 from pay.attempt a where a.batch_id = b.id and a.status = 'SUCCEEDED' and a.amount_minor = b.amount_minor)
    union all select 'fee_matches_rate', id::text from pay.payment_intent where fee_minor <> div(captured_minor::numeric * fee_bps, 10000)
    -- Money that arrived is booked once: by one matched statement line, or by one correction, and only for a confirmed operation.
    union all select 'received_from_one_source', a.external_id from pay.attempt a join pay.payment_intent i on i.id = a.intent_id left join pay.refund r on r.id = a.refund_id
     left join (select attempt_id, count(*) n from recon.statement_line where status = 'MATCHED' group by 1) l on l.attempt_id = a.id
     left join (select settled_attempt_id, count(*) n from ops.adjustment where status = 'POSTED' group by 1) o on o.settled_attempt_id = a.id
     where a.operation in ('CAPTURE', 'REFUND') and coalesce(l.n, 0) + coalesce(o.n, 0) <>
        case when a.status = 'SUCCEEDED' and case a.operation when 'CAPTURE' then i.provider_settled_at else r.provider_settled_at end is not null then 1 else 0 end
    union all select 'payment_in_one_active_batch', intent_id::text from settle.item where released_at is null group by intent_id having count(*) > 1
    union all select 'payment_paid_out_once', t.intent_id::text from settle.item t join settle.batch b on b.id = t.batch_id
     where b.status = 'PAID' group by t.intent_id having count(*) > 1 or count(t.released_at) > 0
    union all select 'closed_batch_holds_nothing', t.intent_id::text from settle.item t join settle.batch b on b.id = t.batch_id
     where b.status in ('CANCELLED', 'FAILED') and t.released_at is null
    union all select 'batch_equals_items', b.id::text from settle.batch b left join settle.item t on t.batch_id = b.id group by b.id
     having b.amount_minor <> coalesce(sum(t.net_minor), 0) or b.item_count <> count(t.intent_id)
    union all select 'settled_item_unchanged', t.intent_id::text from settle.item t join pay.payment_intent i on i.id = t.intent_id
     where t.released_at is null and (i.captured_minor <> t.captured_minor or i.refunded_minor <> t.refunded_minor
        or i.fee_minor - i.fee_reversed_minor <> t.fee_minor or i.refund_pending_minor > 0 or i.provider_settled_at is null)
    union all select 'no_cross_tenant_rows', a.external_id from pay.attempt a join pay.payment_intent i on i.id = a.intent_id where a.merchant_id <> i.merchant_id
    union all select 'approver_is_not_creator', id::text from settle.batch where approved_by = created_by
    union all select 'adjustment_is_approved', j.id::text from ledger.journal j left join ops.adjustment o on o.journal_id = j.id and o.id = j.adjustment_id and o.status = 'POSTED'
     where j.purpose = 'ADJUSTMENT' and (o.id is null or o.decided_by = o.created_by)
),
names(n) as (values ('journal_balanced'), ('projection_equals_postings'), ('projection_exists'), ('no_unintended_negative_balance'),
    ('control_account_matches_business'), ('capture_posted_once'), ('refund_posted_once'), ('payout_posted_once'),
    ('captured_within_authorized'), ('refund_totals_agree'), ('fee_reversal_exact'), ('success_has_provider_proof'),
    ('captured_has_successful_attempt'), ('pending_has_open_attempt'), ('payment_in_one_active_batch'), ('batch_equals_items'),
    ('settled_item_unchanged'), ('no_cross_tenant_rows'), ('approver_is_not_creator'),
    ('refund_has_successful_attempt'), ('payout_has_successful_attempt'), ('fee_matches_rate'), ('received_from_one_source'),
    ('payment_paid_out_once'), ('closed_batch_holds_nothing'), ('adjustment_is_approved'))
select n, count(v.c), min(v.s) from names left join v on v.c = n group by n order by n
$$;
