-- ADR 0009. Staff sign in with the account of their company. We keep who they are and their open sessions, never a password.
create table pay.staff (
    id              uuid primary key,
    issuer          text not null,
    subject         text not null,
    -- Written into every record this person makes, and compared when somebody approves. So it never changes, also not when the person is renamed.
    name            text not null unique,
    created_at      timestamptz not null default now(),
    last_sign_in_at timestamptz not null default now(),
    disabled_at     timestamptz,
    unique (issuer, subject)
);
create function pay.guard_staff() returns trigger language plpgsql as $$
begin
    if tg_op = 'DELETE' or (new.id, new.issuer, new.subject, new.name) is distinct from (old.id, old.issuer, old.subject, old.name) then
        raise exception 'a staff member keeps their name' using errcode = 'restrict_violation';
    end if;
    return new;
end $$;
create trigger staff_guard before update or delete on pay.staff for each row execute function pay.guard_staff();

create table pay.staff_session (
    id           uuid primary key,
    token_hash   bytea not null unique,
    -- The ID token of this sign-in. It opens nothing. It proves to the sign-in service whose session to end, or that service would ask "do you want to sign out?" first.
    id_token     text,
    staff_id     uuid not null references pay.staff (id),
    role         text not null check (role in ('operator', 'approver', 'auditor')),
    created_at   timestamptz not null default now(),
    last_seen_at timestamptz not null default now(),
    expires_at   timestamptz not null,
    ended_at     timestamptz
);
create index staff_session_open on pay.staff_session (staff_id) where ended_at is null;

-- Keys that protect the few minutes between leaving for the sign-in page and coming back. Shared, so that any copy of the API can finish what another began.
create table ops.data_protection_key (name text primary key, xml text not null, created_at timestamptz not null default now());

grant select, insert, update on pay.staff, pay.staff_session to pse_app;
grant delete on pay.staff_session to pse_app;
grant select, insert on ops.data_protection_key to pse_app;
