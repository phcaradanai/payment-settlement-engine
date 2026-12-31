-- One function that re-checks every financial invariant from raw rows.
-- Used by the CLI, by every test suite, after load tests and after a restore.
create function ops.verify_invariants()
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
adj as (select p.account_id, sum(case when p.side = a.normal_side then p.amount_minor else -p.amount_minor end) as amount
          from ledger.posting p join ledger.journal jj on jj.id = p.journal_id and jj.purpose = 'ADJUSTMENT'
          join ledger.account a on a.id = p.account_id group by p.account_id),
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
    union all select 'payment_in_one_active_batch', intent_id::text from settle.item where released_at is null group by intent_id having count(*) > 1
    union all select 'batch_equals_items', b.id::text from settle.batch b left join settle.item t on t.batch_id = b.id group by b.id
     having b.amount_minor <> coalesce(sum(t.net_minor), 0) or b.item_count <> count(t.intent_id)
    union all select 'settled_item_unchanged', t.intent_id::text from settle.item t join pay.payment_intent i on i.id = t.intent_id
     where t.released_at is null and (i.captured_minor <> t.captured_minor or i.refunded_minor <> t.refunded_minor
        or i.fee_minor - i.fee_reversed_minor <> t.fee_minor or i.refund_pending_minor > 0 or i.provider_settled_at is null)
    union all select 'no_cross_tenant_rows', a.external_id from pay.attempt a join pay.payment_intent i on i.id = a.intent_id where a.merchant_id <> i.merchant_id
    union all select 'approver_is_not_creator', id::text from settle.batch where approved_by = created_by
),
names(n) as (values ('journal_balanced'), ('projection_equals_postings'), ('projection_exists'), ('no_unintended_negative_balance'),
    ('control_account_matches_business'), ('capture_posted_once'), ('refund_posted_once'), ('payout_posted_once'),
    ('captured_within_authorized'), ('refund_totals_agree'), ('fee_reversal_exact'), ('success_has_provider_proof'),
    ('captured_has_successful_attempt'), ('pending_has_open_attempt'), ('payment_in_one_active_batch'), ('batch_equals_items'),
    ('settled_item_unchanged'), ('no_cross_tenant_rows'), ('approver_is_not_creator'))
select n, count(v.c), min(v.s) from names left join v on v.c = n group by n order by n
$$;
