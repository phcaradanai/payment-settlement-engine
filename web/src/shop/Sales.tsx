import { useEffect, useRef, useState } from 'react';
import { call, get, load, post, type Page, type Sale, type SaleDetail } from '../api';
import { many, t, words } from '../i18n';
import { icons } from '../icons';
import { Choice, Empty, Item, Items, Load, Say, Top, forgetKey, go, keyFor, money, parseMoney, useAction, useFilter, useLive, useMore, useRole, useSite, when, time } from '../ui';
import { Picture } from './Picture';
import { PaperWithTools, methodName, receiptNumber, receiptOf, othersCanOpen } from './Paper';
import { smaller } from './photo';
import { useShop } from './till';

/** How a sale stands, in the words of a shop. */
export function stateOf(s: Sale) {
  switch (s.state) {
    case 'PAID': return s.refunded_minor >= s.paid_minor ? t('Given back') : t('Paid');
    case 'OPEN': return s.method === 'PROMPTPAY' ? t('Transfer expected') : t('Not paid yet');
    case 'HELD': return t('Held on the card');
    case 'CHECKING': return t('Waiting for the card company');
    case 'CANCELLED': return t('Cancelled');
    default: return t('Card refused');
  }
}
const tone = (s: Sale) => (s.state === 'PAID' ? (s.refunded_minor >= s.paid_minor ? 'idle' : 'done') : s.state === 'FAILED' ? 'bad' : s.state === 'CANCELLED' ? 'idle' : 'wait');

export function SalesPage({ id }: { id?: string }) {
  const [state, setState] = useFilter('state');
  const [search, setSearch] = useFilter('find');
  const [limit, more] = useMore(40, 200);
  const list = useLive(() => get<Page<Sale>>(`/v1/shop/sales?limit=${limit}${state && `&state=${state}`}${search && `&search=${encodeURIComponent(search)}`}`), [state, search, limit], 3000, true);
  return (
    <>
      <div className="panel">
        <Say title={t('Receipts')}>{t('Every sale, newest first. Open one to print its receipt or to give money back.')}</Say>
        <section aria-label={t('Receipts')}>
          <label className="search"><span className="hidden">{t('Find by product or number')}</span>{icons.search}<input type="search" placeholder={t('Find by product or number')} value={search} maxLength={100} onChange={e => setSearch(e.target.value)} /></label>
          <Choice label={t('Show')} value={state} onChange={setState} options={[['', t('Everything')], ['OPEN', t('Not paid yet')], ['PAID', t('Paid')], ['CANCELLED', t('Cancelled')]]} />
          <Load state={list}>
            {list.data?.items.length === 0 ? <Empty>{state || search ? t('Nothing fits.') : t('Nothing sold yet. The first receipt appears here by itself.')}</Empty> : (
              <Items label={t('Receipts')}>{list.data?.items.map(s => (
                <Item key={s.id} to={`/sales/${s.id}${location.search}`} current={s.id === id} name={s.name} picture={<Picture of={s.picture} name={s.name} />} note={[when(s.created_at), s.number !== null && t('No. {number}', { number: receiptNumber(s.number) }), methodName(s.method)].filter(Boolean).join(', ')}
                  end={<><span className="amount">{money(s.amount_minor)}</span><span className={`status ${tone(s)}`}>{s.state === 'PAID' && s.refunded_minor > 0 && s.refunded_minor < s.paid_minor ? t('{amount} given back', { amount: money(s.refunded_minor) }) : stateOf(s)}</span></>} />
              ))}</Items>
            )}
            {more(list.data?.items.length, t('Search to find older ones.'))}
          </Load>
        </section>
      </div>
      {id && <Detail key={id} id={id} onChange={list.refresh} />}
    </>
  );
}

function Detail({ id, onChange }: { id: string; onChange: () => Promise<void> }) {
  const { shop } = useShop();
  const { sandbox } = useSite();
  const owner = useRole('merchant');
  const state = useLive(() => get<SaleDetail>(`/v1/shop/sales/${id}`), [id], 2000);
  const { busy, run, note } = useAction();
  const [refund, setRefund] = useState<string>(), [reason, setReason] = useState(''), [way, setWay] = useState<string>();
  const seen = () => localStorage.setItem('pse-receipt-used', '1');
  useEffect(seen, []);
  const d = state.data;
  if (!d) return <section className="panel detail"><Load state={state}>{null}</Load></section>;
  const s = d.sale, left = s.paid_minor - s.refunded_minor - d.refunds.filter(r => r.status === 'PENDING').reduce((n, r) => n + r.amount_minor, 0);
  const act = (what: string, done: string, body: unknown = {}) => run(async () => {
    const intention = `${id}:${what}:${s.refunded_minor}:${JSON.stringify(body)}`;
    await post(`/v1/shop/sales/${id}/${what}`, body, keyFor(intention));
    forgetKey(intention);
    await Promise.all([state.refresh(), onChange()]);
    return done;
  });
  const amount = refund ? parseMoney(refund) : left;
  // The drawer has to know whether its cash went back. Most people give it back the way it came.
  const cash = (way ?? s.method) === 'CASH';
  return (
    <section aria-labelledby="detail" className="panel detail">
      <Top id="detail" name={s.name} to={`/sales${location.search}`} back={t('Close')} />
      <p className="standing"><span className="pill"><span className={`status ${tone(s)}`}>{stateOf(s)}</span></span> {s.sold_by && t('Sold by {name}', { name: s.sold_by })}</p>
      {s.last_error && <p className="note bad">{words(s.last_error)}</p>}
      <div className="row actions">
        {s.method === 'PROMPTPAY' && s.state === 'OPEN' && <button className="large" disabled={busy} onClick={() => void act('confirm', t('Paid'))}>{t('The money has arrived')}</button>}
        {s.method === 'CARD' && s.state === 'HELD' && <button className="large" disabled={busy} onClick={() => void act('charge', '')}>{t('Take the money')}</button>}
        {(s.state === 'OPEN' || s.state === 'HELD') && <button className="plain large" disabled={busy} onClick={() => void act('cancel', t('Cancelled'))}>{t('Cancel the sale')}</button>}
        {s.number === null && <button className="large" disabled={busy} onClick={() => void act('receipt', '')}>{t('Write a receipt')}</button>}
      </div>
      {note}
      {s.number !== null && <PaperWithTools of={receiptOf(d, shop, sandbox)} onUsed={seen} link={s.token && (sandbox || othersCanOpen) ? `${location.origin}/r/${s.token}` : undefined} />}
      {s.method === 'PROMPTPAY' && s.state !== 'CANCELLED' && <section><h3>{t('Transfer slip')}</h3>{s.has_slip ? <Slip id={id} /> : <p className="caption">{t('A photo of the slip helps when a customer asks weeks later. It is kept for 90 days.')}</p>}<div className="row"><AttachSlip sale={s} onDone={state.refresh} /></div></section>}
      {d.refunds.length > 0 && <section><h3>{t('Given back')}</h3><Items label={t('Given back')}>{d.refunds.map(r => <Item key={r.id} mark={r.status} name={r.reason ?? t('No reason noted')} note={[time(r.created_at), r.created_by].filter(Boolean).join(', ')} end={<span className="amount">{money(r.amount_minor)}</span>} />)}</Items></section>}
      {owner && s.state === 'PAID' && left > 0 && (
        <section><h3>{t('Give money back')}</h3>
          {refund === undefined ? <div className="row"><button className="plain" onClick={() => setRefund('')}>{t('Give money back')}</button></div> : (
            <form className="fields" onSubmit={e => { e.preventDefault(); if (amount) void act('refunds', t('Noted.'), { amount_minor: amount, reason: reason.trim() || null, ...(s.method !== 'CARD' && { from_drawer: cash }) }).then(() => { setRefund(undefined); setReason(''); }); }}>
              <p className="full caption">{s.method === 'CARD' ? t('It goes back to the card of the customer.') : t('Hand the money to the customer yourself. This notes it down, so that your figures stay right.')}</p>
              {s.method !== 'CARD' && <div className="full"><Choice label={t('How do you give it back?')} value={cash ? 'CASH' : 'BANK'} onChange={setWay} options={[['CASH', t('Cash from the drawer')], ['BANK', t('Transfer from my bank')]]} /></div>}
              <label>{t('Amount in baht')}<input autoFocus inputMode="decimal" placeholder={money(left)} value={refund} onChange={e => setRefund(e.target.value)} /></label>
              <label>{t('Why?')}<input value={reason} maxLength={200} placeholder={t('Too ripe')} onChange={e => setReason(e.target.value)} /></label>
              <button className="half" disabled={busy || !amount || amount > left}>{amount ? t('Give {amount} back', { amount: money(amount) }) : t('Give money back')}</button><button type="button" className="plain half" onClick={() => setRefund(undefined)}>{t('Keep as is')}</button>
            </form>
          )}
        </section>
      )}
      {d.payment && d.payment.attempts.length > 0 && <details><summary>{many(d.payment.attempts.length, 'One request to the card company', '{n} requests to the card company')}</summary><Items label={t('Requests to the card company')}>{d.payment.attempts.map(a => <Item key={a.id} mark={a.status} name={words(a.operation)} note={time(a.created_at)} end={<><span className="amount">{money(a.amount_minor)}</span><span className="caption">{words(a.status)}</span></>} />)}</Items>{owner && <p><button className="link" onClick={() => go(`/payments/${id}`)}>{t('Every step of this payment')}</button></p>}</details>}
    </section>
  );
}

function Slip({ id }: { id: string }) {
  const [src, setSrc] = useState('');
  useEffect(() => { void load(`/v1/shop/sales/${id}/slip`).then(blob => { const r = new FileReader(); r.onload = () => setSrc(String(r.result)); r.readAsDataURL(blob); }, () => {}); }, [id]);
  return src ? <img className="slip-photo" src={src} alt={t('Transfer slip')} /> : null;
}
/** Kept with the sale as a reminder. It proves nothing by itself, which is why it does not mark the sale as paid. */
export function AttachSlip({ sale, onDone }: { sale: Sale; onDone: () => Promise<void> }) {
  const file = useRef<HTMLInputElement>(null);
  const { busy, run, note } = useAction();
  return (
    <>
      <button className="plain" disabled={busy} onClick={() => file.current!.click()}>{icons.picture}{sale.has_slip ? t('Replace the slip') : t('Add a photo of the slip')}</button>
      <input ref={file} type="file" accept="image/*" hidden aria-label={t('Transfer slip')} onChange={e => { const f = e.target.files?.[0]; e.target.value = ''; if (f) void run(async () => { await call('PUT', `/v1/shop/sales/${sale.id}/slip`, await smaller(f, 1200)); await onDone(); return t('The slip is kept with the sale.'); }); }} />
      {note}
    </>
  );
}
