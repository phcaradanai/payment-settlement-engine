-- Every capture updates provider clearing and fee revenue. With one balance row each, all captures queue for that row
-- until the previous transaction has reached the disk. These two accounts now spread their projection over several rows,
-- and their balance is the sum. See docs/adr/0005-balance-slots.md for the measurements.
alter table ledger.account add column hot boolean not null default false;
update ledger.account set hot = true where code in ('provider_clearing:THB', 'fee_revenue:THB');

alter table ledger.account_balance rename to balance_slot;
alter table ledger.balance_slot add column slot smallint not null default 0;
alter table ledger.balance_slot drop constraint account_balance_pkey, add primary key (account_id, slot);
comment on column ledger.balance_slot.allow_negative is 'Whether this row alone may be negative. Always true for a hot account, whose rows only mean something together.';

create function ledger.slots() returns int language sql stable as 'select 16';
update ledger.balance_slot b set allow_negative = true from ledger.account a where a.id = b.account_id and a.hot;
insert into ledger.balance_slot (account_id, slot, normal_side, allow_negative)
select a.id, n, a.normal_side, true from ledger.account a cross join generate_series(1, ledger.slots() - 1) n where a.hot;

create view ledger.account_balance as
select account_id, sum(debit_minor)::bigint as debit_minor, sum(credit_minor)::bigint as credit_minor, sum(balance_minor)::bigint as balance_minor, max(updated_at) as updated_at
  from ledger.balance_slot group by account_id;
grant select on ledger.account_balance to pse_app;

create or replace function ledger.open_balance() returns trigger language plpgsql security definer set search_path = pg_catalog, pg_temp as $$
begin
    insert into ledger.balance_slot (account_id, slot, normal_side, allow_negative)
    select new.id, n, new.normal_side, new.allow_negative or new.hot from generate_series(0, case when new.hot then ledger.slots() - 1 else 0 end) n;
    return new;
end $$;

-- Same contract as before; only the projection part at the end changed.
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

    if p_purpose = 'ADJUSTMENT' and exists (
        select 1 from ledger.account_balance b join ledger.account a on a.id = b.account_id
         where a.hot and not a.allow_negative and b.balance_minor < 0
           and a.id in (select x.account_id from jsonb_to_recordset(p_postings) as x(account_id uuid))) then
        raise exception 'the adjustment would overdraw an account' using errcode = 'check_violation', constraint = 'balance_not_negative';
    end if;

    return query select v_id, true;
end $$;
