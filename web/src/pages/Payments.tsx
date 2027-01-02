import { useContext, useEffect, useState, type ReactNode } from 'react';
import { ApiError, get, post, type Journal, type Merchant, type Page, type Payment, type PaymentDetail, type Product } from '../api';
import { language, many, t, type Text } from '../i18n';
import { icons } from '../icons';
import { useShared } from '../shared';
import { nobodysMoney, pilesOfPayment, setStage, useFocus } from '../stage';
import { ShopContext } from '../shop/till';
import { Choice, Empty, Item, Items, Link, Load, Say, SessionContext, Status, Steps, Top, View, checked, forgetKey, go, keyFor, money, parseMoney, short, stateName, time, useAction, useFilter, useLive, useMore, useRole, useSite, words, type StepState, when } from '../ui';
import { Journals } from './Journals';

const scenarios: [string, Text][] = [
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
  const shop = useContext(SessionContext).name, category = useContext(ShopContext)?.shop.category;
  useFocus(merchant ? `name-${shop.replaceAll(' ', '-')}` : 'provider');
  useEffect(() => { if (merchant && !id) setStage({ piles: pilesOfPayment(nobodysMoney, { key: 'mine', name: shop, category }, false), most: 0, about: '' }); }, [merchant, id, shop, category, language()]);
  return (
    <>
      <div className="panel">
        <Say title={t('Payments')} action={!!waiting && <Link to="/operations#unresolved">{t('Look at what is waiting')}</Link>}>
          {merchant ? t('Take a payment, refund it, and see how far its money has come.')
            : waiting === undefined ? undefined : waiting === 0 ? t('The provider has answered every call.') : many(waiting, 'One call is still without an answer from the provider or the bank.', '{n} calls are still without an answer from the provider or the bank.', { n: waiting })}
        </Say>
        {merchant && <Checkout onDone={list.refresh} />}
        <section aria-labelledby="list">
          <h2 id="list">{merchant ? t('Your payments') : t('All payments')}</h2>
          <label className="search"><span className="hidden">{t('Order starts with')}</span>{icons.search}<input type="search" placeholder={t('Order starts with')} value={search} maxLength={100} onChange={e => setSearch(e.target.value)} /></label>
          <Choice label={t('State')} value={status} onChange={setStatus} options={[['', t('Everything')], ...['CREATED', 'AUTHORIZED', 'CAPTURED', 'CAPTURE_PENDING', 'AUTH_PENDING', 'VOID_PENDING', 'VOIDED', 'FAILED'].map((s): [string, string] => [s, stateName(s)])]} />
          <Load state={list}>
            {list.data?.items.length === 0 ? <Empty>{status || search ? <>{t('No payments match.')} <button className="link" onClick={() => go(location.pathname)}>{t('Show all of them')}</button></> : merchant ? t('No payments here yet. Create one above.') : t('No payments yet. A merchant has to create one.')}</Empty> : (
              <Items label={t('Payments')}>
                {list.data?.items.map(p => (
                  <Item key={p.id} to={`/payments/${p.id}${filters}`} current={p.id === id} mark={p.status} place={merchant ? undefined : `m-${p.merchant_id}`} name={p.reference} note={<>{!merchant && nameOf(p.merchant_id) && `${nameOf(p.merchant_id)}, `}{when(p.created_at)}</>}
                    end={<><span className="amount">{money(p.amount_minor)}</span><Status value={p.status} label={p.refunded_minor > 0 ? t('{amount} refunded', { amount: money(p.refunded_minor) }) : undefined} /></>} />
                ))}
              </Items>
            )}
            {more(list.data?.items.length, t('Search by order to find older ones.'))}
          </Load>
        </section>
      </div>
      {id && <Detail key={id} id={id} base={base} merchant={merchant} nameOf={nameOf} onChange={list.refresh} />}
      <View />
    </>
  );
}

/** The merchant's share of what was refunded after it had been paid out. */
const lateNet = (d: PaymentDetail) => d.refunds.filter(r => r.after_payout && r.status === 'SUCCEEDED').reduce((n, r) => n + r.amount_minor - r.fee_reversal_minor, 0);

/** Where the money is, which is what everyone who opens a payment wants to know. */
function Way({ d, staff }: { d: PaymentDetail; staff: boolean }) {
  const { payment: p, payout } = d, late = lateNet(d);
  const steps = (...states: StepState[]) => [words('CREATED'), words('AUTHORIZED'), words('CAPTURED'), t('Arrived'), t('Paid out')].map((name, i): [string, StepState] => [name, states[i] ?? 'ahead']);
  const say = (marks: [string, StepState][], text: ReactNode) => <Steps label={t('How far the money has come')} steps={marks}>{text}</Steps>;
  const authorized = p.authorized_minor > 0;
  switch (p.status) {
    case 'CREATED': return say(steps('now'), t('Nothing is reserved yet. Authorizing asks the provider to hold the amount on the card.'));
    case 'AUTH_PENDING': return say(steps('done', 'busy'), t('The provider is being asked to hold the amount.'));
    case 'AUTHORIZED': return say(steps('done', 'now'), t('The amount is held on the card. Capturing takes it.'));
    case 'CAPTURE_PENDING': return say(steps('done', 'done', 'busy'), t('The capture was sent once and will not be sent again. We keep asking until there is an answer.'));
    case 'VOID_PENDING': return say(authorized ? steps('done', 'done', 'busy') : steps('done', 'busy'), t('The provider is being asked to let go of the amount.'));
    case 'VOIDED': return say(authorized ? steps('done', 'done', 'stopped') : steps('done', 'stopped'), t('Voided before any money moved.'));
    case 'FAILED': return say(authorized ? steps('done', 'done', 'stopped') : steps('done', 'stopped'), t('It ended here. No money moved.'));
  }
  if (payout?.status === 'PAID') return say(steps('done', 'done', 'done', 'done', 'now'), <>{t('Paid out on {time}.', { time: time(payout.completed_at) })} {late > 0 && `${t('{amount} was refunded after that and is taken from a later payout.', { amount: money(late) })} `}{staff && <Link to={`/settlement/${payout.batch_id}`}>{t('Open settlement')}</Link>}</>);
  if (!p.provider_settled_at) return say(steps('done', 'done', 'now'), t("The provider holds the money. It can be paid out once the provider's statement confirms it."));
  const arrived = t('The money for this payment arrived. Booked on {time}.', { time: time(p.provider_settled_at) });
  if (!payout) return say(steps('done', 'done', 'done', 'now'), `${arrived} ${p.merchant_net_minor > 0 ? t('It can go into the next settlement.') : t('Nothing is left to pay out.')}`);
  return say(steps('done', 'done', 'done', 'done', 'busy'), <>{payout.status === 'OPEN' ? t('It is in a settlement that someone still has to approve.') : t('The payout is on its way to the bank.')} {staff && <Link to={`/settlement/${payout.batch_id}`}>{t('Open settlement')}</Link>}</>);
}

function Checkout({ onDone }: { onDone: () => void }) {
  const goods = useLive(() => get<Product[]>('/v1/shop/products'), [], 60_000);
  const [reference, setReference] = useState('');
  const [amount, setAmount] = useState('');
  const [scenario, setScenario] = useState('');
  const { sandbox } = useSite();
  const { busy, run, note } = useAction();
  const submit = () => run(async () => {
    const minor = parseMoney(amount);
    if (!minor) throw new Error(t('Enter an amount such as 250 or 99.50.'));
    const intention = `create:${reference}:${minor}:${scenario}`;
    const p = await post<Payment>('/v1/payment-intents', { reference, amount_minor: minor, currency: 'THB', sandbox_scenario: scenario || null }, keyFor(intention));
    forgetKey(intention); // Answered: the same order entered again is a new payment.
    setReference(''); setAmount('');
    onDone();
    go(`/payments/${p.id}`);
  });
  return (
    <section aria-labelledby="new">
      <h2 id="new">{t('New payment')}</h2>
      <form className="fields" onSubmit={e => { e.preventDefault(); void submit(); }}>
        <label className="price full">{t('Amount in baht')}<input required inputMode="decimal" placeholder="0.00" value={amount} onChange={e => setAmount(e.target.value)} /></label>
        {!!goods.data?.length && <div className="menu full">{goods.data.slice(0, 3).map(g => <button key={g.id} type="button" className="plain" onClick={() => { setReference(g.name); setAmount((g.price_minor / 100).toFixed(2)); }}>{g.name} <span>{money(g.price_minor)}</span></button>)}</div>}
        <label>{t('Order reference')}<input required maxLength={100} placeholder={t('Table 4, lunch')} value={reference} onChange={e => setReference(e.target.value)} /></label>
        {sandbox && <label>{t('The simulated provider should')}<select value={scenario} onChange={e => setScenario(e.target.value)}>{scenarios.map(([v, text]) => <option key={v} value={v}>{t(text)}</option>)}</select></label>}
        <button className="large" disabled={busy}>{t('Create payment')}</button>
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
  const shop = useContext(SessionContext).name, category = useContext(ShopContext)?.shop.category;
  useFocus(!merchant && d ? `m-${d.payment.merchant_id}` : undefined);
  // A merchant may not read the ledger. The town shows them this payment alone.
  const mine = merchant && d ? pilesOfPayment(d.payment, { key: 'mine', name: shop, category }, d.payout?.status === 'PAID', lateNet(d)) : undefined;
  useEffect(() => { if (mine) setStage({ piles: mine, most: d!.payment.amount_minor, about: d!.payment.id }); }, [JSON.stringify(mine)]); // eslint-disable-line
  if (!d) return <section className="panel detail"><Load state={state}>{null}</Load></section>;
  const p = d.payment;
  const paidOut = d.payout?.status === 'PAID';
  const left = p.captured_minor - p.refunded_minor - p.refund_pending_minor;
  const act = (action: string, done: string, body: unknown = {}, detail = '') => run(async () => {
    // Tied to the payment's version: a double click repeats, a new decision after a change is new.
    const intention = `${id}:${action}:${detail}:${p.version}`;
    try {
      const r = await post<{ status: string; last_error?: string | null }>(`/v1/payment-intents/${id}/${action}`, body, keyFor(intention));
      await state.refresh();
      onChange();
      if (r.status.endsWith('PENDING')) return t('The provider has not confirmed yet. This page updates by itself.');
      return r.status === 'FAILED' || r.last_error ? t('The provider declined.') : done;
    } catch (e) { if (e instanceof ApiError && e.status >= 400 && e.status < 500) forgetKey(intention); throw e; }
  });
  return (
    <section aria-labelledby="detail" className="panel detail">
      <Top id="detail" name={p.reference} to={`/payments${location.search}`} back={t('Close')} />
      <div className="headline"><span className="big">{money(p.captured_minor || p.amount_minor)}<small>{t('baht')}</small></span>
        <div className="row"><span className="pill"><Status value={p.status} /></span>{p.refund_status !== 'NONE' && <span className="pill">{words(p.refund_status)}</span>}<span className="caption">{!merchant && nameOf(p.merchant_id) && `${nameOf(p.merchant_id)}, `}{time(p.created_at)}</span></div>
      </div>
      {p.last_error && <p className="note bad">{words(p.last_error)}</p>}
      <Way d={d} staff={!merchant} />
      {merchant && (
        <div className="row actions">
          {p.status === 'CREATED' && <button className="large" disabled={busy} onClick={() => void act('authorize', t('Authorized.'))}>{t('Authorize')}</button>}
          {p.status === 'AUTHORIZED' && <button className="large" disabled={busy} onClick={() => void act('capture', t('Captured.'))}>{t('Capture {amount}', { amount: money(p.authorized_minor) })}</button>}
          {(p.status === 'CREATED' || p.status === 'AUTHORIZED') && <button className="plain large" disabled={busy} onClick={() => void act('void', t('Voided.'))}>{t('Void')}</button>}
          {p.status === 'CAPTURED' && left > 0 && d.payout && <p className="caption">{paidOut ? t('You already have this money. A refund is taken from your next payout.') : t('It cannot be refunded while it is in a settlement.')}</p>}
          {p.status === 'CAPTURED' && left > 0 && (!d.payout || paidOut) && (
            <form className="row" onSubmit={e => { e.preventDefault(); const amount = refund ? parseMoney(refund) : left; void (amount ? act('refunds', t('Refunded.'), { amount_minor: amount }, String(amount)).then(() => setRefund('')) : run(async () => { throw new Error(t('Enter an amount such as 20.00.')); })); }}>
              <label className="inline">{t('Refund')}<input inputMode="decimal" placeholder={money(left)} value={refund} onChange={e => setRefund(e.target.value)} aria-label={t('Refund amount in baht')} /></label><button className="large" disabled={busy}>{t('Refund')}</button>
            </form>
          )}
        </div>
      )}
      {note}
      {p.captured_minor > 0 && (
        <dl className="slip">
          <div><dt>{t('Captured')}</dt><dd>{money(p.captured_minor)}</dd></div>
          {p.refunded_minor > 0 && <div><dt>{t('Refunded')}</dt><dd>{money(-p.refunded_minor)}</dd></div>}
          <div><dt>{p.fee_reversed_minor > 0 ? t('Fee ({amount} returned)', { amount: money(p.fee_reversed_minor) }) : t('Fee')}</dt><dd>{money(-(p.fee_minor - p.fee_reversed_minor))}</dd></div>
          <div className="total"><dt>{merchant ? t('You receive') : t('Merchant receives')}</dt><dd>{money(p.merchant_net_minor)}</dd></div>
        </dl>
      )}
      {!merchant && (journals.data?.length ?? 0) > 0 && <section><h3>{t('Journals')}</h3><Journals rows={journals.data!} linked={false} /></section>}
      <section><h3>{t('Provider calls')}</h3>
      {d.attempts.length === 0 ? <Empty>{t('The provider has not been asked for anything yet.')}</Empty> : (
        <Items label={t('Provider calls')}>
          {d.attempts.map(a => <Item key={a.id} mark={a.status} name={words(a.operation)} note={<span title={a.external_id}>{time(a.created_at)}, {short(a.external_id)}</span>} end={<><span className="amount">{money(a.amount_minor)}</span><Status value={a.status} label={a.checks > 0 ? `${stateName(a.status)}, ${checked(a.checks)}` : undefined} /></>} />)}
        </Items>
      )}
      </section>
    </section>
  );
}
