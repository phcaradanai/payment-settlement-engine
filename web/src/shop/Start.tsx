import { useEffect, useState, type FormEvent } from 'react';
import { categories, get, post, type Category, type Page, type Sale } from '../api';
import { refusal, t, type Text } from '../i18n';
import { icons } from '../icons';
import { setStage } from '../stage';
import { Link, digits, useAction, useLive } from '../ui';
import { nameOfArt, Picture } from './Picture';
import { samples, useShop } from './till';

const kinds: Record<Category, Text> = {
  fruit: 'Fruit and desserts', noodles: 'Noodles', restaurant: 'Food', cafe: 'Coffee and drinks', bakery: 'Bakery', grocery: 'Groceries', books: 'Books and stationery', clothes: 'Clothes and shoes', flowers: 'Flowers',
  pharmacy: 'Pharmacy', beauty: 'Hair and beauty', repair: 'Repairs', other: 'Something else',
};
export const kindName = (c: Category) => t(kinds[c]);

/** An installation on the internet hands out a link with a code, so that nobody else opens the shop first. It stands behind the #, which no server ever sees. */
const code = new URLSearchParams(location.hash.slice(1)).get('code');

/** One after the other, so that they stay in this order. */
export async function addSamples(kind: Category) {
  for (const [art, baht] of samples[kind]) await post('/v1/shop/products', { name: nameOfArt(art), price_minor: baht * 100, picture: `art:${art}` });
}

/** The way from an empty shop to the first receipt. It leaves when it is done, or when it is sent away. */
export function Checklist({ products }: { products?: number }) {
  const { shop } = useShop();
  const HIDE = `pse-started-${shop.id}`;
  const [hidden, setHidden] = useState(() => localStorage.getItem(HIDE) === '1');
  // Payments that the shop's own server made have no receipt number. A shop with this many sales or such payments knows the way, on whichever computer it signs in.
  const last = useLive(async () => { if (hidden) return; const sales = (await get<Page<Sale>>('/v1/shop/sales?limit=21')).items; return Math.max(sales.length, ...sales.map(s => s.number ?? 0)); }, [hidden], 5000);
  if (hidden || products === undefined || last.data === undefined || last.data > 20) return null;
  const sold = last.data > 0;
  const steps: [done: boolean, name: string, how: string, to: string, press: string][] = [
    [true, t('Open the shop'), '', '', ''],
    [products > 0, t('Add what you sell'), t('A name, a price and a photo. Two or three products are enough to begin.'), '', ''],
    [!!shop.promptpay_id, t('Enter your PromptPay number'), t('Then every sale has its own QR code, and the money goes straight to your bank.'), '/settings/payments', t('Enter the number')],
    [sold, t('Make a first sale'), t('Press a product, press Cash, and it is done. You can give the money back afterwards.'), '', ''],
    [sold && localStorage.getItem('pse-receipt-used') === '1', t('Look at the receipt'), t('Print it, or save it as a picture and send it in LINE.'), '/sales', t('Open the receipts')],
  ];
  const now = steps.findIndex(([done]) => !done);
  const leave = () => { localStorage.setItem(HIDE, '1'); setHidden(true); };
  return (
    <section className="checklist" aria-labelledby="checklist">
      <div className="title"><h2 id="checklist">{now < 0 ? t('Your shop is ready') : t('Getting started')}</h2><button className="link" onClick={leave}>{now < 0 ? t('Close') : t('Hide this')}</button></div>
      <ol>{steps.map(([done, name, how, to, press], i) => (
        <li key={name} className={done ? 'done' : i === now ? 'now' : ''}><span className={`mark ${done ? 'done' : ''}`} aria-hidden="true">{done ? icons.done : i + 1}</span><span className="what"><strong>{name}</strong>{done && <span className="hidden">, {t('done')}</span>}{i === now && <span>{how}</span>}</span>{i === now && to && <Link to={to} className="button">{press}</Link>}</li>
      ))}</ol>
    </section>
  );
}

/** Which kind of shop, by picture. */
export function Kinds({ value, onChange }: { value: Category | ''; onChange: (c: Category) => void }) {
  return <div className="kinds" role="radiogroup" aria-label={t('What do you sell?')}>{categories.map(c => <label key={c}><input type="radio" name="kind" checked={value === c} onChange={() => onChange(c)} /><Picture of={`art:${samples[c][0]![0]}`} name={kindName(c)} /><span>{kindName(c)}</span></label>)}</div>;
}

/** Name and password, twice typed nowhere: it can be shown instead. */
export function Password({ label, value, onChange, fresh = false, id }: { label: string; value: string; onChange: (v: string) => void; fresh?: boolean; id?: string }) {
  const [seen, setSeen] = useState(false);
  return <label className="password">{label}<span><input id={id} type={seen ? 'text' : 'password'} autoComplete={fresh ? 'new-password' : 'current-password'} required minLength={fresh ? 10 : 1} maxLength={200} value={value} onChange={e => onChange(e.target.value)} /><button type="button" className="link" onClick={() => setSeen(!seen)}>{seen ? t('Hide') : t('Show')}</button></span></label>;
}

export function ShopSignIn({ onDone, onSignUp }: { onDone: () => Promise<void>; onSignUp?: () => void }) {
  const [login, setLogin] = useState(''), [password, setPassword] = useState('');
  const { busy, run, note } = useAction();
  return (
    <form className="door" onSubmit={e => { e.preventDefault(); void run(async () => { await post('/v1/session/shop', { login: login.trim(), password }); await onDone(); }); }}>
      <label>{t('Sign-in name')}<input required value={login} autoComplete="username" autoCapitalize="none" spellCheck={false} maxLength={60} onChange={e => setLogin(e.target.value)} /></label>
      <Password label={t('Password')} value={password} onChange={setPassword} />
      <button className="large" disabled={busy}>{t('Sign in')}</button>
      {note}
      {onSignUp && <p>{t('No shop yet?')} <button type="button" className="link" onClick={onSignUp}>{t('Open one')}</button></p>}
      <details><summary>{t('Forgot the password?')}</summary><p>{t('The owner can give you a new one, under Settings, People. If it is the password of the owner, the guide of this program says how to set a new one.')}</p></details>
    </form>
  );
}

/** The same rule as in PromptPay.cs, which has the last word. It stands here as well so that a slip is found next to the field and not one question later. */
function isPromptPay(typed: string) {
  const id = typed.replace(/[\s-]/g, '').replace(/^\+66/, '0');
  const sum = [...id.slice(0, 12)].reduce((n, d, i) => n + Number(d) * (13 - i), 0);
  return /^(0\d{9}|\d{15})$/.test(id) || (/^\d{13}$/.test(id) && (11 - (sum % 11)) % 10 === Number(id[12]));
}

/** Opening a shop: three short questions, and a town that shows what has been answered so far. */
export function OpenShop({ onDone, onBack }: { onDone: () => Promise<void>; onBack?: () => void }) {
  const [step, setStep] = useState(0);
  const [kind, setKind] = useState<Category | ''>(''), [name, setName] = useState(''), [promptpay, setPromptpay] = useState('');
  const [owner, setOwner] = useState(''), [login, setLogin] = useState(''), [password, setPassword] = useState('');
  const { busy, run, note } = useAction();
  useEffect(() => { setStage({ piles: [{ key: 'mine', kind: 'merchant', name: name.trim() || t('Your shop'), minor: 0, category: kind || 'other', turnover: 0 }], most: 0, about: 'open', books: 'level' }); }, [kind, name]);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    void run(async () => {
      if (step === 1 && promptpay.trim() && !isPromptPay(promptpay)) throw new Error(refusal('invalid_promptpay', ''));
      if (step < 2) { setStep(step + 1); return; }
      await post('/v1/setup', { shop_name: name.trim(), category: kind, owner_name: owner.trim(), login: login.trim(), password, promptpay_id: promptpay.trim() || null, code });
      await onDone();
    });
  };
  const back = step > 0 ? () => void run(async () => setStep(step - 1)) : onBack; // What was wrong with this answer says nothing about the one before.
  return (
    <form className="door" onSubmit={submit}>
      <p className="caption">{t('Step {n} of {of}', { n: step + 1, of: 3 })}</p>
      {step === 0 && <><h2>{t('What do you sell?')}</h2><Kinds value={kind} onChange={setKind} /></>}
      {step === 1 && <><h2>{t('What is the name of your shop?')}</h2>
        <label>{t('Name of the shop')}<input autoFocus required value={name} maxLength={120} placeholder={t('Aunt Noi’s Mangoes')} onChange={e => setName(e.target.value)} /></label>
        <label>{t('PromptPay number, if you have one')}<input value={promptpay} inputMode="tel" maxLength={20} placeholder="081 234 5678" onChange={e => setPromptpay(digits(e.target.value))} /></label>
        <p className="caption">{t('Transfers go straight to your own bank account. You can also enter it later.')}</p></>}
      {step === 2 && <><h2>{t('Who are you?')}</h2>
        <label>{t('Your name')}<input autoFocus required value={owner} maxLength={60} autoComplete="name" onChange={e => setOwner(e.target.value)} /></label>
        <label>{t('Sign-in name')}<input required value={login} minLength={3} maxLength={60} pattern="[A-Za-z0-9][A-Za-z0-9._@+\-]*" title={t('English letters and digits')} autoComplete="username" autoCapitalize="none" spellCheck={false} placeholder="noi" onChange={e => setLogin(e.target.value)} /></label>
        <Password label={t('Password')} value={password} onChange={setPassword} fresh />
        <p className="caption">{t('At least 10 characters. Three words that belong only to you are easy to remember and hard to guess.')}</p></>}
      <div className="row"><button className="large" disabled={busy || (step === 0 && !kind)}>{step < 2 ? t('Continue') : t('Open my shop')}</button>{back && <button type="button" className="plain large" onClick={back}>{t('Back')}</button>}</div>
      {note}
    </form>
  );
}
