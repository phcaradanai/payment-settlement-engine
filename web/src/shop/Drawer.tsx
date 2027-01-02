import { useState } from 'react';
import { get, post, type Drawer, type DrawerMove } from '../api';
import { t } from '../i18n';
import { Empty, Item, Items, Load, Say, forgetKey, keyFor, money, parseMoney, time, useAction, useLive, useRole, when } from '../ui';

/** What should be in the drawer, and what is. */
export function DrawerPage() {
  const owner = useRole('merchant');
  const now = useLive(async () => (await get<{ drawer: Drawer | null }>('/v1/shop/drawer')), [], 5000);
  const history = useLive(async () => (owner ? get<Drawer[]>('/v1/shop/drawer/history') : []), [owner], 30_000);
  const [closed, setClosed] = useState<Drawer>();
  const d = now.data?.drawer;
  return (
    <div className="panel">
      <Say title={t('Cash drawer')}>{t('Count when you open and when you close. The difference shows at once whether change was given wrongly.')}</Say>
      {closed && <Result d={closed} />}
      <Load state={now}>{d ? <Open d={d} onChange={now.refresh} onClosed={async x => { setClosed(x); await Promise.all([now.refresh(), history.refresh()]); }} /> : <Start again={!!closed} onChange={async () => { setClosed(undefined); await now.refresh(); }} />}</Load>
      {owner && <section><h2>{t('Earlier days')}</h2>{history.data?.length === 0 ? <Empty>{t('Nothing has been counted yet.')}</Empty> : <Items label={t('Earlier days')}>{history.data?.map(x => { const off = x.counted_minor! - x.expected_minor!; return <Item key={x.id} mark={off === 0 ? 'OK' : 'OPEN'} name={time(x.closed_at)} note={[t('Counted by {name}', { name: x.closed_by! }), x.note].filter(Boolean).join(', ')} end={<><span className="amount">{money(x.counted_minor!)}</span><span className={`status ${off === 0 ? 'done' : 'wait'}`}>{difference(off)}</span></>}>{x.moves.length > 0 && <Moves of={x.moves} />}</Item>; })}</Items>}</section>}
    </div>
  );
}
const difference = (off: number) => (off === 0 ? t('Exactly right') : off > 0 ? t('{amount} too much', { amount: money(off) }) : t('{amount} missing', { amount: money(-off) }));

/** One line for each. A drawer can add up to the last baht although somebody took money out and gave a reason that is not true. */
const Moves = ({ of }: { of: DrawerMove[] }) => <ul className="moves" aria-label={t('Put in and taken out')}>{of.map(m => <li key={m.created_at}><span>{m.note}</span><span className="amount">{money(m.amount_minor)}</span><small>{m.created_by}, {when(m.created_at)}</small></li>)}</ul>;

function Result({ d }: { d: Drawer }) {
  const off = d.counted_minor! - d.expected_minor!;
  return <dl className="slip"><div><dt>{t('Should be in the drawer')}</dt><dd>{money(d.expected_minor!)}</dd></div><div><dt>{t('Counted')}</dt><dd>{money(d.counted_minor!)}</dd></div><div className="total"><dt>{t('Difference')}</dt><dd>{off === 0 ? t('Exactly right') : money(off)}</dd></div></dl>;
}

function Start({ again, onChange }: { again: boolean; onChange: () => Promise<void> }) {
  const [amount, setAmount] = useState('');
  const { busy, run, note } = useAction();
  const minor = parseMoney(amount);
  return (
    <section><h2>{again ? t('Start the next one') : t('Start the day')}</h2>
      <form className="fields" onSubmit={e => { e.preventDefault(); if (minor !== null) void run(async () => { await post('/v1/shop/drawer/open', { opening_minor: minor }); await onChange(); }); }}>
        <label className="price full">{t('How much change is in the drawer?')}<input required inputMode="decimal" placeholder="0.00" value={amount} onChange={e => setAmount(e.target.value)} /></label>
        <button className="large" disabled={busy || minor === null}>{t('Open the drawer')}</button>
      </form>{note}
    </section>
  );
}

function Open({ d, onChange, onClosed }: { d: Drawer; onChange: () => Promise<void>; onClosed: (d: Drawer) => Promise<void> }) {
  const [counted, setCounted] = useState(''), [why, setWhy] = useState('');
  const [amount, setAmount] = useState(''), [what, setWhat] = useState('');
  const close = useAction(), move = useAction();
  const found = parseMoney(counted), moved = parseMoney(amount);
  const put = (sign: 1 | -1) => move.run(async () => { if (!moved) throw new Error(t('Enter an amount such as 100.')); const intention = `${d.id}:${sign * moved}:${what.trim()}`; await post('/v1/shop/drawer/moves', { amount_minor: sign * moved, note: what.trim() }, keyFor(intention)); forgetKey(intention); setAmount(''); setWhat(''); await onChange(); return t('Noted.'); });
  return (
    <>
      <p>{t('Open since {time}, by {name}.', { time: time(d.opened_at), name: d.opened_by })}</p>
      {d.expected_minor !== null && <dl className="slip">
        <div><dt>{t('Change at the start')}</dt><dd>{money(d.opening_minor)}</dd></div><div><dt>{t('Sold for cash')}</dt><dd>{money(d.sales_minor)}</dd></div>
        {d.refunds_minor > 0 && <div><dt>{t('Given back')}</dt><dd>{money(-d.refunds_minor)}</dd></div>}{d.moves_minor !== 0 && <div><dt>{t('Put in and taken out')}</dt><dd>{money(d.moves_minor)}</dd></div>}
        <div className="total"><dt>{t('Should be in the drawer')}</dt><dd>{money(d.expected_minor)}</dd></div>
      </dl>}
      <section><h2>{t('Count and close')}</h2>
        <form className="fields" onSubmit={e => { e.preventDefault(); if (found !== null) void close.run(async () => onClosed(await post<Drawer>('/v1/shop/drawer/close', { counted_minor: found, note: why.trim() || null }))); }}>
          <label className="price full">{t('How much is in it now?')}<input required inputMode="decimal" placeholder="0.00" value={counted} onChange={e => setCounted(e.target.value)} /></label>
          <label className="full">{t('Anything to remember?')}<input value={why} maxLength={200} onChange={e => setWhy(e.target.value)} /></label>
          <button className="large" disabled={close.busy || found === null}>{t('Close the drawer')}</button>
        </form>{close.note}
      </section>
      <details><summary>{t('Put cash in or take it out')}</summary>
        <form className="fields" onSubmit={e => { e.preventDefault(); void put(-1); }}>
          <label>{t('Amount in baht')}<input required inputMode="decimal" value={amount} onChange={e => setAmount(e.target.value)} /></label>
          <label>{t('What for?')}<input required maxLength={200} value={what} placeholder={t('Ice')} onChange={e => setWhat(e.target.value)} /></label>
          <button className="plain half" disabled={move.busy}>{t('Take out')}</button><button type="button" className="plain half" disabled={move.busy} onClick={() => void put(1)}>{t('Put in')}</button>
        </form>{move.note}
      </details>
      {d.moves.length > 0 && <Moves of={d.moves} />}
    </>
  );
}
