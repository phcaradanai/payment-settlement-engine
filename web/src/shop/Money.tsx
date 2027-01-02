import { useEffect, useState } from 'react';
import { get, load, type SalesDay, type SalesSummary, type ShopMoney, type ShopPayout } from '../api';
import { date, many, t, type Text } from '../i18n';
import { icons } from '../icons';
import { setStage } from '../stage';
import { Choice, Empty, Item, Items, Link, Load, Status, Table, money, time, useAction, useFilter, useLive, when } from '../ui';
import { Picture } from './Picture';
import { save } from './Paper';
import { useShop } from './till';

const ways: [key: 'cash_minor' | 'promptpay_minor' | 'card_minor', name: Text, colour: string][] = [['cash_minor', 'Cash', 'cash'], ['promptpay_minor', 'PromptPay', 'promptpay'], ['card_minor', 'Card', 'card']];
const took = (d: SalesDay) => d.cash_minor + d.promptpay_minor + d.card_minor;
const dayName = (day: string, long = false) => date(`${day}T12:00:00`, long ? { weekday: 'long', day: 'numeric', month: 'long' } : { day: 'numeric', month: 'short' });
const before = (day: string, days: number) => { const d = new Date(`${day}T12:00:00Z`); d.setUTCDate(d.getUTCDate() - days); return d.toISOString().slice(0, 10); };

export function MoneyPage() {
  const { shop } = useShop();
  const [span, setSpan] = useFilter('days', '1');
  const days = [1, 7, 30].find(n => String(n) === span) ?? 1;
  // The shop's own calendar decides what today is, not the clock of this computer.
  const today = useLive(async () => (await get<SalesSummary>('/v1/shop/summary')).today, [], 60_000);
  const range = today.data && `from=${before(today.data, days - 1)}&to=${today.data}`;
  const report = useLive(async () => (range ? get<SalesSummary>(`/v1/shop/summary?${range}`) : undefined), [range], 10_000, true);
  const cards = useLive(async () => (shop.cards ? get<ShopMoney>('/v1/shop/money') : undefined), [shop.cards], 10_000);
  const { busy, run, note } = useAction();
  const r = report.data;
  const total = r?.days.reduce((n, d) => n + took(d), 0) ?? 0, back = r?.days.reduce((n, d) => n + d.refunded_minor, 0) ?? 0, sales = r?.days.reduce((n, d) => n + d.sales, 0) ?? 0;
  const payable = cards.data?.payable_minor ?? 0;
  useEffect(() => { setStage({ piles: [{ key: 'mine', kind: 'merchant', name: shop.name, minor: payable, category: shop.category, turnover: total }], most: 0, about: 'mine', books: 'level' }); }, [shop.name, shop.category, payable, total]);
  return (
    <>
      <div className="panel">
        <div className="title"><h1>{t('Money')}</h1><Link to="/drawer" className="button plain">{icons.drawer}{t('Count the cash')}</Link></div>
        <Choice label={t('Which days')} value={String(days)} onChange={setSpan} options={[['1', t('Today')], ['7', t('7 days')], ['30', t('30 days')]]} />
        <Load state={report.data || report.error ? report : today}>{r && <>
          <div className="headline"><span className="big">{money(total - back)}<small>{t('baht')}</small></span><p className="caption">{sales === 0 ? t('Nothing sold yet.') : many(sales, 'One sale', '{n} sales')}{back > 0 && `, ${t('{amount} given back', { amount: money(back) })}`}</p></div>
          {total > 0 && <ul className="split" aria-label={t('How people paid')}>{ways.filter(([k]) => k !== 'card_minor' || shop.cards || r.days.some(d => d[k] > 0)).map(([key, name, colour]) => { const n = r.days.reduce((s, d) => s + d[key], 0); return <li key={key}><span className={`dot ${colour}`} aria-hidden="true" /><span>{t(name)}</span><span className="amount">{money(n)}</span><i aria-hidden="true"><b className={colour} style={{ width: `${(100 * n) / total}%` }} /></i></li>; })}</ul>}
          {days > 1 && total > 0 && <Days days={r.days} />}
          {(r.open.transfers > 0 || r.open.held > 0 || r.open.checking > 0) && <section><h2>{t('Still open')}</h2><Items label={t('Still open')}>
            {r.open.transfers > 0 && <Item to="/sales?state=OPEN" mark="PENDING" name={many(r.open.transfers, 'One transfer nobody has confirmed', '{n} transfers nobody has confirmed')} note={t('Look into your banking app, then press "The money has arrived".')} end={<span className="amount">{money(r.open.transfers_minor)}</span>} />}
            {r.open.held > 0 && <Item to="/sales?state=HELD" mark="PENDING" name={many(r.open.held, 'One amount held on a card', '{n} amounts held on cards')} note={t('It lapses if nobody takes it.')} end={<span className="amount">{money(r.open.held_minor)}</span>} />}
            {r.open.checking > 0 && <Item to="/sales?state=CHECKING" mark="PENDING" name={many(r.open.checking, 'One card without an answer', '{n} cards without an answer')} note={t('We keep asking. Nothing to do for you.')} />}
          </Items></section>}
          {r.best_sellers.length > 0 && <section><h2>{t('What sells best')}</h2><Items label={t('What sells best')}>{r.best_sellers.map(b => <Item key={b.name} name={b.name} picture={<Picture of={b.picture} name={b.name} />} note={many(b.quantity, 'One piece', '{n} pieces')} end={<span className="amount">{money(b.amount_minor)}</span>} />)}</Items></section>}
          <div className="row"><button className="plain" disabled={busy || sales === 0} onClick={() => void run(async () => save(await load(`/v1/shop/sales/export?${range}`), `${t('Sales')}-${r.from}-${r.to}.csv`))}>{t('Download these sales for Excel')}</button></div>
          {note}
        </>}</Load>
      </div>
      {cards.data && <div className="panel cards">
        <div className="say"><h2>{t('Card money')}</h2><p>{t('Cash and transfers are already yours. What customers pay by card is collected for you first and then sent to your bank.')}</p></div>
        <dl className="slip">
          <div><dt>{t('Waiting to be sent to you')}</dt><dd>{money(cards.data.payable_minor)}</dd></div>
          {cards.data.owed_minor > 0 && <div><dt>{t('Taken off the next one, for refunds')}</dt><dd>{money(-cards.data.owed_minor)}</dd></div>}
          {r && r.card_fees_minor > 0 && <div><dt>{t('Fees in the days above')}</dt><dd>{money(-r.card_fees_minor)}</dd></div>}
        </dl>
        <section><h3>{t('Payouts to your bank')}</h3>{cards.data.payouts.length === 0 ? <Empty>{t('Nothing has been sent yet.')}</Empty> : <Items label={t('Payouts to your bank')}>{cards.data.payouts.map(p => <Payout key={p.id} p={p} />)}</Items>}</section>
      </div>}
    </>
  );
}

function Payout({ p }: { p: ShopPayout }) {
  return <Item mark={p.status} name={many(p.item_count, 'One payment', '{n} payments')} note={p.completed_at ? time(p.completed_at) : when(p.created_at)} end={<><span className="amount">{money(p.amount_minor)}</span><Status value={p.status} label={p.status === 'PAID' ? t('Arrived') : p.status === 'FAILED' ? undefined : p.status === 'OPEN' || p.status === 'LOCKED' ? t('Being prepared') : t('On its way')} /></>}>{p.provider_ref && p.status === 'PAID' && <span className="caption">{t('Reference {ref}', { ref: p.provider_ref })}</span>}</Item>;
}

/** One column a day, stacked by the way people paid. The exact numbers stand above it on hover, and in the table for everybody else. */
function Days({ days }: { days: SalesDay[] }) {
  const [at, setAt] = useState<number>();
  const [table, setTable] = useState(false);
  const most = Math.max(...days.map(took), 1), shown = at === undefined ? undefined : days[at];
  const step = [1, 2, 5].flatMap(n => [3, 4, 5, 6, 7, 8, 9].map(p => n * 10 ** p)).sort((a, b) => a - b).find(n => most / n <= 4) ?? most, lines = Array.from({ length: Math.ceil(most / step) }, (_, i) => (i + 1) * step), top = lines.at(-1)!;
  const used = ways.filter(([k]) => days.some(d => d[k] > 0));
  return (
    <section className="days" aria-labelledby="days">
      <div className="title"><h2 id="days">{t('Day by day')}</h2><button className="link" onClick={() => setTable(!table)}>{table ? t('Show as a picture') : t('Show as a table')}</button></div>
      {table ? <Table label={t('Day by day')} head={[t('Day'), ...used.map(([, n]): [string, 'num'] => [t(n), 'num']), [t('Total'), 'num']]}>{days.toReversed().map(d => <tr key={d.day}><td>{dayName(d.day)}</td>{used.map(([k]) => <td key={k} className="num">{money(d[k])}</td>)}<td className="num">{money(took(d))}</td></tr>)}</Table> : <>
        {used.length > 1 && <ul className="legend">{used.map(([k, n, c]) => <li key={k}><span className={`dot ${c}`} aria-hidden="true" />{t(n)}</li>)}</ul>}
        <div className="plot" role="img" aria-label={t('Best day: {day} with {amount} baht', { day: dayName(days.find(d => took(d) === most)?.day ?? days[0]!.day, true), amount: money(most) })} onPointerLeave={() => setAt(undefined)}>
          {lines.map(n => <span key={n} className="grid" style={{ bottom: `${(100 * n) / top}%` }}><em>{(n / 100).toLocaleString('en-US')}</em></span>)}
          <div className="columns">{days.map((d, i) => <div key={d.day} className={at === i ? 'on' : ''} onPointerEnter={() => setAt(i)} onPointerDown={() => setAt(i)}><span style={{ height: `${(100 * took(d)) / top}%` }}>{used.toReversed().map(([k, , c]) => d[k] > 0 && <i key={k} className={c} style={{ flexGrow: d[k] }} />)}</span></div>)}</div>
          {shown && <div className={`tip ${at! > days.length / 2 ? 'left' : ''}`} style={{ left: `${(100 * (at! + 0.5)) / days.length}%` }}><strong>{dayName(shown.day, true)}</strong>{used.map(([k, n, c]) => <span key={k}><i className={`dot ${c}`} />{t(n)}<b>{money(shown[k])}</b></span>)}{shown.refunded_minor > 0 && <span>{t('Given back')}<b>{money(-shown.refunded_minor)}</b></span>}</div>}
        </div>
        <p className="axis"><span>{dayName(days[0]!.day)}</span><span>{dayName(days.at(-1)!.day)}</span></p>
      </>}
    </section>
  );
}
