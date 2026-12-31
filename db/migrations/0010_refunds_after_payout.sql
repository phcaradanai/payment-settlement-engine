-- ADR 0008. A payment can be refunded after its money was paid out. The merchant then owes us their share, and the next payout is smaller.
alter table ledger.account drop constraint account_type_side, drop constraint account_owner, drop constraint account_negative_policy;
alter table ledger.account disable trigger account_guard;
update ledger.account set allow_negative = true where type in ('BANK_CLEARING', 'FEE_REVENUE');
alter table ledger.account enable trigger account_guard;
update ledger.balance_slot b set allow_negative = true from ledger.account a where a.id = b.account_id and a.type = 'BANK_CLEARING';
alter table ledger.account
    add constraint account_type_side check (
        (type in ('PROVIDER_CLEARING', 'BANK_CLEARING', 'MERCHANT_RECEIVABLE') and normal_side = 'D') or
        (type in ('MERCHANT_PAYABLE', 'FEE_REVENUE', 'PLATFORM_FUNDS') and normal_side = 'C')),
    add constraint account_owner check ((type in ('MERCHANT_PAYABLE', 'MERCHANT_RECEIVABLE')) = (merchant_id is not null)),
    -- The provider takes a refund out of the bank account whether or not we already paid the merchant, and a refund gives back a fee
    -- that may be spent. The ledger records what happened. What must not happen is stopped before it does: see guard_batch below.
    add constraint account_negative_policy check (allow_negative = (type in ('PROVIDER_CLEARING', 'BANK_CLEARING', 'FEE_REVENUE')));
drop index ledger.account_merchant_payable;
create unique index account_merchant on ledger.account (merchant_id, type, currency) where merchant_id is not null;

-- Our own money in the pool: what we put in to bridge late refunds, less what merchants never paid back. Only corrections move it.
insert into ledger.account (id, code, type, normal_side, currency, allow_negative) values
    ('00000000-0000-0000-0000-000000000004', 'platform_funds:THB', 'PLATFORM_FUNDS', 'C', 'THB', false);
insert into ledger.account (id, code, type, normal_side, currency, merchant_id, allow_negative)
select gen_random_uuid(), 'merchant_receivable:' || id || ':THB', 'MERCHANT_RECEIVABLE', 'D', 'THB', id, false from pay.merchant;

-- How far a merchant may go into debt with us beyond what we still owe them.
alter table pay.merchant add column receivable_limit_minor bigint not null default 0 check (receivable_limit_minor between 0 and 1000000000000);
alter table pay.refund add column after_payout boolean not null default false;
create index refund_pending on pay.refund (merchant_id) where status = 'PENDING';

-- amount_minor stays what it always was: the money that leaves the bank.
alter table settle.batch add column recovered_minor bigint not null default 0 check (recovered_minor >= 0);
alter table settle.batch add column gross_minor bigint generated always as (amount_minor + recovered_minor) stored;
create index batch_unfinished on settle.batch (merchant_id) where status in ('OPEN', 'LOCKED', 'PROCESSING', 'UNKNOWN');

create or replace function settle.guard_batch() returns trigger language plpgsql as $$
begin
    if (new.id, new.merchant_id, new.currency, new.cutoff, new.item_count, new.amount_minor, new.recovered_minor, new.payout_ref, new.created_by)
       is distinct from (old.id, old.merchant_id, old.currency, old.cutoff, old.item_count, old.amount_minor, old.recovered_minor, old.payout_ref, old.created_by) then
        raise exception 'a settlement batch is immutable after creation' using errcode = 'restrict_violation';
    end if;
    if old.status <> new.status and not (
        (old.status = 'OPEN'       and new.status in ('LOCKED', 'CANCELLED')) or
        (old.status = 'LOCKED'     and new.status = 'PROCESSING') or
        (old.status = 'PROCESSING' and new.status in ('PAID', 'FAILED', 'UNKNOWN')) or
        (old.status = 'UNKNOWN'    and new.status in ('PAID', 'FAILED'))) then
        raise exception 'illegal batch transition % -> %', old.status, new.status using errcode = 'restrict_violation';
    end if;
    -- Before the money is asked for, not after: once the bank has paid, the ledger has to accept it.
    if old.status = 'LOCKED' and new.status = 'PROCESSING' and settle.unreserved_minor(new.currency) < new.amount_minor then
        raise exception 'the bank account does not hold enough for this payout' using errcode = 'restrict_violation', constraint = 'payout_is_funded';
    end if;
    return new;
end $$;

-- What the bank account holds beyond the payouts that are already under way.
create function settle.unreserved_minor(p_currency text) returns bigint language sql stable as $$
select coalesce((select sum(b.balance_minor) from ledger.account a join ledger.account_balance b on b.account_id = a.id where a.type = 'BANK_CLEARING' and a.currency = p_currency), 0)::bigint
     - coalesce((select sum(amount_minor) from settle.batch where status in ('PROCESSING', 'UNKNOWN') and currency = p_currency), 0)::bigint
$$;
grant execute on function settle.unreserved_minor(text) to pse_app;

-- As before, but the items add up to what the merchant is owed and not to what is left of it after recovering a debt.
create or replace function settle.guard_new_items() returns trigger language plpgsql as $$
begin
    if exists (select 1 from (select distinct batch_id from added) n join settle.batch b on b.id = n.batch_id
                where b.status <> 'OPEN' or not ((b.item_count, b.gross_minor) =
                      (select count(*)::int, coalesce(sum(t.net_minor), 0)::bigint from settle.item t where t.batch_id = b.id))) then
        raise exception 'the items of a settlement batch are added once and must add up to it' using errcode = 'restrict_violation';
    end if;
    return null;
end $$;

-- As in 0006, except for the last check.
create or replace function ledger.post_journal(
    p_event_id text, p_purpose text, p_currency text, p_postings jsonb,
    p_payment_intent_id uuid default null, p_refund_id uuid default null,
    p_settlement_batch_id uuid default null, p_reconciliation_run_id uuid default null,
    p_adjustment_id uuid default null)
returns table (journal_id uuid, created boolean)
language plpgsql security definer set search_path = pg_catalog, pg_temp as $$
declare
    v_id     uuid;
    v_hash   text;
    v_old    record;
    v_count  int;
    v_debit  numeric;
    v_credit numeric;
    v_bad    int;
    v_slot   int := (hashtext(p_event_id) & 2147483647) % ledger.slots();
begin
    if p_postings is null or jsonb_typeof(p_postings) <> 'array' then
        raise exception 'postings must be an array' using errcode = 'check_violation';
    end if;

    select count(*),
           coalesce(sum(x.amount_minor) filter (where x.side = 'D'), 0),
           coalesce(sum(x.amount_minor) filter (where x.side = 'C'), 0),
           count(*) filter (where x.amount_minor is null or x.amount_minor <= 0
                               or x.side is null or x.side not in ('D', 'C') or x.account_id is null),
           encode(sha256(convert_to(p_purpose || '|' || p_currency || '|' ||
               coalesce(string_agg(x.account_id::text || ':' || x.side || ':' || x.amount_minor::text, ','
                        order by x.account_id, x.side, x.amount_minor), ''), 'UTF8')), 'hex')
      into v_count, v_debit, v_credit, v_bad, v_hash
      from jsonb_to_recordset(p_postings) as x(account_id uuid, side text, amount_minor bigint);

    if v_bad > 0 then
        raise exception 'every posting needs an account, a side and a positive amount' using errcode = 'check_violation';
    end if;
    if v_count < 2 or v_debit <> v_credit then
        raise exception 'journal is not balanced: % lines, debit %, credit %', v_count, v_debit, v_credit
            using errcode = 'check_violation', constraint = 'journal_balanced';
    end if;

    insert into ledger.journal (business_event_id, purpose, currency, posting_count, total_minor, content_hash,
                                payment_intent_id, refund_id, settlement_batch_id, reconciliation_run_id, adjustment_id)
    values (p_event_id, p_purpose, p_currency, v_count, v_debit::bigint, v_hash,
            p_payment_intent_id, p_refund_id, p_settlement_batch_id, p_reconciliation_run_id, p_adjustment_id)
    on conflict (business_event_id) do nothing
    returning id into v_id;

    if v_id is null then
        select j.id, j.content_hash into v_old from ledger.journal j where j.business_event_id = p_event_id;
        if v_old.content_hash <> v_hash then
            raise exception 'business event % was already posted with different content', p_event_id
                using errcode = 'unique_violation', constraint = 'business_event_conflict';
        end if;
        return query select v_old.id, false;
        return;
    end if;

    if exists (select 1 from jsonb_to_recordset(p_postings) as x(account_id uuid)
               left join ledger.account a on a.id = x.account_id
               where a.id is null or not a.active or a.currency <> p_currency) then
        raise exception 'account is missing, inactive or in another currency' using errcode = 'foreign_key_violation';
    end if;

    insert into ledger.posting (journal_id, line_no, account_id, side, currency, amount_minor)
    select v_id, x.ord::int, (x.v ->> 'account_id')::uuid, x.v ->> 'side', p_currency, (x.v ->> 'amount_minor')::bigint
      from jsonb_array_elements(p_postings) with ordinality as x(v, ord);

    -- One lock order for everyone: account ID, then slot. Prevents deadlocks between journals.
    -- An adjustment is the one posting whose size no payment limits, so it locks every slot and is checked against the total.
    perform 1 from ledger.balance_slot b join ledger.account a on a.id = b.account_id
      where b.account_id in (select x.account_id from jsonb_to_recordset(p_postings) as x(account_id uuid))
        and (b.slot = case when a.hot then v_slot else 0 end or p_purpose = 'ADJUSTMENT')
      order by b.account_id, b.slot for update of b;

    update ledger.balance_slot b
       set debit_minor  = b.debit_minor + d.debit,
           credit_minor = b.credit_minor + d.credit,
           updated_at   = clock_timestamp()
      from (select x.account_id,
                   coalesce(sum(x.amount_minor) filter (where x.side = 'D'), 0)::bigint as debit,
                   coalesce(sum(x.amount_minor) filter (where x.side = 'C'), 0)::bigint as credit
              from jsonb_to_recordset(p_postings) as x(account_id uuid, side text, amount_minor bigint)
             group by x.account_id) d join ledger.account a on a.id = d.account_id
     where b.account_id = d.account_id and b.slot = case when a.hot then v_slot else 0 end;

    -- Facts may take the bank or our fees below zero. A correction is a decision, and may not.
    if p_purpose = 'ADJUSTMENT' and exists (
        select 1 from (select x.account_id, sum(case x.side when 'D' then x.amount_minor else -x.amount_minor end) as debit
                         from jsonb_to_recordset(p_postings) as x(account_id uuid, side text, amount_minor bigint) group by x.account_id) d
          join ledger.account a on a.id = d.account_id join ledger.account_balance b on b.account_id = a.id
         where a.type <> 'PROVIDER_CLEARING' and b.balance_minor < 0 and case a.normal_side when 'D' then d.debit else -d.debit end < 0) then
        raise exception 'the adjustment would overdraw an account' using errcode = 'check_violation', constraint = 'balance_not_negative';
    end if;

    return query select v_id, true;
end $$;

-- The checks of 0009, two more, and the accounts above.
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
ref as (select merchant_id, sum(amount_minor) as refunded, sum(fee_reversal_minor) as fee_back,
               coalesce(sum(amount_minor - fee_reversal_minor) filter (where not after_payout), 0) as from_payable,
               coalesce(sum(amount_minor - fee_reversal_minor) filter (where after_payout), 0) as from_receivable
          from pay.refund where status = 'SUCCEEDED' group by merchant_id),
paid as (select merchant_id, sum(amount_minor) as paid, sum(gross_minor) as gross, sum(recovered_minor) as recovered from settle.batch where status = 'PAID' group by merchant_id),
-- A paid batch keeps the numbers of the day it was made. What was refunded since is told apart here.
late as (select intent_id, coalesce(sum(amount_minor) filter (where status = 'SUCCEEDED'), 0) as refunded, coalesce(sum(fee_reversal_minor) filter (where status = 'SUCCEEDED'), 0) as fee_back,
                coalesce(sum(amount_minor) filter (where status = 'PENDING'), 0) as pending from pay.refund where after_payout group by intent_id),
-- From the approved corrections and not from the ledger, so a correction journal that nobody approved does not explain itself.
adj as (select x.account_id, sum(case when x.side = a.normal_side then x.amount_minor else -x.amount_minor end) as amount
          from ops.adjustment o cross join lateral jsonb_to_recordset(o.postings) as x(account_id uuid, side text, amount_minor bigint)
          join ledger.account a on a.id = x.account_id where o.status = 'POSTED' group by x.account_id),
received as (select coalesce(sum(case kind when 'CAPTURE' then gross_minor else -gross_minor end), 0) as amount
               from recon.statement_line where status = 'MATCHED'),
expected as (
    select s.code, s.balance as actual, coalesce(adj.amount, 0) + case s.type
        when 'MERCHANT_PAYABLE' then coalesce(cap.captured - cap.fee, 0) - coalesce(ref.from_payable, 0) - coalesce(paid.gross, 0)
        when 'MERCHANT_RECEIVABLE' then coalesce(ref.from_receivable, 0) - coalesce(paid.recovered, 0)
        when 'PLATFORM_FUNDS' then 0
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
     where (b.status = 'PAID' and (coalesce(c.n, 0) <> 1 or c.t <> b.gross_minor)) or (b.status <> 'PAID' and coalesce(c.n, 0) > 0)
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
     having b.gross_minor <> coalesce(sum(t.net_minor), 0) or b.item_count <> count(t.intent_id)
    union all select 'settled_item_unchanged', t.intent_id::text from settle.item t join pay.payment_intent i on i.id = t.intent_id left join late l on l.intent_id = i.id
     where t.released_at is null and (i.captured_minor <> t.captured_minor or i.refunded_minor - coalesce(l.refunded, 0) <> t.refunded_minor
        or i.fee_minor - i.fee_reversed_minor + coalesce(l.fee_back, 0) <> t.fee_minor or i.refund_pending_minor > coalesce(l.pending, 0) or i.provider_settled_at is null)
    union all select 'late_refund_was_paid_out', r.id::text from pay.refund r where r.after_payout
        and not exists (select 1 from settle.item t join settle.batch b on b.id = t.batch_id where t.intent_id = r.intent_id and b.status = 'PAID')
    -- What an unfinished batch is about to take back must still be owed, or its payout could not be booked.
    union all select 'recovery_is_owed', s.code from signed s join (select merchant_id, sum(recovered_minor) as reserved from settle.batch
        where status in ('OPEN', 'LOCKED', 'PROCESSING', 'UNKNOWN') group by merchant_id) b on b.merchant_id = s.merchant_id
     where s.type = 'MERCHANT_RECEIVABLE' and b.reserved > s.balance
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
    ('payment_paid_out_once'), ('closed_batch_holds_nothing'), ('adjustment_is_approved'), ('late_refund_was_paid_out'), ('recovery_is_owed'))
select n, count(v.c), min(v.s) from names left join v on v.c = n group by n order by n
$$;
