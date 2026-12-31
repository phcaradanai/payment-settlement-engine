create schema pay;

create table pay.merchant (
    id             uuid primary key,
    name           text not null check (length(name) between 1 and 120),
    fee_bps        int  not null check (fee_bps between 0 and 5000),
    webhook_url    text,
    webhook_secret_version int not null default 1,
    active         boolean not null default true,
    created_at     timestamptz not null default now()
);
alter table ledger.account add foreign key (merchant_id) references pay.merchant (id);

-- One table for merchant keys and staff tokens. Only a hash is stored.
create table pay.api_key (
    id          uuid primary key,
    prefix      text not null unique,
    secret_hash bytea not null,
    role        text not null check (role in ('merchant', 'operator', 'approver', 'auditor')),
    merchant_id uuid references pay.merchant (id),
    actor       text not null,
    created_at  timestamptz not null default now(),
    expires_at  timestamptz,
    revoked_at  timestamptz,
    constraint key_scope check ((role = 'merchant') = (merchant_id is not null))
);

create table pay.payment_intent (
    id                uuid primary key,
    merchant_id       uuid not null references pay.merchant (id),
    reference         text not null check (length(reference) between 1 and 100),
    amount_minor      bigint not null check (amount_minor > 0),
    currency          char(3) not null check (currency = 'THB'),
    status            text not null check (status in ('CREATED', 'AUTH_PENDING', 'AUTHORIZED', 'CAPTURE_PENDING',
                                                      'CAPTURED', 'VOID_PENDING', 'VOIDED', 'FAILED')),
    fee_bps           int not null,
    authorized_minor  bigint not null default 0 check (authorized_minor >= 0),
    captured_minor    bigint not null default 0 check (captured_minor >= 0),
    fee_minor         bigint not null default 0 check (fee_minor >= 0),
    refunded_minor    bigint not null default 0 check (refunded_minor >= 0),
    refund_pending_minor bigint not null default 0 check (refund_pending_minor >= 0),
    fee_reversed_minor bigint not null default 0 check (fee_reversed_minor >= 0),
    provider_auth_ref text,
    sandbox_scenario  text,
    last_error        text,
    version           int not null default 1,
    created_at        timestamptz not null default clock_timestamp(),
    updated_at        timestamptz not null default clock_timestamp(),
    captured_at       timestamptz,
    -- Set when the capture is matched to a provider statement.
    provider_settled_at timestamptz,
    unique (id, merchant_id),
    constraint authorized_within_amount check (authorized_minor <= amount_minor),
    constraint captured_within_authorized check (captured_minor <= authorized_minor),
    constraint refunded_within_captured check (refunded_minor + refund_pending_minor <= captured_minor),
    constraint fee_reversed_within_fee check (fee_reversed_minor <= fee_minor),
    constraint captured_has_amount check ((status = 'CAPTURED') = (captured_minor > 0))
);
-- IDs are UUIDv7, so ordering by ID is ordering by creation time.
create index intent_merchant on pay.payment_intent (merchant_id, id desc);
create index intent_eligible on pay.payment_intent (merchant_id, captured_at)
    where status = 'CAPTURED' and provider_settled_at is not null;

create table pay.refund (
    id              uuid primary key,
    intent_id       uuid not null,
    merchant_id     uuid not null,
    amount_minor    bigint not null check (amount_minor > 0),
    fee_reversal_minor bigint not null default 0 check (fee_reversal_minor >= 0 and fee_reversal_minor <= amount_minor),
    status          text not null check (status in ('PENDING', 'SUCCEEDED', 'FAILED')),
    reason          text,
    provider_ref    text,
    idempotency_key text not null,
    created_at      timestamptz not null default clock_timestamp(),
    completed_at    timestamptz,
    provider_settled_at timestamptz,
    foreign key (intent_id, merchant_id) references pay.payment_intent (id, merchant_id),
    unique (merchant_id, intent_id, idempotency_key)
);
create index refund_intent on pay.refund (intent_id);

-- A durable record of every provider side effect, written BEFORE the call.
create table pay.attempt (
    id              uuid primary key,
    operation       text not null check (operation in ('AUTHORIZE', 'CAPTURE', 'VOID', 'REFUND', 'PAYOUT')),
    external_id     text not null unique,
    merchant_id     uuid not null references pay.merchant (id),
    intent_id       uuid references pay.payment_intent (id),
    refund_id       uuid references pay.refund (id),
    batch_id        uuid,
    amount_minor    bigint not null check (amount_minor > 0),
    currency        char(3) not null,
    parent_ref      text,
    scenario        text,
    status          text not null check (status in ('PENDING', 'UNKNOWN', 'SUCCEEDED', 'DECLINED')),
    provider_ref    text unique,
    provider_processed_at timestamptz,
    decline_reason  text,
    idem_operation  text,
    idem_key        text,
    checks          int not null default 0,
    next_check_at   timestamptz not null,
    last_checked_at timestamptz,
    created_at      timestamptz not null default clock_timestamp(),
    completed_at    timestamptz,
    constraint attempt_target check (
        (operation = 'PAYOUT' and batch_id is not null and intent_id is null) or
        (operation = 'REFUND' and refund_id is not null and intent_id is not null) or
        (operation in ('AUTHORIZE', 'CAPTURE', 'VOID') and intent_id is not null and refund_id is null)),
    constraint attempt_final check ((status in ('SUCCEEDED', 'DECLINED')) = (completed_at is not null))
);
create index attempt_open on pay.attempt (next_check_at) where status in ('PENDING', 'UNKNOWN');
create index attempt_intent on pay.attempt (intent_id);
create unique index attempt_one_open_per_intent on pay.attempt (intent_id)
    where status in ('PENDING', 'UNKNOWN') and operation in ('AUTHORIZE', 'CAPTURE', 'VOID');
create unique index attempt_one_capture on pay.attempt (intent_id) where operation = 'CAPTURE' and status = 'SUCCEEDED';
create index attempt_recon on pay.attempt (provider_processed_at)
    where status = 'SUCCEEDED' and operation in ('CAPTURE', 'REFUND');

create table pay.idempotency (
    merchant_id   uuid not null references pay.merchant (id),
    operation     text not null,
    key           text not null check (length(key) between 1 and 200),
    request_hash  bytea not null,
    status        text not null check (status in ('IN_PROGRESS', 'COMPLETED')),
    resource_id   uuid not null,
    response_code int,
    response_body text,
    created_at    timestamptz not null default clock_timestamp(),
    completed_at  timestamptz,
    primary key (merchant_id, operation, key),
    check ((status = 'COMPLETED') = (response_code is not null and response_body is not null))
);
create index idempotency_age on pay.idempotency (created_at) where status = 'COMPLETED';

create table pay.webhook_event (
    provider      text not null,
    event_id      text not null,
    payload_hash  bytea not null,
    payload       jsonb not null,
    status        text not null check (status in ('RECEIVED', 'PROCESSED', 'IGNORED', 'CONFLICT', 'UNMATCHED')),
    deliveries    int not null default 1,
    tries         int not null default 0,
    note          text,
    next_try_at   timestamptz not null default clock_timestamp(),
    received_at   timestamptz not null default clock_timestamp(),
    processed_at  timestamptz,
    primary key (provider, event_id)
);
create index webhook_open on pay.webhook_event (next_try_at) where status = 'RECEIVED';
create index webhook_attention on pay.webhook_event (status) where status in ('RECEIVED', 'CONFLICT', 'UNMATCHED');

create schema ops;

create table ops.outbox (
    id           bigint generated always as identity primary key,
    event_id     uuid not null unique,
    event_type   text not null,
    merchant_id  uuid not null,
    aggregate_id uuid not null,
    payload      jsonb not null,
    trace_parent text,
    created_at   timestamptz not null default clock_timestamp(),
    locked_until timestamptz,
    published_at timestamptz,
    tries        int not null default 0
);
create index outbox_open on ops.outbox (id) where published_at is null;

create table ops.inbox (
    consumer    text not null,
    event_id    uuid not null,
    received_at timestamptz not null default clock_timestamp(),
    primary key (consumer, event_id)
);

create table ops.notification_delivery (
    id              uuid primary key,
    event_id        uuid not null unique,
    merchant_id     uuid not null references pay.merchant (id),
    event_type      text not null,
    payload         jsonb not null,
    status          text not null check (status in ('PENDING', 'DELIVERED', 'DEAD')),
    tries           int not null default 0,
    next_try_at     timestamptz not null default clock_timestamp(),
    last_status     int,
    last_error      text,
    created_at      timestamptz not null default clock_timestamp(),
    delivered_at    timestamptz
);
create index delivery_open on ops.notification_delivery (next_try_at) where status = 'PENDING';
create index delivery_created on ops.notification_delivery (created_at desc);
create index delivery_attention on ops.notification_delivery (status) where status <> 'DELIVERED';

create table ops.audit (
    id          bigint generated always as identity primary key,
    at          timestamptz not null default clock_timestamp(),
    actor       text not null,
    role        text not null,
    action      text not null,
    resource    text not null,
    merchant_id uuid,
    outcome     text not null check (outcome in ('OK', 'DENIED', 'CONFLICT')),
    reason      text,
    request_id  text,
    details     jsonb
);
create index audit_resource on ops.audit (resource, id desc);
create trigger audit_append_only before update or delete on ops.audit
    for each row execute function ledger.reject_change();
create trigger audit_no_truncate before truncate on ops.audit
    for each statement execute function ledger.reject_change();
