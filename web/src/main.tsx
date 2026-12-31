import '@fontsource-variable/anuphan';
import '@fontsource-variable/mona-sans/wdth.css';
import './styles.css';
import { StrictMode, useEffect, useState, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import { get, loadSession, post, saveSession, type Account, type Adjustment, type Caller, type LedgerStatus, type Session, type Site, type Summary } from './api';
import { icons } from './icons';
import { SharedContext, type Shared } from './shared';
import { applyTheme, nobodysMoney, pilesOf, pilesOfPayment, setLive, setStage, stage, useFocus, useStage } from './stage';
import { Backdrop } from './Backdrop';
import { Link, SessionContext, SiteContext, View, clock, go, useLive, useLocation, useSite, words } from './ui';
import { LedgerPage } from './pages/Ledger';
import { NotificationsPage } from './pages/Notifications';
import { OperationsPage } from './pages/Operations';
import { PaymentsPage } from './pages/Payments';
import { ReconciliationPage } from './pages/Reconciliation';
import { SettlementPage } from './pages/Settlement';

const duties: Record<string, string> = {
  merchant: 'Take payments and refund them',
  operator: 'Match statements, prepare settlements',
  approver: 'Approve what someone else prepared',
  auditor: 'Read everything, change nothing',
};

/** What a payment of 100.00 baht leaves behind, before anyone has signed in and there are real books to draw. */
const example = pilesOfPayment({ captured_minor: 10_000, refunded_minor: 0, fee_minor: 300, fee_reversed_minor: 0, merchant_net_minor: 9_700, provider_settled_at: null }, { key: 'm-example', name: 'Mango Stall' }, false);
/** The places each person looks after. */
const places = (p: Session): string[] => ({ merchant: [`name-${p.name.replaceAll(' ', '-')}`], operator: ['provider'], approver: ['bank'], auditor: [] })[p.role] ?? [];

/** Why the company's sign-in came back without letting someone in. */
const refusals: Record<string, string> = {
  unreachable: "The company's sign-in service cannot be reached right now. Try again in a moment.",
  no_role: 'Your account has no role here. Ask the person who manages access to give you one.',
  several_roles: 'Your account has more than one role here. Preparing a payout and approving it have to stay with different people, so ask to keep only one.',
  second_factor_required: 'You signed in without a second factor. Set one up for your account, then sign in again.',
  account_disabled: 'Your account is locked out of this system. Ask an approver.',
  sign_in_again: 'You were away for a while, so your company has to ask again who you are. Sign in once more.',
};

function SignIn({ onDone, away }: { onDone: (s: Session) => void; away: boolean }) {
  const [personas, setPersonas] = useState<Session[]>([]);
  const [token, setToken] = useState('');
  const site = useSite();
  const { query } = useLocation();
  const refused = query.get('sign_in');
  const [error, setError] = useState('');
  const [look, setLook] = useState<string[]>([]);
  useFocus(...look);
  useEffect(() => { get<Session[]>('/v1/sandbox/personas').then(setPersonas, () => setPersonas([])); }, []);
  useEffect(() => {
    const others = personas.filter(p => p.role === 'merchant' && p.name !== 'Mango Stall').slice(0, 3).map(p => ({ ...pilesOfPayment(nobodysMoney, { key: p.name, name: p.name }, false)[2]! }));
    setStage({ piles: [...example, ...others], books: 'level', most: 0, about: 'example' });
  }, [personas]);
  // Someone who comes back from the company's sign-in has a session in a cookie. Only the API can tell.
  const company = site.single_sign_on;
  useEffect(() => { if (company && !refused) get<Caller>('/v1/me').then(({ name, role }) => { const session = { name, role, token: null }; saveSession(session); onDone(session); }, () => {}); }, [company, refused]); // eslint-disable-line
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
  return (
    <main className="signin">
      <section aria-labelledby="who" className="panel">
        <div className="say">
          <h1>Settlement Lab</h1>
          <p>Follow every baht from the customer's card to the merchant's bank account. {site.sandbox ? 'A payment processor with real double-entry books, and made-up money.' : 'Every payment is kept in double-entry books.'}</p>
        </div>
        <section>
          <h2 id="who">{company && personas.length === 0 ? 'Sign in' : 'Choose who you are'}</h2>
          {refused && <p className="note bad" role="alert">{refusals[refused] ?? 'The sign-in did not finish. Try again.'}</p>}
          {away && !refused && <p className="note" role="status">You were signed out because nothing happened here for a while, or because your day was over. Sign in again to go on where you were.</p>}
          {company && <button className="large" onClick={toCompany}>Sign in with {company}</button>}
          {personas.length > 0 && <ul className="personas" onMouseLeave={() => setLook([])}>{personas.map(p => (
            <li key={p.name}><button onClick={() => void enter(p.token!)} onMouseEnter={() => setLook(places(p))} onFocus={() => setLook(places(p))}><span className={`mark ${p.role === 'merchant' ? 'owe' : ''}`}>{icons[p.role === 'merchant' ? 'shop' : p.role]}</span><span><strong>{p.name}</strong><span className="duty">{duties[p.role]}</span></span>{icons.on}</button></li>
          ))}</ul>}
        </section>
        <form onSubmit={e => { e.preventDefault(); void enter(token); }}>
          <label>{site.staff_keys ? 'Or paste an API key' : 'Merchants: paste your API key'}<input value={token} autoComplete="off" spellCheck={false} onChange={e => setToken(e.target.value.trim())} /></label>
          <button disabled={!token}>Sign in</button>
        </form>
        {error && <p className="note bad" role="alert">{error}</p>}
      </section>
      <View><p className="chip">This is one payment of 100.00 baht. On the left, what we hold: 100.00 at the card provider. On the right, whom it belongs to: 97.00 to Mango Stall, and 3.00 is our fee.</p></View>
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
  if (broken.length) return <div className="books broken" role="alert"><strong>The books are broken</strong><p>{broken.map(b => words(b.check)).join(', ')}</p></div>;
  if (unknown) return <div className="books unknown" role="alert"><strong>The books cannot be checked</strong><p>{error} {data ? `They balanced at ${clock(data.checked_at)}.` : ''}</p></div>;
  return <div className="books" title={`${data!.checks.length} checks passed at ${clock(data!.checked_at)}`}>The books balance</div>;
}

function ThemeButton() {
  const { night } = useStage();
  return <button className="round" aria-label={night ? 'Switch to day' : 'Switch to night'} title={night ? 'Switch to day' : 'Switch to night'} onClick={() => applyTheme(!night, true)}>{night ? icons.day : icons.night}</button>;
}

const sections = (role: Session['role']) => (role === 'merchant' ? ['payments', 'notifications'] : ['ledger', 'payments', 'settlement', 'reconciliation', 'operations']);

/** What waits behind each section, so nobody has to open all of them to find out. */
function waiting(role: Session['role'], s: Summary | undefined, corrections: number): Record<string, [number, string]> {
  if (!s) return {};
  return {
    ledger: [corrections, 'corrections wait for approval'],
    settlement: [role === 'approver' ? s.settlements_awaiting_approval : s.settlements_awaiting_approval + s.settlements_unresolved, role === 'approver' ? 'wait for your approval' : 'not finished'],
    reconciliation: [s.open_cases, 'open cases'],
    operations: [s.stuck_attempts + s.webhooks_rejected + s.deliveries_dead, 'need attention'],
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

function Rail({ session, page, counts = {}, onLeave }: { session: Session; page: string; counts?: Record<string, [number, string]>; onLeave: () => void }) {
  const pages = sections(session.role);
  return (
    <header className="rail">
      <a href={`/${pages[0]}`} className="brand" title="Settlement Lab" aria-label="Settlement Lab" onClick={e => { e.preventDefault(); go(`/${pages[0]}`); }}><svg viewBox="0 0 40 40" aria-hidden="true"><path d="M3 13A10 10 0 0 1 13 3h5v34h-5A10 10 0 0 1 3 27Z" fill="#6fb0ff" /><path d="M22 3h5a10 10 0 0 1 10 10v14a10 10 0 0 1-10 10h-5Z" fill="#ffc64f" /></svg></a>
      {pages.length > 1 && <nav aria-label="Sections">{pages.map(p => {
        const [n, what] = counts[p] ?? [0, ''];
        return (
          <span key={p} className="tab">
            <Link to={`/${p}`} current={p === page} describedBy={n ? `${p}-count` : undefined}>{icons[p]}<span>{words(p)}</span></Link>
            {n > 0 && <span className="count" aria-hidden="true">{n > 99 ? '99+' : n}</span>}
            {n > 0 && <span id={`${p}-count`} hidden>{n} {what}</span>}
          </span>
        );
      })}</nav>}
      <div className="me">
        <div className="who"><strong>{session.name}</strong><span>{words(session.role)}</span></div>
        <ThemeButton />
        <button className="round" aria-label="Sign out" title="Sign out" onClick={onLeave}>{icons.leave}</button>
      </div>
    </header>
  );
}

function App() {
  const [session, setSession] = useState(loadSession);
  const { path } = useLocation();
  const [away, setAway] = useState(false);
  useEffect(() => { const out = (e: Event) => { setSession(null); setAway((e as CustomEvent<boolean>).detail); }; addEventListener('pse-signed-out', out); return () => removeEventListener('pse-signed-out', out); }, []);
  const pages = session ? sections(session.role) : [];
  const page = pages.includes(path[0] ?? '') ? path[0]! : pages[0];
  useEffect(() => { document.title = page ? `${words(page)}, Settlement Lab` : 'Settlement Lab'; }, [page]);
  const site = useLive(() => get<Site>('/v1/session/options'), [], 60_000).data;
  const [stuck, setStuck] = useState('');
  // Someone who followed a link and had to sign in first still arrives where the link pointed.
  const signedIn = (s: Session) => { setSession(s); setAway(false); if (!sections(s.role).includes(path[0] ?? '')) go(s.role === 'merchant' ? '/payments' : s.role === 'approver' ? '/settlement' : '/ledger'); };
  const around = (children: ReactNode) => <SiteContext.Provider value={site ?? { single_sign_on: null, staff_keys: true, sandbox: true }}>{children}</SiteContext.Provider>;
  if (!session || !page) return around(<><SignIn onDone={signedIn} away={away} /><div className="corner"><ThemeButton /></div></>);
  const leave = async () => {
    let next: string | null = null;
    // A session in a cookie ends when the server says so. Leaving the screen before that would only look like signing out.
    if (session.token === null) {
      try { next = (await post<{ provider_sign_out_url: string | null }>('/v1/session/end')).provider_sign_out_url; setStuck(''); }
      catch (e) { if (loadSession()) { setStuck((e as Error).message); return; } }
    }
    saveSession(null); setSession(null); go('/');
    if (next) location.assign(next);
  };
  return around(
    <SessionContext.Provider value={session}>
      <div className="app">
        {session.role === 'merchant'
          ? <><Rail session={session} page={page} onLeave={() => void leave()} /><main key={page} data-page={page === 'payments' ? 'shop' : page}>{page === 'payments' ? <PaymentsPage id={path[1]} /> : <NotificationsPage />}</main></>
          : <Staff key={session.token ?? session.name} session={session} page={page} path={path} onLeave={() => void leave()} />}
        {stuck && <div className="books unknown" role="alert"><strong>You are still signed in</strong><p>{stuck}</p></div>}
      </div>
    </SessionContext.Provider>
  );
}

applyTheme(stage().night);
createRoot(document.getElementById('root')!).render(<StrictMode><Backdrop /><App /></StrictMode>);
