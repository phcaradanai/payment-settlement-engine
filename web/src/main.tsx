import '@fontsource-variable/anuphan';
import '@fontsource-variable/mona-sans/wdth.css';
import './styles.css';
import './shop/shop.css';
import { StrictMode, useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { get, loadSession, post, saveSession, type Account, type Adjustment, type Caller, type LedgerStatus, type Persona, type Role, type Session, type Site, type Summary } from './api';
import { language, speak, t, useLanguage, words, type Text } from './i18n';
import { icons } from './icons';
import { SharedContext, type Shared } from './shared';
import { applyTheme, nobodysMoney, pilesOf, pilesOfPayment, setLive, setStage, stage, useFocus, useStage } from './stage';
import { Backdrop } from './Backdrop';
import { Link, Load, SessionContext, SiteContext, View, clock, go, useLive, useLocation, useSite } from './ui';
import { LedgerPage } from './pages/Ledger';
import { OperationsPage } from './pages/Operations';
import { PaymentsPage } from './pages/Payments';
import { ReconciliationPage } from './pages/Reconciliation';
import { SettlementPage } from './pages/Settlement';
import { Picture } from './shop/Picture';
import { PublicReceipt } from './shop/PublicReceipt';
import { Shop } from './shop/Shop';
import { ForReal } from './shop/Help';
import { OpenShop, ShopSignIn, kindName } from './shop/Start';
import { samples } from './shop/till';

const duties: Partial<Record<Role, Text>> = {
  operator: 'Match statements, prepare settlements',
  approver: 'Approve what someone else prepared',
  auditor: 'Read everything, change nothing',
};

/** What a payment of 100.00 baht leaves behind, before anyone has signed in and there are real books to draw. */
const example = () => pilesOfPayment({ captured_minor: 10_000, refunded_minor: 0, fee_minor: 300, fee_reversed_minor: 0, merchant_net_minor: 9_700, provider_settled_at: null }, { key: 'm-example', name: 'Mango Stall', category: 'fruit' }, false);
/** The places each person looks after. */
const places = (p: Persona): string[] => ({ merchant: [`name-${p.name.replaceAll(' ', '-')}`], cashier: [], operator: ['provider'], approver: ['bank'], auditor: [] })[p.role];

/** Why the company's sign-in came back without letting someone in. */
const refusals: Record<string, Text> = {
  unreachable: "The company's sign-in service cannot be reached right now. Try again in a moment.",
  no_role: 'Your account has no role here. Ask the person who manages access to give you one.',
  several_roles: 'Your account has more than one role here. Preparing a payout and approving it have to stay with different people, so ask to keep only one.',
  second_factor_required: 'You signed in without a second factor. Set one up for your account, then sign in again.',
  account_disabled: 'Your account is locked out of this system. Ask an approver.',
  sign_in_again: 'You were away for a while, so your company has to ask again who you are. Sign in once more.',
};

function SignIn({ onDone, away }: { onDone: (s: Session) => void; away: boolean }) {
  const [known, setPersonas] = useState<Persona[]>();
  const [token, setToken] = useState('');
  const site = useSite();
  const { query } = useLocation();
  const refused = query.get('sign_in');
  const [error, setError] = useState('');
  const [look, setLook] = useState<string[]>([]);
  const [opening, setOpening] = useState(false);
  const setup = site.needs_setup || (opening && site.sign_up);
  useFocus(...look);
  useEffect(() => { if (site.sandbox) get<Persona[]>('/v1/sandbox/personas').then(setPersonas, () => setPersonas([])); }, [site.sandbox]);
  const personas = known ?? [], shops = personas.filter(p => p.role === 'merchant'), team = personas.filter(p => p.role !== 'merchant');
  useEffect(() => {
    if (setup) return;
    const others = shops.filter(p => p.name !== 'Mango Stall').map(p => ({ ...pilesOfPayment(nobodysMoney, { key: p.name, name: p.name, category: p.category ?? 'other' }, false)[2]! }));
    setStage({ piles: [...example(), ...others], books: 'level', most: 0, about: 'example' });
  }, [known, setup]); // eslint-disable-line
  // A session in a cookie is invisible from here. Only the API can tell whether there is one.
  const company = site.single_sign_on;
  const arrive = async () => { const { name, role } = await get<Caller>('/v1/me'), session = { name, role, token: null }; saveSession(session); onDone(session); };
  useEffect(() => { if ((company || site.shop_accounts) && !refused && !site.needs_setup) arrive().catch(() => {}); }, [company, site.shop_accounts, site.needs_setup, refused]); // eslint-disable-line
  const toCompany = () => { const back = new URL(location.href); back.searchParams.delete('sign_in'); location.assign(`/v1/session/start?returnTo=${encodeURIComponent(back.pathname + back.search + back.hash)}`); };
  const enter = async (key: string) => {
    // The API says whose key it is, so a pasted one works like a button above.
    saveSession({ name: '', role: 'auditor', token: key });
    try {
      const { name, role } = await get<Caller>('/v1/me');
      const session = { name, role, token: key };
      saveSession(session);
      onDone(session);
    } catch (e) { saveSession(null); setError((e as Error).message); }
  };
  const person = (p: Persona) => (
    <li key={p.name}><button onClick={() => void enter(p.token)} onMouseEnter={() => setLook(places(p))} onFocus={() => setLook(places(p))}>
      {p.role === 'merchant' ? <Picture of={`art:${samples[p.category ?? 'other'][0]![0]}`} name={p.name} /> : <span className="mark">{icons[p.role]}</span>}
      <span><strong>{p.name}</strong><span className="duty">{p.role === 'merchant' ? kindName(p.category ?? 'other') : t(duties[p.role]!)}</span></span>{icons.on}</button></li>
  );
  if (setup) return (
    <main className="signin">
      <section className="panel" aria-label={t('Open a shop')}>
        <div className="say"><h1>{t('Open your shop')}</h1><p>{site.sandbox ? t('Try it with a shop of your own. The money is made up.') : t('Three short questions, then you can sell. Everything stays on this computer.')}</p></div>
        <OpenShop onDone={arrive} onBack={site.needs_setup ? undefined : () => setOpening(false)} />
      </section>
      <View />
    </main>
  );
  const key = (
    <form onSubmit={e => { e.preventDefault(); void enter(token); }}>
      <label>{site.staff_keys ? t('Or paste an API key') : t('Merchants: paste your API key')}<input value={token} autoComplete="off" spellCheck={false} onChange={e => setToken(e.target.value.trim())} /></label>
      <button disabled={!token}>{t('Sign in')}</button>
    </form>
  );
  // A shop on its own computer has nothing to do with keys and companies.
  const till = site.shop_accounts && !site.staff_keys && !company, asking = site.sandbox && !known;
  return (
    <main className="signin">
      <section aria-labelledby="who" className="panel">
        <div className="say">
          <h1>{till ? t('Good to see you') : t('Sell, get paid, keep the receipt')}</h1>
          {site.sandbox && <p>{t('A till for small shops, on top of a payment system with real double-entry books. Here with made-up money, so press everything.')}</p>}
        </div>
        {refused && <p className="note bad" role="alert">{refusals[refused] ? t(refusals[refused]) : t('The sign-in did not finish. Try again.')}</p>}
        {away && !refused && <p className="note" role="status">{t('You were signed out because nothing happened here for a while, or because your day was over. Sign in again to go on where you were.')}</p>}
        {site.shop_accounts && !site.sandbox && <section><h2 id="who">{t('Sign in')}</h2><ShopSignIn onDone={arrive} onSignUp={site.sign_up ? () => setOpening(true) : undefined} /></section>}
        {/* The ways in that need a name or a key are for the few. Alone on the page, they would look like the only ones. */}
        {asking && <Load state={{}}>{null}</Load>}
        {shops.length > 0 && <section>
          <h2 id="who">{t('Step into a shop')}</h2>
          <ul className="personas" onMouseLeave={() => setLook([])}>{shops.map(person)}</ul>
          {site.sign_up && <div className="row"><button className="plain" onClick={() => setOpening(true)}>{icons.plus}{t('Open a shop of my own')}</button></div>}
          <details><summary>{t('Use it for my own shop')}</summary><ForReal /></details>
        </section>}
        {team.length > 0 && <section>
          <h2>{t('Or see what happens behind it')}</h2>
          <ul className="personas" onMouseLeave={() => setLook([])}>{team.map(person)}</ul>
        </section>}
        {company && <section><button className="large" onClick={toCompany}>{t('Sign in with {company}', { company })}</button></section>}
        {site.shop_accounts && site.sandbox && !asking && <details><summary>{t('Sign in with a name and a password')}</summary><ShopSignIn onDone={arrive} /></details>}
        {!till && !asking && (personas.length > 0 ? <details><summary>{t('Sign in with an API key')}</summary>{key}</details> : key)}
        {error && <p className="note bad" role="alert">{error}</p>}
      </section>
      <View>{!till && <p className="chip">{t('This is one card payment of 100.00 baht. On the left, what we hold: 100.00 at the card provider. On the right, whom it belongs to: 97.00 to Mango Stall, and 3.00 is our fee.')}</p>}</View>
    </main>
  );
}

/** The question every finance operator starts with, answered on every page. Good news takes one line, bad news takes the room it needs. */
function Books({ data, error }: Shared['status']) {
  const broken = data?.checks.filter(c => c.violations > 0) ?? [];
  // A good result says nothing about now once the check has stopped working. A bad one stays bad.
  const unknown = !!error && broken.length === 0;
  const off = data ? data.debit_minor - data.credit_minor : 0;
  useEffect(() => { setStage({ books: off > 0 ? 'left' : off < 0 ? 'right' : unknown || broken.length > 0 ? 'unknown' : 'level' }); }, [off, unknown, broken.length]);
  if (!data && !error) return null;
  if (broken.length) return <div className="books broken" role="alert"><strong>{t('The books are broken')}</strong><p>{broken.map(b => words(b.check)).join(', ')}</p></div>;
  if (unknown) return <div className="books unknown" role="alert"><strong>{t('The books cannot be checked')}</strong><p>{error} {data ? t('They balanced at {time}.', { time: clock(data.checked_at) }) : ''}</p></div>;
  return <div className="books" title={t('{n} checks passed at {time}', { n: data!.checks.length, time: clock(data!.checked_at) })}>{t('The books balance')}</div>;
}

function ThemeButton() {
  const { night } = useStage(), what = night ? t('Switch to day') : t('Switch to night');
  return <button className="round" aria-label={what} title={what} onClick={() => applyTheme(!night, true)}>{night ? icons.day : icons.night}</button>;
}
/** Named in the language it leads to, for whoever cannot read the one on the screen. */
function LanguageButton() {
  const next = language() === 'th' ? 'en' : 'th', what = next === 'th' ? 'เปลี่ยนเป็นภาษาไทย' : 'Switch to English';
  return <button className="round language" lang={next} aria-label={what} title={what} onClick={() => speak(next)}>{next === 'th' ? 'ไทย' : 'EN'}</button>;
}

const names: Record<string, Text> = {
  ledger: 'Ledger', payments: 'Payments', settlement: 'Settlement', reconciliation: 'Reconciliation', operations: 'Operations', notifications: 'Notifications',
  sell: 'Sell', sales: 'Receipts', products: 'Products', money: 'Money', drawer: 'Cash drawer', settings: 'Settings',
};
const sections = (role: Role) => ({ merchant: ['sell', 'sales', 'products', 'money', 'settings'], cashier: ['sell', 'sales', 'drawer'] } as Record<string, string[]>)[role] ?? ['ledger', 'payments', 'settlement', 'reconciliation', 'operations'];
/** Pages of the owner that are opened from another page, and the section they belong to. */
const inside: Record<string, string> = { drawer: 'money', payments: 'settings', notifications: 'settings' };
const isShop = (role: Role) => role === 'merchant' || role === 'cashier';
const mayOpen = (role: Role, page = '') => sections(role).includes(page) || (role === 'merchant' && page in inside);

/** What waits behind each section, so nobody has to open all of them to find out. */
function waiting(role: Session['role'], s: Summary | undefined, corrections: number): Record<string, [number, string]> {
  if (!s) return {};
  return {
    ledger: [corrections, t('corrections wait for approval')],
    settlement: [role === 'approver' ? s.settlements_awaiting_approval : s.settlements_awaiting_approval + s.settlements_unresolved, role === 'approver' ? t('wait for your approval') : t('not finished')],
    reconciliation: [s.open_cases, t('open cases')],
    operations: [s.stuck_attempts + s.webhooks_rejected + s.deliveries_dead, t('need attention')],
  };
}

function Staff({ session, page, path, onLeave }: { session: Session; page: string; path: string[]; onLeave: () => void }) {
  const status = useLive(() => get<LedgerStatus>('/v1/admin/ledger/status'), [], 15_000);
  const accounts = useLive(() => get<Account[]>('/v1/admin/ledger/accounts'), [], 3000);
  const summary = useLive(() => get<Summary>('/v1/admin/ops/summary'), [], 3000);
  const adjustments = useLive(() => get<Adjustment[]>('/v1/admin/ledger/adjustments'), [], 5000);
  useEffect(() => { if (accounts.data) setLive(pilesOf(accounts.data)); }, [accounts.data]);
  const counts = waiting(session.role, summary.data, adjustments.data?.filter(a => a.status === 'PROPOSED').length ?? 0);
  return (
    <SharedContext.Provider value={{ status, accounts, summary, adjustments }}>
      <Rail session={session} page={page} counts={counts} onLeave={onLeave} />
      <main key={page} data-page={page}>
        {page === 'payments' && <PaymentsPage id={path[1]} />}
        {page === 'ledger' && <LedgerPage account={path[1]} />}
        {page === 'settlement' && <SettlementPage id={path[1]} />}
        {page === 'reconciliation' && <ReconciliationPage />}
        {page === 'operations' && <OperationsPage />}
      </main>
      <Books data={status.data} error={status.error} />
    </SharedContext.Provider>
  );
}

function Rail({ session, page, title, counts = {}, onLeave }: { session: Session; page: string; title?: string; counts?: Record<string, [number, string]>; onLeave: () => void }) {
  const pages = sections(session.role), home = title ?? 'Settlement Lab';
  return (
    <header className="rail">
      <a href={`/${pages[0]}`} className="brand" title={home} aria-label={home} onClick={e => { e.preventDefault(); go(`/${pages[0]}`); }}><svg viewBox="0 0 40 40" aria-hidden="true"><path d="M3 13A10 10 0 0 1 13 3h5v34h-5A10 10 0 0 1 3 27Z" fill="#6fb0ff" /><path d="M22 3h5a10 10 0 0 1 10 10v14a10 10 0 0 1-10 10h-5Z" fill="#ffc64f" /></svg></a>
      <nav aria-label={t('Sections')}>{pages.map(p => {
        const [n, what] = counts[p] ?? [0, ''];
        return (
          <span key={p} className="tab">
            <Link to={`/${p}`} current={p === page || p === inside[page]} describedBy={n ? `${p}-count` : undefined}>{icons[p]}<span>{t(names[p]!)}</span></Link>
            {n > 0 && <span className="count" aria-hidden="true">{n > 99 ? '99+' : n}</span>}
            {n > 0 && <span id={`${p}-count`} hidden>{n} {what}</span>}
          </span>
        );
      })}</nav>
      <div className="me">
        <div className="who"><strong>{session.name}</strong><span>{words(session.role)}</span></div>
        <LanguageButton />
        <ThemeButton />
        <button className="round" aria-label={t('Sign out')} title={t('Sign out')} onClick={onLeave}>{icons.leave}</button>
      </div>
    </header>
  );
}

function App() {
  useLanguage();
  const [session, setSession] = useState(loadSession);
  const { path } = useLocation();
  const [away, setAway] = useState(false);
  const [shop, setShop] = useState('');
  useEffect(() => { const out = (e: Event) => { setSession(null); setAway((e as CustomEvent<boolean>).detail); }; addEventListener('pse-signed-out', out); return () => removeEventListener('pse-signed-out', out); }, []);
  const page = !session ? undefined : mayOpen(session.role, path[0]) ? path[0]! : sections(session.role)[0]!;
  const place = session && isShop(session.role) ? shop || session.name : 'Settlement Lab', name = page && names[page] ? t(names[page]) : '';
  useEffect(() => { document.title = name ? `${name}, ${place}` : place; }, [name, place]);
  const options = useLive(() => get<Site>('/v1/session/options'), [!!session], 60_000), site = options.data;
  const [stuck, setStuck] = useState('');
  // Someone who followed a link and had to sign in first still arrives where the link pointed.
  const signedIn = (s: Session) => { setSession(s); setAway(false); if (!mayOpen(s.role, path[0])) go(s.role === 'approver' ? '/settlement' : `/${sections(s.role)[0]}`); };
  const leave = async () => {
    let next: string | null = null;
    // A session in a cookie ends when the server says so. Leaving the screen before that would only look like signing out.
    if (session?.token === null) {
      try { next = (await post<{ provider_sign_out_url: string | null }>('/v1/session/end')).provider_sign_out_url; setStuck(''); }
      catch (e) { if (loadSession()) { setStuck((e as Error).message); return; } }
    }
    saveSession(null); setSession(null); go('/');
    if (next) location.assign(next);
  };
  // The town belongs to those who look after everybody's money. At a till it would only be in the way, except where the shop looks at its own.
  const scenic = !session || !isShop(session.role) || page === 'money' || page === 'payments';
  const known = site ?? { single_sign_on: null, staff_keys: true, sandbox: false, shop_accounts: false, needs_setup: false, sign_up: false };
  return (
    <SiteContext.Provider value={known}>
      {scenic && <Backdrop />}
      {!session || !page ? <>{(site || options.error) && <SignIn onDone={signedIn} away={away} />}<div className="corner"><LanguageButton /><ThemeButton /></div></> : (
        <SessionContext.Provider value={session}>
          <div className={`app ${isShop(session.role) ? 'shop' : ''} ${scenic ? '' : 'plain'}`}>
            {isShop(session.role)
              ? <Shop key={session.token ?? session.name} page={page} path={path} onName={setShop} frame={shop => <Rail session={session} title={shop?.name} page={page} onLeave={() => void leave()} />} />
              : <Staff key={session.token ?? session.name} session={session} page={page} path={path} onLeave={() => void leave()} />}
            {stuck && <div className="books unknown" role="alert"><strong>{t('You are still signed in')}</strong><p>{stuck}</p></div>}
          </div>
        </SessionContext.Provider>
      )}
    </SiteContext.Provider>
  );
}

/** A customer with a receipt sees the receipt, and nothing of the console is asked for. */
function Root() {
  useLanguage();
  const { path } = useLocation();
  return path[0] === 'r' && path[1] ? <><PublicReceipt token={path[1]} /><div className="corner"><LanguageButton /></div></> : <App />;
}

applyTheme(stage().night);
createRoot(document.getElementById('root')!).render(<StrictMode><Root /></StrictMode>);
