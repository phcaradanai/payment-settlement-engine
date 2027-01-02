-- ADR 0011. What a shop needs besides a payment: things to sell, a receipt for each sale, and people who may sell them.
alter table pay.merchant
    add column category     text not null default 'other' check (category in ('fruit', 'noodles', 'restaurant', 'cafe', 'bakery', 'grocery',
                                                                             'books', 'clothes', 'flowers', 'pharmacy', 'beauty', 'repair', 'other')),
    -- Where customers send a transfer: a mobile number, a citizen or tax ID, or an e-wallet ID. That money goes to the shop's own bank and never through us.
    add column promptpay_id text check (promptpay_id ~ '^(0[0-9]{9}|[0-9]{13}|[0-9]{15})$'),
    add column address      text check (length(address) between 1 and 300),
    add column phone        text check (length(phone) between 1 and 40),
    add column tax_id       text check (tax_id ~ '^[0-9]{13}$'),
    add column receipt_note text check (length(receipt_note) between 1 and 200);

create table pay.product (
    id          uuid primary key,
    merchant_id uuid not null references pay.merchant (id),
    name        text not null check (length(name) between 1 and 80),
    price_minor bigint not null check (price_minor between 1 and 1000000000),
    -- 'art:…' is a drawing that comes with the console, 'photo:…' a row of pay.picture.
    picture     text check (picture ~ '^(art:[a-z-]{1,40}|photo:[0-9a-f-]{36})$'),
    position    int not null default 0,
    active      boolean not null default true,
    created_at  timestamptz not null default clock_timestamp(),
    updated_at  timestamptz not null default clock_timestamp()
);
create index product_menu on pay.product (merchant_id, position, id) where active;

-- The cash drawer from one count to the next. A shop that never counts has none.
create table pay.drawer (
    id            uuid primary key,
    merchant_id   uuid not null references pay.merchant (id),
    opened_by     text not null,
    opened_at     timestamptz not null default clock_timestamp(),
    opening_minor bigint not null check (opening_minor >= 0),
    -- What should have been in it when it was closed, and what somebody found.
    closing_minor bigint,
    counted_minor bigint check (counted_minor >= 0),
    closed_by     text,
    closed_at     timestamptz,
    note          text check (length(note) between 1 and 200),
    unique (id, merchant_id),
    constraint closed_as_a_whole check ((closed_at is null) = (closing_minor is null) and (closed_at is null) = (counted_minor is null) and (closed_at is null) = (closed_by is null))
);
create unique index drawer_open on pay.drawer (merchant_id) where closed_at is null;
create index drawer_closed on pay.drawer (merchant_id, closed_at desc) where closed_at is not null;
create table pay.drawer_move (
    id           uuid primary key,
    drawer_id    uuid not null references pay.drawer (id),
    amount_minor bigint not null check (amount_minor <> 0),
    note         text not null check (length(note) between 1 and 200),
    created_by   text not null,
    created_at   timestamptz not null default clock_timestamp()
);
create index drawer_move_drawer on pay.drawer_move (drawer_id);

-- One row for each sale, whichever way it was paid. What the state of a card sale is, only its payment says. Money that was handed over or
-- transferred to the shop directly is not in our books at all: we neither hold it nor owe it to anybody.
create table pay.sale (
    id            uuid primary key,
    merchant_id   uuid not null references pay.merchant (id),
    number        int  not null check (number > 0),
    -- Whoever has it may read the receipt. 128 random bits.
    token         text not null unique check (length(token) = 22),
    method        text not null check (method in ('CASH', 'PROMPTPAY', 'CARD')),
    payment_id    uuid,
    -- For a card: take the money at once, only hold it, or let the customer pay from a link.
    collect       text not null default 'NOW' check (collect in ('NOW', 'HOLD', 'LINK')),
    status        text check (status in ('OPEN', 'PAID', 'CANCELLED')),
    amount_minor  bigint not null check (amount_minor > 0),
    discount_minor bigint not null default 0 check (discount_minor >= 0),
    cash_received_minor bigint,
    -- The drawer this cash went into, if one was open.
    drawer_id     uuid,
    refunded_minor bigint not null default 0,
    note          text check (length(note) between 1 and 200),
    sold_by       text not null,
    created_at    timestamptz not null default clock_timestamp(),
    paid_at       timestamptz,
    paid_by       text,
    cancelled_at  timestamptz,
    unique (merchant_id, number),
    unique (id, merchant_id),
    foreign key (drawer_id, merchant_id) references pay.drawer (id, merchant_id),
    constraint only_cash_goes_into_the_drawer check (drawer_id is null or method = 'CASH'),
    foreign key (payment_id, merchant_id) references pay.payment_intent (id, merchant_id),
    constraint card_sale_follows_its_payment check ((method = 'CARD') = (payment_id is not null) and (method = 'CARD') = (status is null) and (payment_id is null or payment_id = id)),
    constraint paid_has_a_time check ((coalesce(status, '') = 'PAID') = (paid_at is not null) and (paid_at is null) = (paid_by is null)),
    constraint cancelled_has_a_time check ((coalesce(status, '') = 'CANCELLED') = (cancelled_at is not null)),
    constraint cash_covers_the_sale check (cash_received_minor is null or (method = 'CASH' and cash_received_minor >= amount_minor)),
    constraint refunded_within_sale check (refunded_minor between 0 and amount_minor and (refunded_minor = 0 or status = 'PAID'))
);
create index sale_merchant on pay.sale (merchant_id, id desc);
create index sale_paid on pay.sale (merchant_id, paid_at) where status = 'PAID';
create index sale_drawer on pay.sale (drawer_id) where drawer_id is not null;
-- The last receipt number of each shop. Apart from the merchant, whose row other work locks.
create table pay.sale_counter (merchant_id uuid primary key references pay.merchant (id), last int not null);

-- What was sold, as it was called and priced at that moment. Later changes to a product do not reach old receipts.
create table pay.sale_line (
    sale_id     uuid not null references pay.sale (id),
    line_no     int  not null,
    product_id  uuid references pay.product (id),
    name        text not null check (length(name) between 1 and 100),
    picture     text,
    unit_minor  bigint not null check (unit_minor between 1 and 1000000000),
    quantity    int not null check (quantity between 1 and 999),
    primary key (sale_id, line_no)
);
create index sale_line_photo on pay.sale_line (picture) where picture like 'photo:%';

-- Money the shop gave back by itself. Refunds of card payments are in pay.refund.
create table pay.sale_refund (
    id           uuid primary key,
    sale_id      uuid not null,
    merchant_id  uuid not null,
    amount_minor bigint not null check (amount_minor > 0),
    reason       text check (length(reason) between 1 and 200),
    -- The drawer this cash was taken from, which is often another one than the sale went into.
    drawer_id    uuid,
    created_by   text not null,
    created_at   timestamptz not null default clock_timestamp(),
    foreign key (drawer_id, merchant_id) references pay.drawer (id, merchant_id),
    foreign key (sale_id, merchant_id) references pay.sale (id, merchant_id)
);
create index sale_refund_sale on pay.sale_refund (sale_id);
create index sale_refund_drawer on pay.sale_refund (drawer_id) where drawer_id is not null;
create index sale_refund_day on pay.sale_refund (merchant_id, created_at);
-- The same two questions for card payments: what came in on a day, and what went back.
create index intent_captured on pay.payment_intent (merchant_id, captured_at) where captured_at is not null;
create index refund_day on pay.refund (merchant_id, completed_at) where status = 'SUCCEEDED';

-- Photos of products, which anybody may see, and of transfer slips, which only the shop may see.
create table pay.picture (
    id           uuid primary key,
    merchant_id  uuid not null references pay.merchant (id),
    sale_id      uuid references pay.sale (id),
    content_type text not null check (content_type in ('image/jpeg', 'image/png', 'image/webp')),
    content      bytea not null check (length(content) between 1 and 600000),
    created_by   text not null,
    created_at   timestamptz not null default clock_timestamp()
);
create unique index picture_slip on pay.picture (sale_id) where sale_id is not null;
create index picture_shop on pay.picture (merchant_id, sale_id);

-- People of a shop who sign in with a name and a password. Staff of the platform never do, see ADR 0009.
create table pay.shop_user (
    id            uuid primary key,
    merchant_id   uuid not null references pay.merchant (id),
    login         text not null unique check (login ~ '^[a-z0-9][a-z0-9._@+-]{2,59}$'),
    name          text not null check (length(name) between 1 and 60),
    role          text not null check (role in ('merchant', 'cashier')),
    password_hash text not null,
    created_at    timestamptz not null default now(),
    disabled_at   timestamptz
);
create index shop_user_merchant on pay.shop_user (merchant_id);
create table pay.shop_session (
    id           uuid primary key,
    token_hash   bytea not null unique,
    user_id      uuid not null references pay.shop_user (id),
    created_at   timestamptz not null default now(),
    last_seen_at timestamptz not null default now(),
    expires_at   timestamptz not null,
    ended_at     timestamptz
);
create index shop_session_open on pay.shop_session (user_id) where ended_at is null;
-- Wrong passwords, counted for a name and the address they came from together. By the name alone, whoever knows it could lock its owner out.
-- Names that do not exist are counted as well, or the answer would tell which ones do. Forgotten after a day.
create table pay.sign_in_failure (
    login        text not null check (length(login) <= 60),
    address      text not null check (length(address) <= 60),
    failures     int not null default 1,
    locked_until timestamptz,
    last_at      timestamptz not null default now(),
    primary key (login, address)
);
create index sign_in_failure_age on pay.sign_in_failure (last_at);

grant select, insert, update on pay.product, pay.sale_counter, pay.shop_user, pay.shop_session to pse_app;
grant select, insert, delete on pay.picture to pse_app;
grant delete on pay.shop_session to pse_app;
grant select, insert, update, delete on pay.sign_in_failure to pse_app;
-- What was sold and for how much never changes, and neither does a refund.
grant select, insert on pay.sale, pay.sale_line, pay.sale_refund, pay.drawer, pay.drawer_move to pse_app;
grant update (closing_minor, counted_minor, closed_by, closed_at, note) on pay.drawer to pse_app;
grant update (status, paid_at, paid_by, cash_received_minor, cancelled_at, refunded_minor) on pay.sale to pse_app;

-- A sale adds up from the moment it is committed, and lines are only written together with it.
create function pay.check_sale() returns trigger language plpgsql as $$
begin
    if (select s.amount_minor + s.discount_minor from pay.sale s where s.id = new.id) is distinct from
       (select sum(l.unit_minor * l.quantity)::bigint from pay.sale_line l where l.sale_id = new.id) then
        raise exception 'the lines of a sale must add up to it' using errcode = 'check_violation', constraint = 'sale_adds_up';
    end if;
    return null;
end $$;
create constraint trigger sale_adds_up after insert on pay.sale deferrable initially deferred for each row execute function pay.check_sale();
create function pay.guard_sale_line() returns trigger language plpgsql as $$
begin
    if exists (select 1 from added a join pay.sale s on s.id = a.sale_id where s.xmin::text <> (pg_current_xact_id()::xid)::text) then
        raise exception 'the lines of a sale are written together with it' using errcode = 'restrict_violation';
    end if;
    return null;
end $$;
create trigger sale_line_added after insert on pay.sale_line referencing new table as added for each statement execute function pay.guard_sale_line();

-- The checks of 0010 are about our own books. These three are about what shops wrote down themselves.
alter function ops.verify_invariants() rename to verify_books;
create function ops.verify_invariants() returns table (check_name text, violations bigint, sample text) language sql stable as $$
    select * from ops.verify_books()
    union all select 'sale_equals_lines', count(*), min(s.id::text) from pay.sale s
        left join (select sale_id, sum(unit_minor * quantity) as total from pay.sale_line group by sale_id) l on l.sale_id = s.id
        left join pay.payment_intent i on i.id = s.payment_id
        where s.amount_minor + s.discount_minor is distinct from l.total or (i.id is not null and i.amount_minor <> s.amount_minor)
    union all select 'direct_refunds_agree', count(*), min(s.id::text) from pay.sale s
        left join (select sale_id, sum(amount_minor) as total from pay.sale_refund group by sale_id) r on r.sale_id = s.id
        where s.refunded_minor <> coalesce(r.total, 0)
    union all select 'drawer_adds_up', count(*), min(d.id::text) from pay.drawer d
        where d.closed_at is not null and d.closing_minor <> d.opening_minor + coalesce((select sum(amount_minor) from pay.sale where drawer_id = d.id), 0)
            - coalesce((select sum(amount_minor) from pay.sale_refund where drawer_id = d.id), 0) + coalesce((select sum(amount_minor) from pay.drawer_move where drawer_id = d.id), 0)
    order by 1
$$;
revoke execute on function ops.verify_invariants() from public;
grant execute on function ops.verify_invariants() to pse_app;
