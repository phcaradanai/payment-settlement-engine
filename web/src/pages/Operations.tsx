import { useEffect, useRef, useState } from 'react';
import { call, get, post, type ApiKey, type Attempt, type AuditEntry, type Delivery, type LedgerStatus, type Merchant, type StaffMember, type WebhookEvent } from '../api';
import { many, t, tx, type Text } from '../i18n';
import { useShared } from '../shared';
import { useFocus } from '../stage';
import { Choice, Empty, Link, Load, ReasonForm, Say, Status, Table, View, clock, money, parseMoney, short, time, useAction, useFilter, useLive, useLocation, useMore, useRole, useSite, words } from '../ui';

const age = (s: number) => (s < 90 ? t('{n} s', { n: Math.round(s) }) : s < 5400 ? t('{n} min', { n: Math.round(s / 60) }) : t('{n} h', { n: Math.round(s / 3600) }));

const rejected = 'CONFLICT,UNMATCHED';

export function OperationsPage() {
  const operator = useRole('operator');
  const { summary } = useShared();
  const site = useSite();
  useFocus();
  const attempts = useLive(() => get<Attempt[]>('/v1/admin/ops/attempts'), [], 2000);
  const [sent, setSent] = useFilter('notifications');
  const [received, setReceived] = useFilter('events');
  const deliveries = useLive(() => get<Delivery[]>(`/v1/admin/ops/deliveries${sent && `?status=${sent}`}`), [sent], 3000, true);
  const events = useLive(() => get<WebhookEvent[]>(`/v1/admin/ops/webhooks${received && `?status=${received}`}`), [received], 3000, true);
  const [outcome, setOutcome] = useFilter('audit');
  const [entries, more] = useMore(60);
  const audit = useLive(() => get<AuditEntry[]>(`/v1/admin/ops/audit?limit=${entries}${outcome && `&outcome=${outcome}`}`), [entries, outcome], 4000, true);
  const checks = useLive(() => get<LedgerStatus>('/v1/admin/ledger/status'), [], 15_000);
  const { busy, run, note } = useAction();
  const check = useAction();
  const s = summary.data;
  // Each number leads to the place where someone can do something about it. The broker's backlog has none: it clears by itself.
  const attention: [label: Text, n: number, oldest: string, to: string][] = s ? [
    ['Provider calls without an answer', s.unresolved_attempts, s.unresolved_attempts ? age(s.oldest_unresolved_seconds) : '', '/operations#unresolved'], ['Calls stuck for too long', s.stuck_attempts, '', '/operations#unresolved'],
    ['Settlements waiting for approval', s.settlements_awaiting_approval, '', '/settlement'], ['Payouts not confirmed', s.settlements_unresolved, '', '/settlement'], ['Open reconciliation cases', s.open_cases, '', '/reconciliation'],
    ['Events waiting for the broker', s.outbox_backlog, s.outbox_backlog ? age(s.outbox_oldest_seconds) : '', ''], ['Provider events that contradict us', s.webhooks_rejected, '', `/operations?events=${rejected}#events`], ['Notifications that gave up', s.deliveries_dead, '', '/operations?notifications=DEAD#notifications'],
    // Rare, so they only take up room when there is something to say.
    ...[['Payouts waiting for money in the bank', s.settlements_unfunded, '', '/settlement'], ['Backup is not receiving', s.backup_receiving === false ? 1 : 0, '', '']].filter(([, n]) => n) as typeof attention,
  ] : [];
  const some = attention.filter(([, n]) => n > 0).length;
  const parts: [string, string][] = [['unresolved', t('Calls')], ['notifications', t('Notifications')], ['events', t('Events')], ['merchants', t('Merchants')], ...(site.single_sign_on ? [['staff', t('Staff')] as [string, string]] : []), ['checks', t('Checks')], ['audit', t('Audit trail')]];
  // One subject at a time. The address names it, so a number above leads straight to its rows.
  const { hash, query } = useLocation(), open = parts.some(([to]) => to === hash) ? hash : 'unresolved';
  const filters = query.toString();
  const subjects = useRef<HTMLElement>(null);
  useEffect(() => { if (hash) subjects.current?.scrollIntoView(); }, [hash]);
  return (
    <>
      <div className="panel wide">
      <Say title={t('Operations')}>{s && (some === 0 ? t('Nothing needs you right now.') : many(some, 'One thing needs a look. Each number leads to what is behind it.', '{n} things need a look. Each number leads to what is behind it.'))}</Say>
      <section aria-labelledby="attention">
        <h2 id="attention" className="hidden">{t('Needs attention')}</h2>
        <Load state={summary}><ul className="attention">{attention.map(([label, n, oldest, to]) => { const what = n > 0 && to ? <Link to={to}>{t(label)}</Link> : t(label); return <li key={label} className={n ? 'some' : ''}><strong>{n}</strong><span>{oldest ? tx('{what}, oldest {age}', { what, age: oldest }) : what}</span></li>; })}</ul></Load>
      </section>
      <nav ref={subjects} className="subjects" aria-label={t('Subjects')}>{parts.map(([to, name]) => <Link key={to} to={`/operations${filters && `?${filters}`}#${to}`} current={to === open}>{name}</Link>)}</nav>
      {open === 'unresolved' && <section aria-labelledby="unresolved">
        <h2 id="unresolved">{t('Provider calls without an answer')}</h2>
        <Load state={attempts}>{attempts.data?.length === 0 ? <Empty>{t('Every call has a final outcome.')}</Empty> : (
          <Table label={t('Unresolved provider calls')} minor={[4, 5, 6]} head={[t('Operation'), [t('Amount'), 'num'], t('Outcome'), t('Sent'), [t('Checked'), 'num'], t('Next check'), '']}>
            {attempts.data?.map(a => <tr key={a.id}><td>{words(a.operation)}</td><td className="num">{money(a.amount_minor)}</td><td><Status value={a.status} /></td><td>{time(a.created_at)}</td><td className="num">{a.checks}</td><td>{time(a.next_check_at)}</td><td>{a.intent_id ? <Link to={`/payments/${a.intent_id}`}>{t('Payment')}</Link> : <Link to={`/settlement/${a.batch_id}`}>{t('Settlement')}</Link>}</td></tr>)}
          </Table>)}</Load>
      </section>}
      {open === 'notifications' && <section aria-labelledby="notifications">
        <h2 id="notifications">{t('Merchant notifications')}</h2>
        <Choice label={t('Notifications to show')} value={sent} onChange={setSent} options={[['', t('Everything')], ['PENDING', t('Still trying')], ['DELIVERED', t('Delivered')], ['DEAD', t('Gave up')]]} />
        {operator && sent === 'DEAD' && s && s.deliveries_dead > 1 && <p className="row"><button disabled={busy} onClick={() => void run(async () => { const r = await post<{ queued: number }>('/v1/admin/ops/deliveries/replay'); await Promise.all([deliveries.refresh(), summary.refresh()]); return t('{n} queued again. Any that fail will come back here.', { n: r.queued }); })}>{t('Send all {n} again', { n: s.deliveries_dead })}</button></p>}
        {note}
        <Load state={deliveries}>{deliveries.data?.length === 0 ? <Empty>{sent ? t('None right now.') : t('No notification has been sent yet.')}</Empty> : (
          <Table label={t('Merchant notifications')} minor={[1, 5, 6]} head={[t('Created'), t('Merchant'), t('Event'), t('State'), [t('Tries'), 'num'], t('Last answer'), '']}>
            {deliveries.data?.slice(0, 30).map(d => <tr key={d.id}><td>{time(d.created_at)}</td><td>{d.merchant_name}</td><td>{words(d.event_type.replace('.', ' '))}</td><td><Status value={d.status} /></td><td className="num">{d.tries}</td><td>{d.last_status ? `HTTP ${d.last_status}` : d.last_error && words(d.last_error)}</td>
              <td>{operator && d.status === 'DEAD' && <button className="plain" disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/ops/deliveries/${d.id}/replay`); await deliveries.refresh(); return t('Queued again.'); })}>{t('Send again')}</button>}</td></tr>)}
          </Table>)}
          {(deliveries.data?.length ?? 0) > 30 && <p className="caption">{t('The newest {n} are shown.', { n: 30 })}</p>}</Load>
      </section>}
      {open === 'events' && <section aria-labelledby="events">
        <h2 id="events">{t('Provider events')}</h2>
        <Choice label={t('Events to show')} value={received} onChange={setReceived} options={[['', t('Everything')], ['RECEIVED', t('Not handled yet')], [rejected, t('Contradicting or unknown')]]} />
        <Load state={events}>{events.data?.length === 0 ? <Empty>{received ? t('None right now.') : t('The provider has not sent anything yet.')}</Empty> : (
          <Table label={t('Provider events')} minor={[4, 6]} head={[t('Received'), t('Operation'), t('State'), [t('Times received'), 'num'], t('What happened'), t('Reference')]}>
            {events.data?.slice(0, 30).map(e => <tr key={e.event_id}><td>{time(e.received_at)}</td><td>{e.kind && words(e.kind)}</td><td><Status value={e.status} /></td><td className="num">{e.deliveries}</td><td>{e.note}</td><td title={e.external_id ?? ''}>{e.external_id && short(e.external_id)}</td></tr>)}
          </Table>)}
          {(events.data?.length ?? 0) > 30 && <p className="caption">{t('The newest {n} are shown.', { n: 30 })}</p>}</Load>
      </section>}
      {open === 'merchants' && <Merchants />}
      {open === 'staff' && <StaffList />}
      {open === 'checks' && <section aria-labelledby="checks">
        <div className="title"><h2 id="checks">{t('Ledger checks')}</h2><button className="plain" disabled={check.busy} onClick={() => void check.run(async () => { await get('/v1/admin/ledger/verify'); await checks.refresh(); return t('Checked again.'); })}>{t('Check again now')}</button></div>
        {check.note}
        <Load state={checks}><p>{t('Every rule is checked against the raw journals. Last checked at {time}.', { time: checks.data ? clock(checks.data.checked_at) : '' })}</p><ul className="checks">{checks.data?.checks.map(c => <li key={c.check} className={c.violations ? 'bad' : ''}>{c.violations > 0 ? t('{check}: {n} rows, for example {sample}', { check: words(c.check), n: c.violations, sample: String(c.sample) }) : words(c.check)}</li>)}</ul></Load>
      </section>}
      {open === 'audit' && <section aria-labelledby="audit">
        <h2 id="audit">{t('Audit trail')}</h2>
        <Choice label={t('Entries to show')} value={outcome} onChange={setOutcome} options={[['', t('Everything')], ['DENIED', t('Refused only')]]} />
        <Load state={audit}>
          <Table label={t('Audit trail')} minor={[4, 6]} head={[t('When'), t('Who'), t('Did what'), t('To'), t('Result'), t('Reason')]}>
            {audit.data?.map(a => <tr key={a.id}><td>{time(a.at)}</td><td>{a.actor}</td><td>{words(a.action.replace('.', ' '))}</td><td title={a.resource}>{a.resource.length > 34 ? `${a.resource.slice(0, a.resource.indexOf(':') + 1)}${short(a.resource)}` : a.resource}</td><td><Status value={a.outcome} /></td><td>{a.reason}</td></tr>)}
          </Table>
          {more(audit.data?.length)}
        </Load>
      </section>}
      </div>
      <View />
    </>
  );
}

/** Everyone who signed in with a company account. Their role is given there; here they can only be locked out, at once. */
function StaffList() {
  const approver = useRole('approver');
  const staff = useLive(() => get<StaffMember[]>('/v1/admin/staff'), [], 5000);
  const change = (s: StaffMember, what: 'disable' | 'enable') => async (reason: string) => { await post(`/v1/admin/staff/${s.id}/${what}`, { reason }); };
  return (
    <section aria-labelledby="staff">
      <h2 id="staff">{t('Staff')}</h2>
      <p>{t("Roles are given in the company's own directory. Locking someone out here ends their sessions at once.")}</p>
      <Load state={staff}>{staff.data?.length === 0 ? <Empty>{t('Nobody has signed in with a company account yet.')}</Empty> : (
        <Table label={t('Staff')} minor={[3]} head={[t('Name'), t('Last signed in'), [t('Open sessions'), 'num'], t('State'), '']}>
          {staff.data?.map(s => <tr key={s.id}><td>{s.name}</td><td>{time(s.last_sign_in_at)}</td><td className="num">{s.open_sessions}</td><td>{s.disabled_at ? t('Locked out {time}', { time: time(s.disabled_at) }) : t('Active')}</td>
            <td>{approver && (s.disabled_at ? <ReasonForm label={t('Let in again')} onDone={staff.refresh} action={change(s, 'enable')} /> : <ReasonForm label={t('Lock out')} danger onDone={staff.refresh} action={change(s, 'disable')} />)}</td></tr>)}
        </Table>)}</Load>
    </section>
  );
}

/** How much of our own money we put up when a merchant refunds something they have already been paid for. */
function Debt({ m, onDone }: { m: Merchant; onDone: () => Promise<void> }) {
  const approver = useRole('approver');
  const [limit, setLimit] = useState((m.receivable_limit_minor / 100).toFixed(2));
  const [reason, setReason] = useState('');
  const { busy, run, note } = useAction();
  const save = () => run(async () => {
    const minor = /^\s*0+(\.0{1,2})?\s*$/.test(limit) ? 0 : parseMoney(limit);
    if (minor === null) throw new Error(t('Enter an amount such as 500.00, or 0 for none.'));
    await call('PUT', `/v1/admin/merchants/${m.id}/receivable-limit`, { limit_minor: minor, reason });
    setReason('');
    await onDone();
    return t('The new limit applies from now on.');
  });
  return (
    <>
      <dl className="facts">
        <div><dt>{t('We owe them')}</dt><dd>{money(m.payable_minor)}</dd></div>
        <div><dt>{t('They owe us')}</dt><dd>{money(m.receivable_minor)}</dd></div>
        <div><dt>{t('May owe us at most')}</dt><dd>{money(m.receivable_limit_minor)}</dd></div>
      </dl>
      <p className="caption">{t('A refund of money that has been paid out comes from us first and is taken from the next payout. Beyond this limit such a refund is refused.')}</p>
      {approver && (
        <form className="fields uneven" onSubmit={e => { e.preventDefault(); void save(); }}>
          <label>{t('Limit in baht')}<input inputMode="decimal" required value={limit} onChange={e => setLimit(e.target.value)} /></label>
          <label>{t('Reason')}<input required minLength={5} maxLength={500} value={reason} onChange={e => setReason(e.target.value)} /></label>
          <button className="half" disabled={busy}>{t('Change the limit')}</button>
        </form>
      )}
      {note}
    </>
  );
}

function Merchants() {
  const operator = useRole('operator');
  const [merchant, setMerchant] = useState('');
  const [issued, setIssued] = useState('');
  const merchants = useLive(() => get<Merchant[]>('/v1/admin/merchants'), [], 30_000);
  const keys = useLive(async () => (merchant ? get<ApiKey[]>(`/v1/admin/merchants/${merchant}/api-keys`) : []), [merchant], 5000);
  const { busy, run, note } = useAction();
  const chosen = merchants.data?.find(m => m.id === merchant);
  const state = (k: ApiKey) => (k.revoked_at ? t('Revoked {time}', { time: time(k.revoked_at) }) : k.expires_at ? t(new Date(k.expires_at) < new Date() ? 'Expired {time}' : 'Expires {time}', { time: time(k.expires_at) }) : t('Active'));
  return (
    <section aria-labelledby="merchants">
      <h2 id="merchants">{t('Merchants')}</h2>
      <div className="fields">
        <label>{t('Merchant')}<select value={merchant} onChange={e => { setMerchant(e.target.value); setIssued(''); }}><option value="">{t('Choose a merchant')}</option>{merchants.data?.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select></label>
      </div>
      {chosen && <Debt key={chosen.id} m={chosen} onDone={merchants.refresh} />}
      {merchant && <h3>{t('API keys')}</h3>}
      <div className="fields">
        {operator && merchant && <button className="half" disabled={busy} onClick={() => void run(async () => { setIssued((await post<{ token: string }>(`/v1/admin/merchants/${merchant}/api-keys`)).token); await keys.refresh(); return t('New key issued. The old ones stop working in an hour.'); })}>{t('Issue new key')}</button>}
      </div>
      {issued && <p className="issued"><span>{t('Copy it now, it is not shown again.')}</span><code>{issued}</code></p>}
      {note}
      {merchant && (keys.data?.length ?? 0) > 0 && (
        <Table label={t('API keys')} minor={[2]} head={[t('Key'), t('Created'), t('State'), '']}>
          {keys.data!.map(k => <tr key={k.id}><td>pse_{k.prefix}_…</td><td>{time(k.created_at)}</td><td>{state(k)}</td><td>{operator && !k.revoked_at && <ReasonForm label={t('Revoke now')} danger onDone={keys.refresh} action={async reason => { await post(`/v1/admin/api-keys/${k.id}/revoke`, { reason }); }} />}</td></tr>)}
        </Table>
      )}
    </section>
  );
}
