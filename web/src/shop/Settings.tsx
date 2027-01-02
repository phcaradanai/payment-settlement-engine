import { useEffect, useRef, useState } from 'react';
import { call, get, loadSession, post, type Category, type Receipt, type ShopPerson } from '../api';
import { t, words } from '../i18n';
import { icons } from '../icons';
import { Choice, Empty, Item, Items, Link, Load, Say, digits, when, useAction, useLive, useSite } from '../ui';
import { Help } from './Help';
import { Kinds, Password } from './Start';
import { Paper, Qr, printOnly } from './Paper';
import { nameOfArt } from './Picture';
import { samples, useShop } from './till';

export function SettingsPage({ part = 'shop' }: { part?: string }) {
  const { shop } = useShop();
  const { sandbox } = useSite();
  const [look, setLook] = useState<Receipt['shop']>();
  const parts: [string, string][] = [['shop', t('Shop')], ['payments', t('Taking money')], ...(shop.accounts ? [['people', t('People')]] as [string, string][] : []), ['help', t('Help')], ...(shop.cards ? [['developers', t('For programmers')]] as [string, string][] : [])];
  return (<>
    <div className="panel">
      <Say title={t('Settings')} />
      <nav className="subjects" aria-label={t('Settings')}>{parts.map(([to, name]) => <Link key={to} to={`/settings/${to}`} current={to === part}>{name}</Link>)}</nav>
      {part === 'shop' && <About onLook={setLook} />}
      {part === 'payments' && <Payments />}
      {part === 'people' && shop.accounts && <People />}
      {part === 'help' && <Help />}
      {part === 'developers' && shop.cards && <section>
        <p>{t('For a web shop of your own that charges cards through our API.')}</p>
        <Items label={t('For programmers')}>
          <Item to="/payments" mark="PENDING" name={t('Payments')} note={sandbox ? t('Every step of a card payment, and what happens when the provider fails') : t('Every step of a card payment')} />
          <Item to="/notifications" mark="PENDING" name={t('Notifications')} note={t('We tell your server when something changes')} />
        </Items>
      </section>}
    </div>
    {part === 'shop' && look && <section className="panel example" aria-labelledby="example"><h2 id="example">{t('How the receipt looks')}</h2><div className="handout"><div><Paper of={example(look, sandbox)} /></div></div></section>}
  </>);
}

/** What a customer would get today, with goods that fit the shop. */
function example(shop: Receipt['shop'], simulated: boolean): Receipt {
  const lines = samples[shop.category].slice(0, 2).map(([art, baht], i) => ({ product_id: null, name: nameOfArt(art), picture: `art:${art}`, unit_minor: baht * 100, quantity: 2 - i }));
  const total = lines.reduce((n, l) => n + l.unit_minor * l.quantity, 0), now = new Date().toISOString();
  return { shop, number: 1, method: 'CASH', state: 'PAID', amount_minor: total, discount_minor: 0, paid_minor: total, refunded_minor: 0, cash_received_minor: Math.ceil(total / 10000) * 10000, note: null, created_at: now, paid_at: now, lines, refunds: [], promptpay: null, can_pay: false, simulated };
}

/** Asked again before anything that could hand over the shop or its transfers: whoever finds this till open is signed in already. A key of the API has no password. */
const asksPassword = () => loadSession()?.token === null;

/** Every change goes through here, because the API always takes the whole of it. */
function useSave() {
  const { shop, refresh } = useShop();
  const { busy, run, note } = useAction();
  const { name, category, promptpay_id, address, phone, tax_id, receipt_note } = shop;
  const save = (change: Partial<typeof shop> & { your_password?: string }, done = t('Saved.')) => run(async () => { await call('PUT', '/v1/shop', { name, category, promptpay_id, address, phone, tax_id, receipt_note, ...change }); await refresh(); return done; });
  return { busy, save, note };
}

function About({ onLook }: { onLook: (shop: Receipt['shop']) => void }) {
  const { shop } = useShop();
  const [name, setName] = useState(shop.name), [kind, setKind] = useState<Category>(shop.category);
  const [address, setAddress] = useState(shop.address ?? ''), [phone, setPhone] = useState(shop.phone ?? ''), [tax, setTax] = useState(shop.tax_id ?? ''), [thanks, setThanks] = useState(shop.receipt_note ?? '');
  const { busy, save, note } = useSave();
  useEffect(() => onLook({ name: name.trim() || shop.name, category: kind, address: address.trim() || null, phone: phone.trim() || null, tax_id: tax.trim() || null, note: thanks.trim() || null }), [name, kind, address, phone, tax, thanks]); // eslint-disable-line
  return (
    <form className="fields" onSubmit={e => { e.preventDefault(); void save({ name: name.trim(), category: kind, address: address.trim() || null, phone: phone.trim() || null, tax_id: tax.trim() || null, receipt_note: thanks.trim() || null }); }}>
      <p className="full caption">{t('This is what stands at the top of your receipts.')}</p>
      <label className="full">{t('Name of the shop')}<input required maxLength={120} value={name} onChange={e => setName(e.target.value)} /></label>
      <label className="full">{t('Address')}<textarea rows={2} maxLength={300} value={address} onChange={e => setAddress(e.target.value)} /></label>
      <label>{t('Phone')}<input inputMode="tel" maxLength={40} value={phone} onChange={e => setPhone(e.target.value)} /></label>
      <label>{t('Tax ID, if you have one')}<input inputMode="numeric" maxLength={20} value={tax} onChange={e => setTax(e.target.value)} /></label>
      <label className="full">{t('Last line of the receipt')}<input maxLength={200} value={thanks} placeholder={t('Thank you. See you again.')} onChange={e => setThanks(e.target.value)} /></label>
      <fieldset className="full"><legend>{t('What do you sell?')}</legend><Kinds value={kind} onChange={setKind} /></fieldset>
      <button className="large" disabled={busy}>{t('Save')}</button>
      <div className="full">{note}</div>
      <p className="full caption">{t('The receipt is a plain one. It is not a tax invoice.')}</p>
    </form>
  );
}

function Payments() {
  const { shop } = useShop();
  const { sandbox } = useSite();
  const [id, setId] = useState(shop.promptpay_id ?? ''), [own, setOwn] = useState('');
  const { busy, save, note } = useSave();
  const moves = !!shop.promptpay_id && id.replace(/[\s-]/g, '') !== shop.promptpay_id && asksPassword();
  const sign = useRef<HTMLDivElement>(null);
  return (
    <>
      <section><h2>{t('PromptPay')}</h2>
        <p>{t('A customer scans the code and pays from any Thai bank. The money goes straight to your own account. It costs nothing, and we never touch it.')}</p>
        <form className="fields" onSubmit={e => { e.preventDefault(); void save({ promptpay_id: id.trim() || null, ...(moves && { your_password: own }) }, id.trim() ? t('Saved. Now scan the code below and check that your own name appears.') : t('Saved.')); }}>
          <label className="full">{t('Your PromptPay number')}<input inputMode="tel" maxLength={20} placeholder="081 234 5678" value={id} onChange={e => setId(digits(e.target.value))} /></label>
          <p className="full caption">{t('A mobile number, a citizen or tax ID, or an e-wallet number that is registered for PromptPay at your bank.')}</p>
          {moves && <div className="full"><Password label={t('Your own password, because this changes where the money goes')} value={own} onChange={setOwn} /></div>}
          <button className="large" disabled={busy || id === (shop.promptpay_id ?? '')}>{t('Save')}</button>
        </form>{note}
      </section>
      {shop.promptpay_qr && <section><h2>{t('A code for the counter')}</h2>
        <div ref={sign}><div className="sign"><strong>{shop.name}</strong><Qr text={shop.promptpay_qr} label={t('PromptPay QR code of {name}', { name: shop.name })} /><p>{t('Scan with any Thai banking app')}</p></div></div>
        <p>{t('Scan it with your own banking app first. The name that appears has to be yours.')}</p>
        <div className="row"><button className="plain" onClick={() => printOnly(sign.current!.firstElementChild!)}>{icons.print}{t('Print')}</button></div>
      </section>}
      <section><h2>{t('Card')}</h2>{shop.cards
        ? <p>{sandbox ? t('Cards are simulated here. No card is charged, and no money arrives.') : t('Cards are on. The fee is {percent} % of each payment.', { percent: (shop.fee_bps / 100).toFixed(2) })}</p>
        : <p>{t('Cards are off. They need a contract with a payment company or a bank, which then collects the money for you. The guide of this program says what to prepare.')}</p>}</section>
    </>
  );
}

function People() {
  const list = useLive(() => get<ShopPerson[]>('/v1/shop/people'), [], 15_000);
  const [adding, setAdding] = useState(false);
  const [name, setName] = useState(''), [login, setLogin] = useState(''), [password, setPassword] = useState(''), [role, setRole] = useState<string>('cashier'), [own, setOwn] = useState('');
  const { busy, run, note } = useAction();
  return (
    <section><h2>{t('Who may sign in')}</h2>
      <Load state={list}><Items label={t('Who may sign in')}>{list.data?.map(p => <Person key={p.id} p={p} onChange={list.refresh} />)}</Items>{list.data?.length === 0 && <Empty>{t('Nobody yet.')}</Empty>}</Load>
      {adding ? (
        <form className="fields" onSubmit={e => { e.preventDefault(); void run(async () => { await post('/v1/shop/people', { name: name.trim(), login: login.trim(), password, role, your_password: own || null }); await list.refresh(); setAdding(false); setName(''); setLogin(''); setPassword(''); setOwn(''); setRole('cashier'); return t('{name} can sign in now, on this address.', { name: name.trim() }); }); }}>
          <label>{t('Name')}<input autoFocus required maxLength={60} value={name} onChange={e => setName(e.target.value)} /></label>
          <label>{t('Sign-in name')}<input required minLength={3} maxLength={60} autoCapitalize="none" autoComplete="off" spellCheck={false} value={login} onChange={e => setLogin(e.target.value)} /></label>
          <div className="full"><Password label={t('Password')} value={password} onChange={setPassword} fresh /></div>
          <div className="full"><Choice label={t('What may this person do?')} value={role} onChange={setRole} options={[['cashier', t('Sell and count the cash')], ['merchant', t('Everything, like you')]]} /></div>
          {role === 'merchant' && asksPassword() && <div className="full"><Password label={t('Your own password')} value={own} onChange={setOwn} /></div>}
          <button className="half" disabled={busy}>{t('Add')}</button><button type="button" className="plain half" onClick={() => setAdding(false)}>{t('Close')}</button>
        </form>
      ) : <div className="row"><button onClick={() => setAdding(true)}>{icons.plus}{t('Add a person')}</button></div>}
      {note}
      <p className="caption">{t('Somebody who sells cannot give money back, see the takings or change prices.')}</p>
    </section>
  );
}

function Person({ p, onChange }: { p: ShopPerson; onChange: () => Promise<void> }) {
  const [changing, setChanging] = useState<'password' | 'enable'>();
  const [password, setPassword] = useState(''), [own, setOwn] = useState('');
  const asks = p.role === 'merchant' && asksPassword();
  const { busy, run, note } = useAction();
  const act = (what: 'disable' | 'enable' | 'password') => run(async () => {
    await post(`/v1/shop/people/${p.id}/${what}`, what === 'disable' ? {} : { ...(what === 'password' && { password }), your_password: own || null });
    setChanging(undefined); setPassword(''); setOwn('');
    await onChange();
    return what === 'password' ? t('The new password counts from now on.') : undefined;
  });
  return (
    <Item mark={p.disabled_at ? 'FAILED' : 'OK'} name={p.name} note={`${p.login}, ${words(p.role)}`} end={<span className="caption">{p.disabled_at ? t('Locked out since {time}', { time: when(p.disabled_at) }) : p.is_you ? t('This is you') : ''}</span>}>
      {changing ? (
        <form className="fields" onSubmit={e => { e.preventDefault(); void act(changing); }}>
          {asks && <div className="full"><Password label={p.is_you ? t('Password until now') : t('Your own password')} value={own} onChange={setOwn} /></div>}
          {changing === 'password' && <div className="full"><Password label={t('New password')} value={password} onChange={setPassword} fresh /></div>}
          <button className="half" disabled={busy}>{changing === 'password' ? t('Save') : t('Let in again')}</button><button type="button" className="plain half" onClick={() => setChanging(undefined)}>{t('Keep as is')}</button>
        </form>
      ) : <div className="row"><button className="link" onClick={() => setChanging('password')}>{t('New password')}</button>{!p.is_you && <button className="link" disabled={busy} onClick={() => (p.disabled_at && asks ? setChanging('enable') : void act(p.disabled_at ? 'enable' : 'disable'))}>{p.disabled_at ? t('Let in again') : t('Lock out')}</button>}</div>}
      {note}
    </Item>
  );
}
