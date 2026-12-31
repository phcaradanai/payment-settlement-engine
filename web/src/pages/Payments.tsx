import { useContext, useEffect, useState, type ReactNode } from 'react';
import { ApiError, get, post, type Journal, type Merchant, type Page, type Payment, type PaymentDetail } from '../api';
import { useShared } from '../shared';
import { nobodysMoney, pilesOfPayment, setStage, useFocus } from '../stage';
import { Empty, Hero, Link, Load, Row, SessionContext, Status, Steps, Table, checked, forgetKey, go, keyFor, money, parseMoney, short, stateName, time, useAction, useFilter, useLive, useMore, useRole, words, type StepState } from '../ui';
import { Journals } from './Journals';

const scenarios: [string, string][] = [
  ['', 'answer normally'], ['authorize:decline', 'decline the authorization'], ['capture:decline', 'decline the capture'], ['refund:decline', 'decline refunds'],
  ['capture:timeout,capture:late_webhook', 'capture, but answer too late'], ['capture:lost,capture:no_webhook', 'capture, then drop the connection'],
  ['capture:pending', 'take a while to capture'], ['capture:duplicate_webhook', 'send every event three times'], ['refund:timeout,refund:late_webhook', 'refund, but answer too late'],
];

export function PaymentsPage({ id }: { id?: string }) {
  const merchant = useRole('merchant');
  const [status, setStatus] = useFilter('state');
  const [search, setSearch] = useFilter('order');
  const [limit, more] = useMore(60);
  const filters = location.search;
  const base = merchant ? '/v1/payment-intents' : '/v1/admin/payment-intents';
  const list = useLive(() => get<Page<Payment>>(`${base}?limit=${limit}${status && `&status=${status}`}${search && `&reference=${encodeURIComponent(search)}`}`), [status, search, limit], 2000, true);
  const merchants = useLive(async () => (merchant ? [] : get<Merchant[]>('/v1/admin/merchants')), [], 30_000);
  const nameOf = (m: string) => merchants.data?.find(x => x.id === m)?.name ?? '';
  const waiting = useShared().summary.data?.unresolved_attempts;
  const shop = useContext(SessionContext).name;
  useFocus(merchant ? `name-${shop.replaceAll(' ', '-')}` : 'provider');
  useEffect(() => { if (merchant && !id) setStage({ piles: pilesOfPayment(nobodysMoney, { key: 'mine', name: shop }, false), most: 0, about: '' }); }, [merchant, id, shop]);
  return (
    <>
      <Hero title="Payments" action={!!waiting && <Link to="/operations#unresolved">Look at what is waiting</Link>}>
        {merchant ? 'Take a payment, refund it, and see how far its money has come.'
          : waiting === undefined ? undefined : waiting === 0 ? 'The provider has answered every call.' : `${waiting === 1 ? 'One call is' : `${waiting} calls are`} still without an answer from the provider or the bank.`}
      </Hero>
      <div className={id ? 'split open' : 'split'}>
        {merchant && <Checkout onDone={list.refresh} />}
        <section aria-labelledby="list" className="sheet list">
          <div className="title"><h2 id="list">{merchant ? 'Your payments' : 'All payments'}</h2>
            <div className="row filters"><label className="inline">Order starts with<input type="search" value={search} maxLength={100} onChange={e => setSearch(e.target.value)} /></label>
            <label className="inline">Show<select value={status} onChange={e => setStatus(e.target.value)}><option value="">everything</option>{['CREATED', 'AUTH_PENDING', 'AUTHORIZED', 'CAPTURE_PENDING', 'CAPTURED', 'VOID_PENDING', 'VOIDED', 'FAILED'].map(s => <option key={s} value={s}>{stateName(s)}</option>)}</select></label></div>
          </div>
          <Load state={list}>
            {list.data?.items.length === 0 ? <Empty>{status || search ? <>No payments match. <button className="link" onClick={() => go(location.pathname)}>Show all of them</button></> : merchant ? 'No payments here yet. Create one above.' : 'No payments yet. A merchant has to create one.'}</Empty> : (
              <Table label="Payments" minor={id ? [] : merchant ? [3, 5] : [2, 4, 6]} head={id ? ['Order', ['Amount', 'num'], 'State'] : ['Order', ...(merchant ? [] : ['Merchant']), ['Amount', 'num'], ['Refunded', 'num'], 'State', 'Created']}>
                {list.data?.items.map(p => (
                  <Row key={p.id} to={`/payments/${p.id}${filters}`} className={p.id === id ? 'selected' : ''}>
                    <td><Link to={`/payments/${p.id}${filters}`} current={p.id === id}>{p.reference}</Link></td>
                    {!id && !merchant && <td>{nameOf(p.merchant_id)}</td>}
                    <td className="num">{money(p.amount_minor)}</td>
                    {!id && <td className="num">{p.refunded_minor > 0 && money(p.refunded_minor)}</td>}
                    <td><Status value={p.status} /></td>{!id && <td>{time(p.created_at)}</td>}
                  </Row>
                ))}
              </Table>
            )}
            {more(list.data?.items.length, 'Search by order to find older ones.')}
          </Load>
        </section>
        {id && <Detail key={id} id={id} base={base} merchant={merchant} nameOf={nameOf} onChange={list.refresh} />}
      </div>
    </>
  );
}

/** Where the money is, which is what everyone who opens a payment wants to know. */
function Way({ d: { payment: p, payout }, staff }: { d: PaymentDetail; staff: boolean }) {
  const steps = (...states: StepState[]) => (['Created', 'Authorized', 'Captured', 'Arrived', 'Paid out'] as const).map((name, i): [string, StepState] => [name, states[i] ?? 'ahead']);
  const say = (marks: [string, StepState][], text: ReactNode) => <Steps label="How far the money has come" steps={marks}>{text}</Steps>;
  const authorized = p.authorized_minor > 0;
  switch (p.status) {
    case 'CREATED': return say(steps('now'), 'Nothing is reserved yet. Authorizing asks the provider to hold the amount on the card.');
    case 'AUTH_PENDING': return say(steps('done', 'busy'), 'The provider is being asked to hold the amount.');
    case 'AUTHORIZED': return say(steps('done', 'now'), 'The amount is held on the card. Capturing takes it.');
    case 'CAPTURE_PENDING': return say(steps('done', 'done', 'busy'), 'The capture was sent once and will not be sent again. We keep asking until there is an answer.');
    case 'VOID_PENDING': return say(authorized ? steps('done', 'done', 'busy') : steps('done', 'busy'), 'The provider is being asked to let go of the amount.');
    case 'VOIDED': return say(authorized ? steps('done', 'done', 'stopped') : steps('done', 'stopped'), 'Voided before any money moved.');
    case 'FAILED': return say(authorized ? steps('done', 'done', 'stopped') : steps('done', 'stopped'), 'It ended here. No money moved.');
  }
  if (payout?.status === 'PAID') return say(steps('done', 'done', 'done', 'done', 'now'), <>Paid out on {time(payout.completed_at)}. {staff && <Link to={`/settlement/${payout.batch_id}`}>Open settlement</Link>}</>);
  if (!p.provider_settled_at) return say(steps('done', 'done', 'now'), "The provider holds the money. It can be paid out once the provider's statement confirms it.");
  const arrived = `The money for this payment arrived. Booked on ${time(p.provider_settled_at)}.`;
  if (!payout) return say(steps('done', 'done', 'done', 'now'), p.merchant_net_minor > 0 ? `${arrived} It can go into the next settlement.` : `${arrived} Nothing is left to pay out.`);
  return say(steps('done', 'done', 'done', 'done', 'busy'), <>{payout.status === 'OPEN' ? 'It is in a settlement that someone still has to approve.' : 'The payout is on its way to the bank.'} {staff && <Link to={`/settlement/${payout.batch_id}`}>Open settlement</Link>}</>);
}

function Checkout({ onDone }: { onDone: () => void }) {
  const [reference, setReference] = useState('');
  const [amount, setAmount] = useState('');
  const [scenario, setScenario] = useState('');
  const { busy, run, note } = useAction();
  const submit = () => run(async () => {
    const minor = parseMoney(amount);
    if (!minor) throw new Error('Enter an amount such as 250 or 99.50.');
    const intention = `create:${reference}:${minor}:${scenario}`;
    const p = await post<Payment>('/v1/payment-intents', { reference, amount_minor: minor, currency: 'THB', sandbox_scenario: scenario || null }, keyFor(intention));
    forgetKey(intention); // Answered: the same order entered again is a new payment.
    setReference(''); setAmount('');
    onDone();
    go(`/payments/${p.id}`);
  });
  return (
    <section aria-labelledby="new" className="sheet till">
      <h2 id="new">New payment</h2>
      <form className="fields" onSubmit={e => { e.preventDefault(); void submit(); }}>
        <label className="price">Amount in baht<input required inputMode="decimal" placeholder="0.00" value={amount} onChange={e => setAmount(e.target.value)} /></label>
        <label>Order reference<input required maxLength={100} placeholder="Table 4, lunch" value={reference} onChange={e => setReference(e.target.value)} /></label>
        <label>The simulated provider should<select value={scenario} onChange={e => setScenario(e.target.value)}>{scenarios.map(([v, t]) => <option key={v} value={v}>{t}</option>)}</select></label>
        <button disabled={busy}>Create payment</button>
      </form>
      {note}
    </section>
  );
}

function Detail({ id, base, merchant, nameOf, onChange }: { id: string; base: string; merchant: boolean; nameOf: (merchant: string) => string; onChange: () => void }) {
  const state = useLive(() => get<PaymentDetail>(`${base}/${id}`), [id], 1000);
  const journals = useLive(async () => (merchant ? [] : get<Journal[]>(`/v1/admin/ledger/journals?paymentId=${id}`)), [id], 2000);
  const [refund, setRefund] = useState('');
  const { busy, run, note } = useAction();
  const d = state.data;
  const shop = useContext(SessionContext).name;
  useFocus(!merchant && d ? `m-${d.payment.merchant_id}` : undefined);
  // A merchant may not read the ledger. The town shows them this payment alone.
  const mine = merchant && d ? pilesOfPayment(d.payment, { key: 'mine', name: shop }, d.payout?.status === 'PAID') : undefined;
  useEffect(() => { if (mine) setStage({ piles: mine, most: d!.payment.amount_minor, about: d!.payment.id }); }, [JSON.stringify(mine)]); // eslint-disable-line
  if (!d) return <section className="sheet detail"><Load state={state}>{null}</Load></section>;
  const p = d.payment;
  const left = p.captured_minor - p.refunded_minor - p.refund_pending_minor;
  const act = (action: string, done: string, body: unknown = {}, detail = '') => run(async () => {
    // Tied to the payment's version: a double click repeats, a new decision after a change is new.
    const intention = `${id}:${action}:${detail}:${p.version}`;
    try {
      const r = await post<{ status: string; last_error?: string | null }>(`/v1/payment-intents/${id}/${action}`, body, keyFor(intention));
      await state.refresh();
      onChange();
      if (r.status.endsWith('PENDING')) return 'The provider has not confirmed yet. This page updates by itself.';
      return r.status === 'FAILED' || r.last_error ? 'The provider declined.' : done;
    } catch (e) { if (e instanceof ApiError && e.status >= 400 && e.status < 500) forgetKey(intention); throw e; }
  });
  return (
    <section aria-labelledby="detail" className="sheet detail">
      <div className="title"><h2 id="detail">{p.reference}</h2><Link to={`/payments${location.search}`}>Close</Link></div>
      <p className="headline"><span className="amount">{money(p.captured_minor || p.amount_minor)}</span> baht <Status value={p.status} />{p.refund_status !== 'NONE' && <span className="status idle">{words(p.refund_status)}</span>}</p>
      <p className="caption">Created {time(p.created_at)}{!merchant && nameOf(p.merchant_id) && ` by ${nameOf(p.merchant_id)}`}</p>
      {p.last_error && <p className="note bad">{words(p.last_error)}</p>}
      <Way d={d} staff={!merchant} />
      {merchant && (
        <div className="row actions">
          {p.status === 'CREATED' && <button disabled={busy} onClick={() => void act('authorize', 'Authorized.')}>Authorize</button>}
          {p.status === 'AUTHORIZED' && <button disabled={busy} onClick={() => void act('capture', 'Captured.')}>Capture {money(p.authorized_minor)}</button>}
          {(p.status === 'CREATED' || p.status === 'AUTHORIZED') && <button className="plain" disabled={busy} onClick={() => void act('void', 'Voided.')}>Void</button>}
          {p.status === 'CAPTURED' && left > 0 && d.payout && <p className="caption">{d.payout.status === 'PAID' ? 'It can no longer be refunded here, because the money has been paid out to you.' : 'It cannot be refunded while it is in a settlement.'}</p>}
          {p.status === 'CAPTURED' && left > 0 && !d.payout && (
            <form className="row" onSubmit={e => { e.preventDefault(); const amount = refund ? parseMoney(refund) : left; void (amount ? act('refunds', 'Refunded.', { amount_minor: amount }, String(amount)).then(() => setRefund('')) : run(async () => { throw new Error('Enter an amount such as 20.00.'); })); }}>
              <label className="inline">Refund<input inputMode="decimal" placeholder={money(left)} value={refund} onChange={e => setRefund(e.target.value)} aria-label="Refund amount in baht" /></label><button disabled={busy}>Refund</button>
            </form>
          )}
        </div>
      )}
      {note}
      {p.captured_minor > 0 && (
        <dl className="slip">
          <div><dt>Captured</dt><dd>{money(p.captured_minor)}</dd></div>
          {p.refunded_minor > 0 && <div><dt>Refunded</dt><dd>{money(-p.refunded_minor)}</dd></div>}
          <div><dt>Fee {p.fee_reversed_minor > 0 && `(${money(p.fee_reversed_minor)} returned)`}</dt><dd>{money(-(p.fee_minor - p.fee_reversed_minor))}</dd></div>
          <div className="total"><dt>{merchant ? 'You receive' : 'Merchant receives'}</dt><dd>{money(p.merchant_net_minor)}</dd></div>
        </dl>
      )}
      {!merchant && (journals.data?.length ?? 0) > 0 && <><h3>Journals</h3><Journals rows={journals.data!} linked={false} /></>}
      <h3>Provider calls</h3>
      {d.attempts.length === 0 ? <Empty>The provider has not been asked for anything yet.</Empty> : (
        <Table label="Provider calls" minor={[4, 5]} head={['Operation', ['Amount', 'num'], 'Outcome', 'Sent', 'Reference']}>
          {d.attempts.map(a => <tr key={a.id}><td>{words(a.operation)}</td><td className="num">{money(a.amount_minor)}</td><td><Status value={a.status} />{a.checks > 0 && <span className="caption"> {checked(a.checks)}</span>}</td><td>{time(a.created_at)}</td><td title={a.external_id}>{short(a.external_id)}</td></tr>)}
        </Table>
      )}
    </section>
  );
}
