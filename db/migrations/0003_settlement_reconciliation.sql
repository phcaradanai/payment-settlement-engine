create schema settle;

create table settle.batch (
    id            uuid primary key,
    merchant_id   uuid not null references pay.merchant (id),
    currency      char(3) not null,
    cutoff        timestamptz not null,
    status        text not null check (status in ('OPEN', 'LOCKED', 'PROCESSING', 'UNKNOWN', 'PAID', 'FAILED', 'CANCELLED')),
    item_count    int not null check (item_count > 0),
    amount_minor  bigint not null check (amount_minor > 0),
    payout_ref    text not null unique,
    sandbox_scenario text,
    provider_ref  text,
    created_by    text not null,
    approved_by   text,
    failure_reason text,
    created_at    timestamptz not null default clock_timestamp(),
    approved_at   timestamptz,
    completed_at  timestamptz,
    unique (id, merchant_id),
    constraint four_eyes check (approved_by is null or approved_by <> created_by),
    constraint approval_before_work check (status in ('OPEN', 'CANCELLED') or approved_by is not null)
);
create index batch_merchant on settle.batch (merchant_id, created_at desc);
alter table pay.attempt add foreign key (batch_id) references settle.batch (id);
create unique index attempt_one_per_batch on pay.attempt (batch_id) where batch_id is not null;

create table settle.item (
    batch_id       uuid not null,
    merchant_id    uuid not null,
    intent_id      uuid not null,
    captured_minor bigint not null,
    fee_minor      bigint not null,          -- after reversals
    refunded_minor bigint not null,
    net_minor      bigint not null check (net_minor > 0),
    released_at    timestamptz,              -- set when the batch is cancelled or failed
    primary key (batch_id, intent_id),
    foreign key (batch_id, merchant_id) references settle.batch (id, merchant_id),
    foreign key (intent_id, merchant_id) references pay.payment_intent (id, merchant_id),
    constraint net_is_exact check (net_minor = captured_minor - refunded_minor - fee_minor)
);
-- The guarantee: a payment is in at most one active batch.
create unique index item_one_active_batch on settle.item (intent_id) where released_at is null;

-- After creation, a batch keeps its merchant, cutoff, amount and items. Forever.
create function settle.guard_batch() returns trigger language plpgsql as $$
begin
    if (new.id, new.merchant_id, new.currency, new.cutoff, new.item_count, new.amount_minor, new.payout_ref, new.created_by)
       is distinct from (old.id, old.merchant_id, old.currency, old.cutoff, old.item_count, old.amount_minor, old.payout_ref, old.created_by) then
        raise exception 'a settlement batch is immutable after creation' using errcode = 'restrict_violation';
    end if;
    if old.status <> new.status and not (
        (old.status = 'OPEN'       and new.status in ('LOCKED', 'CANCELLED')) or
        (old.status = 'LOCKED'     and new.status = 'PROCESSING') or
        (old.status = 'PROCESSING' and new.status in ('PAID', 'FAILED', 'UNKNOWN')) or
        (old.status = 'UNKNOWN'    and new.status in ('PAID', 'FAILED'))) then
        raise exception 'illegal batch transition % -> %', old.status, new.status using errcode = 'restrict_violation';
    end if;
    return new;
end $$;
create trigger batch_guard before update on settle.batch for each row execute function settle.guard_batch();

create function settle.guard_item() returns trigger language plpgsql as $$
begin
    if old.released_at is not null or new.released_at is null
       or (new.batch_id, new.merchant_id, new.intent_id, new.captured_minor, new.fee_minor, new.refunded_minor, new.net_minor)
          is distinct from (old.batch_id, old.merchant_id, old.intent_id, old.captured_minor, old.fee_minor, old.refunded_minor, old.net_minor) then
        raise exception 'a settlement item can only be released, once' using errcode = 'restrict_violation';
    end if;
    return new;
end $$;
create trigger item_guard before update on settle.item for each row execute function settle.guard_item();

create schema recon;

create table recon.statement_import (
    id               uuid primary key,
    source           text not null,
    checksum         text not null,
    line_count       int not null,
    coverage_through timestamptz not null,
    imported_by      text not null,
    received_at      timestamptz not null default clock_timestamp(),
    unique (source, checksum)
);

create table recon.run (
    id          uuid primary key,
    source      text not null,
    started_by  text not null,
    started_at  timestamptz not null default clock_timestamp(),
    finished_at timestamptz,
    matched     int not null default 0,
    cases_opened int not null default 0
);

create table recon.statement_line (
    id            uuid primary key,
    import_id     uuid not null references recon.statement_import (id),
    source        text not null,
    line_no       int not null,
    line_ref      text not null,
    external_id   text not null,
    kind          text not null check (kind in ('CAPTURE', 'REFUND')),
    provider_ref  text not null,
    gross_minor   bigint not null,
    fee_minor     bigint not null,
    net_minor     bigint not null,
    currency      char(3) not null,
    occurred_at   timestamptz not null,
    batch_ref     text not null,
    status        text not null check (status in ('NEW', 'MATCHED', 'EXCEPTION')),
    attempt_id    uuid references pay.attempt (id),
    run_id        uuid references recon.run (id),
    unique (import_id, line_no),
    constraint matched_has_attempt check ((status = 'MATCHED') = (attempt_id is not null))
);
create index line_open on recon.statement_line (source, provider_ref) where status <> 'MATCHED';
create index line_operation on recon.statement_line (source, provider_ref, kind);
create index line_seen on recon.statement_line (source, line_ref);
-- One operation can be settled by the provider once.
create unique index line_one_match on recon.statement_line (attempt_id) where status = 'MATCHED';

create table recon.reconciliation_case (
    id           uuid primary key,
    source       text not null,
    kind         text not null check (kind in ('MISSING_INTERNAL', 'MISSING_PROVIDER', 'DUPLICATE', 'AMOUNT_MISMATCH',
                                               'CURRENCY_MISMATCH', 'FEE_MISMATCH', 'UNRESOLVED_STATUS')),
    status       text not null default 'OPEN' check (status in ('OPEN', 'RESOLVED')),
    line_id      uuid references recon.statement_line (id),
    attempt_id   uuid references pay.attempt (id),
    provider_ref text not null,
    expected     jsonb,
    actual       jsonb,
    run_id       uuid not null references recon.run (id),
    created_at   timestamptz not null default clock_timestamp(),
    resolved_at  timestamptz,
    resolved_by  text,
    resolution   text,
    constraint resolution_needs_reason check ((status = 'RESOLVED') =
        (resolved_by is not null and resolved_at is not null and length(trim(coalesce(resolution, ''))) >= 5))
);
create index case_open on recon.reconciliation_case (status, created_at desc);
create unique index case_once_per_line on recon.reconciliation_case (line_id) where line_id is not null;
create unique index case_once_missing on recon.reconciliation_case (attempt_id) where kind = 'MISSING_PROVIDER';

-- Four-eyes manual correction. Always a new journal.
create table ops.adjustment (
    id           uuid primary key,
    currency     char(3) not null,
    postings     jsonb not null,
    reason       text not null check (length(trim(reason)) >= 10),
    case_id      uuid references recon.reconciliation_case (id),
    status       text not null check (status in ('PROPOSED', 'POSTED', 'REJECTED')),
    created_by   text not null,
    decided_by   text,
    journal_id   uuid references ledger.journal (id),
    created_at   timestamptz not null default clock_timestamp(),
    decided_at   timestamptz,
    constraint adjustment_four_eyes check (decided_by is null or decided_by <> created_by),
    constraint adjustment_decided check ((status = 'PROPOSED') = (decided_by is null)),
    constraint adjustment_posted check ((status = 'POSTED') = (journal_id is not null))
);
