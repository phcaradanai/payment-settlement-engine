-- Double-entry ledger. The rules live here, not only in application code:
-- the application role cannot write a journal except through post_journal().
create schema ledger;

create table ledger.account (
    id             uuid        primary key,
    code           text        not null unique,
    type           text        not null,
    normal_side    char(1)     not null,
    currency       char(3)     not null,
    merchant_id    uuid,
    allow_negative boolean     not null,
    active         boolean     not null default true,
    created_at     timestamptz not null default now(),
    unique (id, currency),
    constraint account_type_side check (
        (type in ('PROVIDER_CLEARING', 'BANK_CLEARING') and normal_side = 'D') or
        (type in ('MERCHANT_PAYABLE', 'FEE_REVENUE') and normal_side = 'C')),
    constraint account_owner check ((type = 'MERCHANT_PAYABLE') = (merchant_id is not null)),
    constraint account_negative_policy check (allow_negative = (type = 'PROVIDER_CLEARING'))
);
create unique index account_merchant_payable on ledger.account (merchant_id, currency) where merchant_id is not null;

create table ledger.journal (
    id                 uuid        primary key default gen_random_uuid(),
    seq                bigint      generated always as identity unique,
    business_event_id  text        not null unique check (length(business_event_id) between 1 and 200),
    purpose            text        not null check (purpose in
                           ('CAPTURE', 'REFUND', 'PROVIDER_SETTLEMENT', 'PAYOUT', 'ADJUSTMENT')),
    currency           char(3)     not null,
    -- Stored so a balanced pair cannot be appended to an old journal unnoticed.
    posting_count      int         not null check (posting_count >= 2),
    total_minor        bigint      not null check (total_minor > 0),
    content_hash       text        not null,
    payment_intent_id  uuid,
    refund_id          uuid,
    settlement_batch_id uuid,
    reconciliation_run_id uuid,
    adjustment_id      uuid,
    created_at         timestamptz not null default clock_timestamp(),
    unique (id, currency)
);
create index journal_intent on ledger.journal (payment_intent_id) where payment_intent_id is not null;
create index journal_batch  on ledger.journal (settlement_batch_id) where settlement_batch_id is not null;

create table ledger.posting (
    id           bigint  generated always as identity primary key,
    journal_id   uuid    not null,
    line_no      int     not null,
    account_id   uuid    not null,
    side         char(1) not null check (side in ('D', 'C')),
    currency     char(3) not null,
    amount_minor bigint  not null check (amount_minor > 0),
    unique (journal_id, line_no),
    -- Composite keys make a currency mix-up impossible, not just unlikely.
    foreign key (journal_id, currency) references ledger.journal (id, currency),
    foreign key (account_id, currency) references ledger.account (id, currency)
);
create index posting_account on ledger.posting (account_id, id desc);

-- Projection. Written in the same transaction as the postings, re-checked by verify.
create table ledger.account_balance (
    account_id     uuid    primary key references ledger.account (id),
    normal_side    char(1) not null,
    allow_negative boolean not null,
    debit_minor    bigint  not null default 0 check (debit_minor >= 0),
    credit_minor   bigint  not null default 0 check (credit_minor >= 0),
    balance_minor  bigint  generated always as
                       (case normal_side when 'D' then debit_minor - credit_minor else credit_minor - debit_minor end) stored,
    updated_at     timestamptz not null default now(),
    constraint balance_not_negative check (allow_negative or
        (case normal_side when 'D' then debit_minor - credit_minor else credit_minor - debit_minor end) >= 0)
);

create function ledger.open_balance() returns trigger language plpgsql as $$
begin
    insert into ledger.account_balance (account_id, normal_side, allow_negative)
    values (new.id, new.normal_side, new.allow_negative);
    return new;
end $$;
create trigger account_open_balance after insert on ledger.account
    for each row execute function ledger.open_balance();

-- Append-only -----------------------------------------------------------------
create function ledger.reject_change() returns trigger language plpgsql as $$
begin
    raise exception 'ledger is append-only: % on %.% is not allowed', tg_op, tg_table_schema, tg_table_name
        using errcode = 'restrict_violation';
end $$;
create trigger journal_append_only before update or delete on ledger.journal
    for each row execute function ledger.reject_change();
create trigger posting_append_only before update or delete on ledger.posting
    for each row execute function ledger.reject_change();
create trigger journal_no_truncate before truncate on ledger.journal
    for each statement execute function ledger.reject_change();
create trigger posting_no_truncate before truncate on ledger.posting
    for each statement execute function ledger.reject_change();

-- An account's identity never changes; it can only be deactivated.
create function ledger.guard_account() returns trigger language plpgsql as $$
begin
    if (new.id, new.code, new.type, new.normal_side, new.currency, new.allow_negative)
       is distinct from (old.id, old.code, old.type, old.normal_side, old.currency, old.allow_negative)
       or new.merchant_id is distinct from old.merchant_id then
        raise exception 'only account.active may change' using errcode = 'restrict_violation';
    end if;
    return new;
end $$;
create trigger account_guard before update on ledger.account
    for each row execute function ledger.guard_account();

-- Balance check at commit -----------------------------------------------------
-- Deferred, so a journal and its postings can be inserted in any order inside
-- one transaction but can never be committed unbalanced, by any role.
create function ledger.check_journal() returns trigger language plpgsql as $$
declare
    v_id uuid := (to_jsonb(new) ->> tg_argv[0])::uuid;
    j    ledger.journal%rowtype;
    p    record;
begin
    select * into j from ledger.journal where id = v_id;
    select count(*)                                                     as lines,
           coalesce(sum(amount_minor) filter (where side = 'D'), 0)     as debit,
           coalesce(sum(amount_minor) filter (where side = 'C'), 0)     as credit
      into p from ledger.posting where journal_id = v_id;
    if p.lines <> j.posting_count or p.debit <> p.credit or p.debit <> j.total_minor then
        raise exception 'journal % is not balanced: % lines (expected %), debit %, credit %, total %',
            v_id, p.lines, j.posting_count, p.debit, p.credit, j.total_minor
            using errcode = 'check_violation', constraint = 'journal_balanced';
    end if;
    return null;
end $$;
create constraint trigger journal_balanced after insert on ledger.journal
    deferrable initially deferred for each row execute function ledger.check_journal('id');
create constraint trigger posting_balanced after insert on ledger.posting
    deferrable initially deferred for each row execute function ledger.check_journal('journal_id');

-- The only write path ---------------------------------------------------------
-- p_postings: [{"account_id": uuid, "side": "D"|"C", "amount_minor": n}, ...]
-- Same event and same content returns the existing journal (created = false).
-- Same event with different content is an error, never a silent no-op.
create function ledger.post_journal(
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

    -- One lock order for everyone: account ID. Prevents deadlocks between journals.
    perform 1 from ledger.account_balance b
      where b.account_id in (select x.account_id from jsonb_to_recordset(p_postings) as x(account_id uuid))
      order by b.account_id for update;

    update ledger.account_balance b
       set debit_minor  = b.debit_minor + d.debit,
           credit_minor = b.credit_minor + d.credit,
           updated_at   = clock_timestamp()
      from (select x.account_id,
                   coalesce(sum(x.amount_minor) filter (where x.side = 'D'), 0)::bigint as debit,
                   coalesce(sum(x.amount_minor) filter (where x.side = 'C'), 0)::bigint as credit
              from jsonb_to_recordset(p_postings) as x(account_id uuid, side text, amount_minor bigint)
             group by x.account_id) d
     where b.account_id = d.account_id;

    return query select v_id, true;
end $$;
revoke all on function ledger.post_journal(text, text, text, jsonb, uuid, uuid, uuid, uuid, uuid) from public;

-- Platform accounts. Merchant accounts are opened with the merchant.
insert into ledger.account (id, code, type, normal_side, currency, allow_negative) values
    ('00000000-0000-0000-0000-000000000001', 'provider_clearing:THB', 'PROVIDER_CLEARING', 'D', 'THB', true),
    ('00000000-0000-0000-0000-000000000002', 'bank_clearing:THB',     'BANK_CLEARING',     'D', 'THB', false),
    ('00000000-0000-0000-0000-000000000003', 'fee_revenue:THB',       'FEE_REVENUE',       'C', 'THB', false);
