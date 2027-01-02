import { useEffect, useState, type FormEvent } from 'react';
import { ApiError, get, post, type Page, type Product, type Sale, type SaleDetail, type SaleMethod } from '../api';
import { many, t, tx } from '../i18n';
import { icons } from '../icons';
import { Empty, Link, Load, digits, forgetKey, go, keyFor, money, parseMoney, useAction, useLive, useRole, useSite, when } from '../ui';
import { Picture } from './Picture';
import { PaperWithTools, Qr, receiptNumber, receiptOf } from './Paper';
import { AttachSlip, stateOf } from './Sales';
import { Checklist, addSamples } from './Start';
import { add, bringBack, change, clear, count, discount, fresh, handfuls, park, refill, renew, resume, takenOff, throwAway, useShop, useTill, type Line } from './till';

/** Goods on the left, the basket on the right. Everything a stall does all day happens here, with one press for each piece. */
export function SellPage({ id }: { id?: string }) {
  const owner = useRole('merchant');
  const products = useLive(() => get<Product[]>('/v1/shop/products'), [], 20_000);
  const { basket, parked } = useTill();
  // Whoever said "I have just sent it" is not forgotten while the next customer orders.
  const unpaid = useLive(async () => (await get<Page<Sale>>(`/v1/shop/sales?state=OPEN&limit=${SHOWN + 1}`)).items, [id], 5000).data ?? [];
  const later = parked.length + unpaid.length;
  const [search, setSearch] = useState('');
  const [open, setOpen] = useState(false);
  const pieces = basket.lines.reduce((n, l) => n + l.quantity, 0), sum = fresh(basket.lines, products.data).reduce((n, l) => n + l.unit_minor * l.quantity, 0);
  const take = (line: Parameters<typeof add>[0]) => { if (id) go('/sell'); add(line); };
  const wanted = search.trim().toLowerCase(), shown = products.data?.filter(p => p.name.toLowerCase().includes(wanted));
  return (
    <>
      <div className="panel wares">
        {owner && <Checklist products={products.data?.length} />}
        <div className="title"><h1>{t('Sell')}</h1>{(products.data?.length ?? 0) > 12 && <label className="search"><span className="hidden">{t('Find a product')}</span>{icons.search}<input type="search" placeholder={t('Find a product')} value={search} onChange={e => setSearch(e.target.value)} /></label>}</div>
        <Load state={products}>
          {products.data?.length === 0 && <NoProducts owner={owner} onAdded={products.refresh} />}
          {!!wanted && shown?.length === 0 && <Empty>{t('Nothing here is called that.')}</Empty>}
          <ul className="tiles" aria-label={t('Products')}>
            {shown?.map(p => {
              const inside = basket.lines.find(l => l.product_id === p.id)?.quantity;
              return <li key={p.id}><button className="tile" onClick={() => take({ product_id: p.id, name: p.name, picture: p.picture, unit_minor: p.price_minor })}><Picture of={p.picture} name={p.name} /><span className="name">{p.name}</span><span className="amount">{money(p.price_minor)}</span>{inside && <span className="count" aria-label={t('{n} in the basket', { n: inside })}>{inside}</span>}</button></li>;
            })}
            {!wanted && <li><OtherPrice onAdd={(name, unit_minor) => take({ product_id: null, name, picture: null, unit_minor })} /></li>}
          </ul>
        </Load>
      </div>
      <section className={`panel till ${open || id ? 'open' : ''}`} aria-labelledby="till">
        {id ? <Done key={id} id={id} onNext={() => { setOpen(false); go('/sell'); }} /> : <BasketView products={products.data} unpaid={unpaid} onChanged={products.refresh} onClose={() => setOpen(false)} />}
      </section>
      {/* On a phone this bar is the only way to the basket, and so to everything that waits there. */}
      {!id && pieces > 0 && <button className="large pull" onClick={() => setOpen(true)}><span>{many(pieces, 'One piece', '{n} pieces')}</span><span className="amount">{money(sum)}</span><span>{t('Take payment')}</span></button>}
      {!id && pieces === 0 && later > 0 && <button className="large pull plain" onClick={() => setOpen(true)}><span>{waits(later)}</span><span>{t('Show')}</span></button>}
    </>
  );
}

const SHOWN = 5;
/** How many, as long as that is known: of the unpaid ones, only the newest are asked for. */
const waits = (n: number) => (n > SHOWN ? t('Several bills are waiting') : many(n, 'One bill is waiting', '{n} bills are waiting'));

function NoProducts({ owner, onAdded }: { owner: boolean; onAdded: () => Promise<void> }) {
  const { shop } = useShop();
  const { busy, run, note } = useAction();
  if (!owner) return <Empty>{t('There are no products yet. The owner of the shop can add them. Until then, type the price yourself.')}</Empty>;
  return (
    <div className="empty first">
      <h2>{t('What do you sell?')}</h2>
      <p>{t('Add your products once. After that, every sale is a press on a picture.')}</p>
      <div className="row"><button disabled={busy} onClick={() => go('/products?new=1')}>{t('Add my products')}</button><button className="plain onraise" disabled={busy} onClick={() => void run(async () => { await addSamples(shop.category); await onAdded(); })}>{t('Start with examples and change them')}</button></div>
      {note}
    </div>
  );
}

function OtherPrice({ onAdd }: { onAdd: (name: string, minor: number) => void }) {
  const [open, setOpen] = useState(false);
  const [price, setPrice] = useState(''), [name, setName] = useState('');
  const minor = parseMoney(price);
  if (!open) return <button className="tile other" onClick={() => setOpen(true)}><span className="picture letter" aria-hidden="true">฿</span><span className="name">{t('Another price')}</span></button>;
  const submit = (e: FormEvent) => { e.preventDefault(); if (!minor) return; onAdd(name.trim() || t('Something else'), minor); setOpen(false); setPrice(''); setName(''); };
  return (
    <form className="tile other" onSubmit={submit} onKeyDown={e => { if (e.key === 'Escape') setOpen(false); }}>
      <label>{t('Price in baht')}<input autoFocus inputMode="decimal" value={price} placeholder="0" onChange={e => setPrice(e.target.value)} /></label>
      <label>{t('What is it?')}<input value={name} maxLength={80} placeholder={t('Something else')} onChange={e => setName(e.target.value)} /></label>
      <div className="row"><button disabled={!minor}>{t('Add')}</button><button type="button" className="link" onClick={() => setOpen(false)}>{t('Close')}</button></div>
    </form>
  );
}

function BasketView({ products, unpaid, onChanged, onClose }: { products?: Product[]; unpaid: Sale[]; onChanged: () => Promise<void>; onClose: () => void }) {
  const { shop } = useShop();
  const { basket, parked, emptied } = useTill();
  const later = parked.length + unpaid.length;
  const lines = fresh(basket.lines, products);
  const sum = lines.reduce((n, l) => n + l.unit_minor * l.quantity, 0), off = takenOff(basket.discount, sum), total = sum - (off ?? 0);
  const [step, setStep] = useState<'basket' | 'cash' | 'card'>('basket');
  const [cutting, setCutting] = useState(false), [parking, setParking] = useState(false), [sold, setSold] = useState('');
  // Whatever makes the total smaller stands in sight, also when the basket comes back from somewhere else.
  const cut = cutting || basket.discount !== '';
  const { busy, run, note } = useAction();
  const gone = lines.some(l => l.gone), ready = lines.length > 0 && !gone && off !== null && !busy;
  useEffect(() => { if (lines.length === 0) { setStep('basket'); setCutting(false); } }, [lines.length]);

  // The basket is the key of its sale: however often it is sent, also after a reload, it is sold once.
  const sell = (method: SaleMethod, more: { cash_received_minor?: number; collect?: 'NOW' | 'LINK' } = {}) => run(async () => {
    const body = { lines: lines.map(l => (l.product_id ? { quantity: l.quantity, product_id: l.product_id } : { quantity: l.quantity, name: l.name, unit_minor: l.unit_minor })), method, total_minor: total, discount_minor: off ?? 0, ...more };
    try {
      const { sale } = await post<SaleDetail>('/v1/shop/sales', body, basket.id);
      clear(basket.id);
      go(`/sell/${sale.id}`);
    } catch (e) {
      // It was paid for before, in another way or with other goods in it, and the answer got lost. Only a person can say what the customer owes now.
      if (e instanceof ApiError && e.code === 'idempotency_key_reused') { setSold(basket.id); setStep('basket'); return; }
      if (e instanceof ApiError && ['price_changed', 'product_gone'].includes(e.code)) await onChanged();
      throw e;
    }
  });

  if (lines.length === 0) return (
    <>
      <div className="title top"><h2 id="till">{t('Basket')}</h2><button className="close round plain" aria-label={t('Close')} onClick={onClose}>{icons.close}</button></div>
      <p className="hint">{t('Press what the customer wants. It appears here, with the total.')}</p>
      {emptied && <div className="row" role="status"><span>{t('The basket was emptied.')}</span><button className="link" onClick={bringBack}>{t('Bring it back')}</button></div>}
      <Waiting parked={parked} unpaid={unpaid} />
    </>
  );
  if (step === 'cash') return <Cash total={total} busy={busy} note={note} onBack={() => setStep('basket')} onPay={cash => void sell('CASH', { cash_received_minor: cash })} />;
  if (step === 'card') return (
    <>
      <div className="title top"><h2 id="till">{t('Card')}</h2><button className="link" onClick={() => setStep('basket')}>{t('Back')}</button></div>
      <p className="due"><span>{t('To pay')}</span><strong className="big">{money(total)}</strong></p>
      <button className="large" disabled={!ready} onClick={() => void sell('CARD')}>{t('Charge the card now')}</button>
      <button className="large plain" disabled={!ready} onClick={() => void sell('CARD', { collect: 'LINK' })}>{t('Send a link, the customer pays on their phone')}</button>
      {note}
    </>
  );
  return (
    <>
      <div className="title top"><h2 id="till">{basket.name ?? t('Basket')}</h2><span className="row"><button className="link" onClick={throwAway}>{t('Empty it')}</button><button className="close round plain" aria-label={t('Close')} onClick={onClose}>{icons.close}</button></span></div>
      <ul className="basket" aria-label={t('Basket')}>{lines.map(l => (
        <li key={l.key} className={l.gone ? 'gone' : ''}><Picture of={l.picture} name={l.name} /><span className="what">{l.name}</span><span className="amount">{money(l.unit_minor * l.quantity)}</span>
          <small>{l.gone ? t('No longer sold. Take it out.') : money(l.unit_minor)}</small><span className="pieces"><button className="round plain" aria-label={t('One {name} less', { name: l.name })} onClick={() => change(l.key, -1)}>{icons.minus}</button><Quantity line={l} /><button className="round plain" aria-label={t('One {name} more', { name: l.name })} onClick={() => change(l.key, 1)}>{icons.plus}</button></span></li>
      ))}</ul>
      {cut && <label className="inline cut">{t('Discount')}<input autoFocus={!basket.discount} value={basket.discount} placeholder={t('20 or 10%')} aria-invalid={off === null} onChange={e => { setCutting(true); discount(e.target.value); }} />{off ? <span className="amount">{money(-off)}</span> : off === null ? <span className="note bad">{t('Less than the total, please')}</span> : null}</label>}
      {parking ? <ParkForm was={basket.name} onDone={() => setParking(false)} />
        : <div className="row">{!cut && <button className="link" onClick={() => setCutting(true)}>{t('Give a discount')}</button>}<button className="link" onClick={() => setParking(true)}>{t('Keep for later')}</button></div>}
      <p className="due"><span>{t('To pay')}</span><strong className="big">{money(total)}</strong></p>
      {sold === basket.id ? <div className="before" role="alert">
        <p>{t('This basket was paid for once already, in another way or with something else in it. Look at the last receipt first.')}</p>
        <div className="row"><Link to="/sales" className="button">{t('Look at the receipts')}</Link><button className="plain" onClick={() => renew(basket.id)}>{t('It is a new sale')}</button></div>
      </div> : <div className={`ways ${shop.cards ? 'three' : ''}`} role="group" aria-label={t('How does the customer pay?')}>
        <button className="large" disabled={!ready} onClick={() => setStep('cash')}>{icons.cash}{t('Cash')}</button>
        <button className="large" disabled={!ready || !shop.promptpay_id} aria-describedby={shop.promptpay_id ? undefined : 'no-promptpay'} onClick={() => void sell('PROMPTPAY')}>{icons.scan}{t('PromptPay')}</button>
        {shop.cards && <button className="large" disabled={!ready} onClick={() => setStep('card')}>{icons.card}{t('Card')}</button>}
      </div>}
      {!shop.promptpay_id && <p id="no-promptpay" className="caption">{tx('To take transfers, {link} first.', { link: <Link to="/settings/payments">{t('enter your PromptPay number')}</Link> })}</p>}
      {note}
      {later > 0 && <details className="later"><summary>{waits(later)}</summary><Waiting parked={parked} unpaid={unpaid} /></details>}
    </>
  );
}

/** Thirty eggs are typed, not pressed thirty times. */
function Quantity({ line }: { line: Line }) {
  const [typed, setTyped] = useState<string>();
  useEffect(() => setTyped(undefined), [line.quantity]);
  const type = (text: string) => { if (/^[1-9]\d{0,2}$/.test(text)) { setTyped(undefined); count(line.key, Number(text)); } else setTyped(text); };
  return <input className="quantity" inputMode="numeric" maxLength={3} aria-label={t('How many {name}?', { name: line.name })} value={typed ?? line.quantity} onFocus={e => e.target.select()} onChange={e => type(digits(e.target.value))} onBlur={() => setTyped(undefined)} onKeyDown={e => { if (e.key === 'Enter') e.currentTarget.blur(); }} />;
}

/** Tables that are still eating, somebody who went back for one more thing, and bills whose money nobody has seen yet. */
function Waiting({ parked, unpaid }: { parked: ReturnType<typeof useTill>['parked']; unpaid: Sale[] }) {
  return (
    <>
      {parked.length > 0 && <section><h3>{t('Kept for later')}</h3><ul className="kept">{parked.map(p => <li key={p.id}><button className="plain" onClick={() => resume(p.id, t('No name'))}><strong>{p.name}</strong><span className="caption">{when(p.at)}</span><span className="amount">{money(p.lines.reduce((n, l) => n + l.unit_minor * l.quantity, 0))}</span></button></li>)}</ul></section>}
      {unpaid.length > 0 && <section><h3>{t('Not paid yet')}</h3>
        <ul className="kept">{unpaid.slice(0, SHOWN).map(s => <li key={s.id}><Link to={`/sell/${s.id}`} className="button plain"><strong>{s.name}</strong><span className="caption">{when(s.created_at)}</span><span className="amount">{money(s.amount_minor)}</span></Link></li>)}</ul>
        {unpaid.length > SHOWN && <p><Link to="/sales?state=OPEN">{t('Show all of them')}</Link></p>}
      </section>}
    </>
  );
}
function ParkForm({ was = '', onDone }: { was?: string; onDone: () => void }) {
  const [name, setName] = useState(was);
  return <form className="row cut" onSubmit={e => { e.preventDefault(); park(name.trim() || t('No name')); onDone(); }}><label className="inline">{t('Whose is it?')}<input autoFocus value={name} maxLength={40} placeholder={t('Table 4')} onChange={e => setName(e.target.value)} /></label><button>{t('Keep')}</button></form>;
}

function Cash({ total, busy, note, onBack, onPay }: { total: number; busy: boolean; note: React.ReactNode; onBack: () => void; onPay: (cash: number) => void }) {
  const [given, setGiven] = useState('');
  const cash = parseMoney(given), enough = cash !== null && cash >= total;
  return (
    <>
      <div className="title top"><h2 id="till">{t('Cash')}</h2><button className="link" onClick={onBack}>{t('Back')}</button></div>
      <p className="due"><span>{t('To pay')}</span><strong className="big">{money(total)}</strong></p>
      <section><h3>{t('How much did the customer give you?')}</h3>
        <div className="handfuls"><button className="large" disabled={busy} onClick={() => onPay(total)}>{t('Exactly {amount}', { amount: money(total) })}</button>{handfuls(total).map(n => <button key={n} className="large plain" disabled={busy} onClick={() => onPay(n)}>{(n / 100).toLocaleString('en-US')}</button>)}</div>
        <form className="row" onSubmit={e => { e.preventDefault(); if (enough) onPay(cash); }}><label className="inline">{t('Another amount')}<input inputMode="decimal" value={given} placeholder={money(total)} onChange={e => setGiven(e.target.value)} /></label><button className="plain" disabled={!enough || busy}>{enough ? t('Give {amount} back', { amount: money(cash - total) }) : t('Take it')}</button></form>
      </section>
      {note}
    </>
  );
}

/** What just happened, and the one thing that comes next. */
function Done({ id, onNext }: { id: string; onNext: () => void }) {
  const { shop } = useShop();
  const { sandbox } = useSite();
  const state = useLive(() => get<SaleDetail>(`/v1/shop/sales/${id}`), [id], 1500);
  const { busy, run, note } = useAction();
  const d = state.data;
  if (!d) return <Load state={state}>{null}</Load>;
  const s = d.sale, link = s.token ? `${location.origin}/r/${s.token}` : '';
  /** What comes after it only happens if it worked: goods that go back into the basket although the bill is still open would be paid twice. */
  const act = (what: string, then?: () => void) => run(async () => { const k = `${id}:${what}`; await post(`/v1/shop/sales/${id}/${what}`, {}, keyFor(k)); forgetKey(k); if (then) then(); else await state.refresh(); });
  const again = () => { refill(d.lines, s.discount_minor, t('No name')); onNext(); };
  const next = <button className="large" onClick={onNext}>{t('Next customer')}</button>;
  const heading = (text: string) => <div className="title top"><h2 id="till">{text}</h2><Link to={`/sales/${id}`}>{s.number !== null && t('No. {number}', { number: receiptNumber(s.number) })}</Link></div>;
  switch (s.state) {
    case 'PAID': return (
      <>
        {heading(t('Sold'))}
        {s.method === 'CASH' && s.cash_received_minor !== null && s.cash_received_minor > s.amount_minor
          ? <p className="due change"><span>{t('Give back')}</span><strong className="big">{money(s.cash_received_minor - s.amount_minor)}</strong></p>
          : <p className="due change"><span>{s.method === 'CASH' ? t('Nothing to give back') : t('Paid')}</span><strong className="big">{money(s.paid_minor)}</strong></p>}
        {next}
        <PaperWithTools of={receiptOf(d, shop, sandbox)} onUsed={() => localStorage.setItem('pse-receipt-used', '1')} />
      </>
    );
    case 'OPEN': return s.method === 'PROMPTPAY' ? (
      <>
        {heading(t('Waiting for the transfer'))}
        <div className="show">{d.promptpay && <Qr text={d.promptpay} label={t('PromptPay QR code for {amount} baht', { amount: money(s.amount_minor) })} />}<strong className="big">{money(s.amount_minor)}</strong><p>{t('Scan with any Thai banking app')}</p>{sandbox && <p className="caption">{t('Simulated data. No real money.')}</p>}</div>
        <p>{t('Look into your banking app. When the money is there, press the button. A picture of a slip can be faked, your bank balance cannot.')}</p>
        <button className="large" disabled={busy} onClick={() => void act('confirm')}>{t('The money has arrived')}</button>
        <div className="row"><AttachSlip sale={s} onDone={state.refresh} /><button className="plain" disabled={busy} onClick={() => void act('cancel', again)}>{t('Pay another way')}</button><button className="plain" onClick={onNext}>{t('Next customer')}</button></div>
        {note}
      </>
    ) : (
      <>
        {heading(t('Waiting for the customer'))}
        <div className="show"><Qr text={link} label={t('Address of the bill')} /><strong className="big">{money(s.amount_minor)}</strong><p>{t('The customer scans this and pays by card.')}</p></div>
        <div className="row"><button className="plain" onClick={() => void navigator.clipboard.writeText(link)}>{icons.link}{t('Copy the link')}</button><button className="plain" disabled={busy} onClick={() => void act('cancel', again)}>{t('Pay another way')}</button></div>
        {next}{note}
      </>
    );
    case 'FAILED': case 'CANCELLED': return (
      <>
        {heading(s.state === 'FAILED' ? t('The card was refused') : t('Cancelled'))}
        <p>{t('No money was taken. The goods can go back into the basket, to be paid another way.')}</p>
        <button className="large" onClick={again}>{t('Pay another way')}</button>
        <button className="large plain" onClick={onNext}>{t('Next customer')}</button>
      </>
    );
    default: return (
      <>
        {heading(stateOf(s))}
        <p className="due"><span>{t('Card')}</span><strong className="big">{money(s.amount_minor)}</strong></p>
        <p role="status">{s.state === 'HELD' ? t('The amount is held on the card. Take it when the goods are handed over.') : t('The card company has not answered yet. Do not charge again: this page changes by itself as soon as we know.')}</p>
        {s.state === 'HELD' && <button className="large" disabled={busy} onClick={() => void act('charge')}>{t('Take the money')}</button>}
        {next}{note}
      </>
    );
  }
}
