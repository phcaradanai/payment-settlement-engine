import { createContext, useCallback, useContext, useEffect, useId, useRef, useState, type FormEvent, type MouseEvent, type ReactNode } from 'react';
import { ApiError, type Role, type Session, type Site } from './api';
import { date, many, t, words, type Text } from './i18n';
import { icons } from './icons';
import { setStage } from './stage';

// ---- Routing: the address bar is the only state, so every view can be linked ----
export const go = (path: string) => {
  const from = location.pathname;
  history.pushState(null, '', path);
  window.dispatchEvent(new Event('popstate'));
  // Side by side, choosing another row must not lose your place in the list. Otherwise what you opened starts at the top.
  const samePage = from.split('/')[1] === location.pathname.split('/')[1];
  if (from !== location.pathname && !(samePage && matchMedia('(min-width: 75.01rem)').matches)) scrollTo(0, 0);
};
export function useLocation() {
  const read = () => location.pathname + location.search + location.hash;
  const [value, set] = useState(read);
  useEffect(() => { const on = () => set(read()); addEventListener('popstate', on); return () => removeEventListener('popstate', on); }, []);
  const url = new URL(value, location.origin);
  return { path: url.pathname.split('/').filter(Boolean), query: url.searchParams, hash: url.hash.slice(1) };
}
/** A filter kept in the address bar, so a filtered list can be linked, reloaded and returned to. */
export function useFilter(name: string, initial = ''): [string, (value: string) => void] {
  const { query } = useLocation();
  const set = (value: string) => {
    const url = new URL(location.href);
    if (value === initial) url.searchParams.delete(name); else url.searchParams.set(name, value);
    history.replaceState(null, '', url);
    window.dispatchEvent(new Event('popstate'));
  };
  return [query.get(name) ?? initial, set];
}
export const checked = (times: number) => (times === 0 ? '' : many(times, 'checked once', 'checked {n} times'));
/** Brings a section into view when a link names it, once its content is there. */
export function useArrival(ready: boolean) {
  const { hash } = useLocation();
  useEffect(() => { if (ready && hash) { const e = document.getElementById(hash); (e?.closest('section') ?? e)?.scrollIntoView(); } }, [ready, hash]);
}
export function Link({ to, children, className, current, describedBy }: { to: string; children: ReactNode; className?: string; current?: boolean; describedBy?: string }) {
  return <a href={to} className={className} aria-current={current ? 'page' : undefined} aria-describedby={describedBy} onClick={e => { if (e.metaKey || e.ctrlKey || e.shiftKey) return; e.preventDefault(); go(to); }}>{children}</a>;
}

export const SessionContext = createContext<Session>(null!);
export const SiteContext = createContext<Site>({ single_sign_on: null, staff_keys: true, sandbox: true, shop_accounts: false, needs_setup: false, sign_up: false });
export const useSite = () => useContext(SiteContext);
export const useRole = (...roles: Role[]) => roles.includes(useContext(SessionContext).role);

// ---- Data ----
/** `keep` leaves the old rows in place while a filter or a longer list loads. Without it, a change of subject never shows the previous one. */
export function useLive<T>(load: () => Promise<T>, deps: unknown[], every = 3000, keep = false) {
  const [data, setData] = useState<T>();
  const [error, setError] = useState<string>();
  const latest = useRef(load);
  latest.current = load;
  const asked = useRef(0), shown = useRef(0), waiting = useRef(0);
  const refresh = useCallback(async () => {
    const mine = ++asked.current;
    // Dropped only when a newer answer is already on screen. Dropping it when a newer question was asked would
    // leave the page empty for as long as answers take longer than the time between two questions.
    const show = (apply: () => void) => { if (mine > shown.current) { shown.current = mine; apply(); } };
    waiting.current++;
    try { const d = await latest.current(); show(() => { setData(d); setError(undefined); }); }
    catch (e) { show(() => setError((e as Error).message)); }
    finally { waiting.current--; }
  }, []);
  useEffect(() => {
    if (!keep) setData(undefined);
    void refresh();
    const timer = setInterval(() => { if (!document.hidden && waiting.current === 0) void refresh(); }, every);
    // Whatever was asked until now was about the previous subject.
    return () => { clearInterval(timer); shown.current = asked.current; };
    // eslint-disable-next-line
  }, deps);
  return { data, error, refresh };
}

/** Runs one action at a time and keeps its outcome in words next to the button. */
export function useAction() {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; bad: boolean }>();
  const run = async (work: () => Promise<string | void>) => {
    if (busy) return;
    setBusy(true);
    setMessage(undefined);
    try { const text = await work(); if (text) setMessage({ text, bad: false }); }
    catch (e) { setMessage({ text: e instanceof ApiError && e.status >= 500 ? `${e.message} ${t('Request {id}', { id: e.requestId ?? '' })}` : (e as Error).message, bad: true }); }
    finally { setBusy(false); }
  };
  return { busy, run, message, note: <p className={message?.bad ? 'note bad' : 'note'} role="status">{message?.text}</p> };
}

/**
 * One key per intention, not per click. Pressing "Capture" twice, or again after a failed reply, repeats the same request.
 */
const keys = new Map<string, string>();
export const keyFor = (intention: string) => { let k = keys.get(intention); if (!k) keys.set(intention, (k = crypto.randomUUID())); return k; };
export const forgetKey = (intention: string) => keys.delete(intention);

// ---- Formatting ----
export const money = (minor: number) => `${minor < 0 ? '\u2212' : ''}${Math.floor(Math.abs(minor) / 100).toLocaleString('en-US')}.${String(Math.abs(minor) % 100).padStart(2, '0')}`;
/** A Thai keyboard has digits of its own, and they mean the same. */
export const digits = (text: string) => text.replace(/[๐-๙]/g, d => String(d.charCodeAt(0) - 0x0e50));
export const parseMoney = (text: string) => { const m = /^\s*(\d{1,8})(?:\.(\d{1,2}))?\s*$/.exec(digits(text).replaceAll(',', '')); return m ? Number(m[1]) * 100 + Number((m[2] ?? '').padEnd(2, '0')) : null; };
export const time = (iso: string | null) => (iso ? date(iso, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '');
/** In a list the hour says enough about today, and the day about everything before. What is opened gives the full time. */
export const when = (iso: string) => { const d = new Date(iso); return d.toDateString() === new Date().toDateString() ? date(d, { hour: '2-digit', minute: '2-digit' }) : date(d, { day: 'numeric', month: 'short', ...(d.getFullYear() !== new Date().getFullYear() && { year: 'numeric' }) }); };
export const clock = (iso: string) => date(iso, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
export const short = (id: string) => id.slice(-8);
export { words };
export const accountName = (code: string, merchant: string | null) => (merchant ? t(code.startsWith('merchant_receivable') ? 'Owed by {name}' : 'Payable to {name}', { name: merchant }) : ({ provider_clearing: t('Provider clearing'), bank_clearing: t('Bank clearing'), fee_revenue: t('Fee revenue'), platform_funds: t('Our own money') } as Record<string, string>)[code.split(':')[0]!] ?? code);

const tones: Record<string, string> = {
  CAPTURED: 'done', PAID: 'done', SUCCEEDED: 'done', DELIVERED: 'done', PROCESSED: 'done', MATCHED: 'done', POSTED: 'done', RESOLVED: 'done', OK: 'done',
  FAILED: 'bad', DECLINED: 'bad', DEAD: 'bad', CONFLICT: 'bad', UNMATCHED: 'bad', DENIED: 'bad',
  UNKNOWN: 'wait', PENDING: 'wait', AUTH_PENDING: 'wait', CAPTURE_PENDING: 'wait', VOID_PENDING: 'wait', PROCESSING: 'wait', LOCKED: 'wait', OPEN: 'wait', PROPOSED: 'wait', RECEIVED: 'wait',
};
const labels: Record<string, Text> = { AUTH_PENDING: 'Authorizing', CAPTURE_PENDING: 'Capturing', VOID_PENDING: 'Voiding', LOCKED: 'Approved', UNKNOWN: 'Outcome unknown', DEAD: 'Gave up' };
export const stateName = (value: string) => (labels[value] ? t(labels[value]) : words(value));
export const Status = ({ value, label }: { value: string; label?: string }) => <span className={`status ${tones[value] ?? 'idle'}`}>{label ?? stateName(value)}</span>;

// ---- The spine: two sides around a centre line, the picture this console is built on ----
/** A side can also say something that is not an amount, such as a status. It then has no beam. */
export interface Slice { label: ReactNode; amount: number | null; key: string; onPoint?: (over: boolean) => void }
/** Drawn to one scale. Balanced sides reach equally far; a mismatch is visibly lopsided. In a list, `most` is its largest amount, so that a big one also looks bigger than a small one. */
export function Spine({ left, right, leftTitle, rightTitle, most = 1 }: { left: Slice[]; right: Slice[]; leftTitle: string; rightTitle: string; most?: number }) {
  const sum = (s: Slice[]) => s.reduce((n, x) => n + (x.amount ?? 0), 0);
  const scale = Math.max(sum(left), sum(right), most);
  const side = (slices: Slice[], name: 'left' | 'right', title: string) => (
    <div className={`side ${name}`}>
      <ul aria-label={title}>
        {slices.map(s => <li key={s.key} onPointerEnter={() => s.onPoint?.(true)} onPointerLeave={() => s.onPoint?.(false)}><span className="what">{s.label}</span>{s.amount !== null && <span className="amount">{money(s.amount)}</span>}</li>)}
        {slices.length === 0 && <li className="none"><span className="what">{t('No record')}</span></li>}
      </ul>
      <div className="beam" aria-hidden="true">{slices.map(s => s.amount !== null && s.amount > 0 && <i key={s.key} style={{ width: `${(100 * s.amount) / scale}%` }} />)}</div>
    </div>
  );
  return <div className="spine">{side(left, 'left', leftTitle)}{side(right, 'right', rightTitle)}</div>;
}

// ---- Steps: how far something has come, and what happens next ----
export type StepState = 'done' | 'now' | 'busy' | 'stopped' | 'ahead';
/** `children` says in words where it stands. The marks only make that quicker to see. */
export function Steps({ label, steps, children }: { label: string; steps: [name: string, state: StepState][]; children: ReactNode }) {
  const said: Record<StepState, string> = { done: t('done'), now: t('reached'), busy: t('in progress'), stopped: t('stopped here'), ahead: t('not yet') };
  return (
    <div className="steps">
      <ol aria-label={label}>{steps.map(([name, state]) => <li key={name} className={state} aria-current={state === 'now' || state === 'busy' ? 'step' : undefined}><span>{name}</span><span className="hidden">, {said[state]}</span></li>)}</ol>
      <div className="standing">{children}</div>
    </div>
  );
}

// ---- Page frame ----
/** The top of a page: its name, how things stand, and what to do about it. */
export const Say = ({ title, children, action }: { title: string; children?: ReactNode; action?: ReactNode }) => (
  <div className="say"><h1>{title}</h1>{children && <p>{children}</p>}{action && <div className="row">{action}</div>}</div>
);
/** What the panels leave free. The town turns so that what matters lies here. */
export const View = ({ children }: { children?: ReactNode }) => (
  <div className="view"><div className="open" data-view aria-hidden="true" />{children}{useSite().sandbox && <p className="synthetic">{t('Simulated data. No real money.')}</p>}</div>
);
/** The top of something that was opened: its name, and the way back. */
export const Top = ({ id, name, to, back }: { id: string; name: ReactNode; to: string; back: string }) => (
  <div className="title top"><h2 id={id}>{name}</h2><a href={to} className="close" aria-label={back} title={back} onClick={e => { if (e.metaKey || e.ctrlKey || e.shiftKey) return; e.preventDefault(); go(to); }}>{icons.close}</a></div>
);

// ---- Lists and choices ----
/** One thing in a list. The link stays for the keyboard; the whole row is the target for the pointer. `place` lights up its building in the town. */
export function Item({ to, name, note, end, mark = 'idle', picture, current, place, children }: { to?: string; name: ReactNode; note?: ReactNode; end?: ReactNode; mark?: string; picture?: ReactNode; current?: boolean; place?: string; children?: ReactNode }) {
  const open = (e: MouseEvent) => { if (to && !(e.target as HTMLElement).closest('a, button, input, select, label') && !getSelection()?.toString()) go(to); };
  const point = (over: boolean) => { if (place) setStage({ point: over ? place : '' }); };
  const tone = tones[mark] ?? (mark in icons ? mark : 'idle');
  return (
    <li className={`item ${to ? 'opens' : ''} ${current ? 'selected' : ''}`} onClick={open} onPointerEnter={() => point(true)} onPointerLeave={() => point(false)}>
      {picture ?? <span className={`mark ${tone}`} aria-hidden="true">{icons[tone]}</span>}
      <span className="what">{to ? <Link to={to} current={current}>{name}</Link> : <span>{name}</span>}{note && <span className="caption">{note}</span>}</span>
      <span className="end">{end}</span>
      {children && <div className="more">{children}</div>}
    </li>
  );
}
export const Items = ({ label, children }: { label: string; children: ReactNode }) => <ul className="items" aria-label={label}>{children}</ul>;
/** One out of a few, all of them in sight. */
export function Choice({ label, value, options, onChange }: { label: string; value: string; options: [value: string, name: string][]; onChange: (value: string) => void }) {
  const name = useId();
  return <fieldset><legend className="hidden">{label}</legend><div className="choice">{options.map(([v, text]) => <label key={v}><input type="radio" name={name} checked={v === value} onChange={() => onChange(v)} /><span>{text}</span></label>)}</div></fieldset>;
}

// ---- Small pieces ----
/** Lists are live, so they stay short until someone asks for more. What is left out is always said. */
export function useMore(step: number, max = 500) {
  const [limit, setLimit] = useState(step);
  const more = (shown = 0, beyond = '') => shown >= limit && (limit < max
    ? <p className="row"><button className="plain" onClick={() => setLimit(Math.min(max, limit * 3))}>{t('Show more')}</button><span className="caption">{t('The newest {n} are shown.', { n: limit })}</span></p>
    : <p className="caption">{t('The newest {n} are shown.', { n: max })} {beyond}</p>);
  return [limit, more] as const;
}
export const Empty = ({ children }: { children: ReactNode }) => <p className="empty">{children}</p>;
export function Load({ state, children }: { state: { data?: unknown; error?: string }; children: ReactNode }) {
  if (state.error && state.data === undefined) return <p className="note bad" role="alert">{state.error}</p>;
  if (state.data === undefined) return <div className="loading" role="status"><span className="hidden">{t('Loading')}</span><i /><i /><i /></div>;
  return <>{state.error && <p className="note bad" role="alert">{t('Showing older data.')} {state.error}</p>}{children}</>;
}
/** `minor` names the columns, counted from 1, that a phone leaves out so that the rest fits. They stay one tap away. */
export function Table({ head, children, label, minor = [] }: { head: (string | [string, 'num'])[]; children: ReactNode; label: string; minor?: number[] }) {
  const [all, setAll] = useState(false);
  return (
    <div>
      <div className={['scroll', ...(all ? [] : minor.map(n => `minor-${n}`))].join(' ')} tabIndex={0} role="region" aria-label={label}>
        <table><thead><tr>{head.map((h, i) => (Array.isArray(h) ? <th key={i} className="num">{h[0]}</th> : <th key={i}>{h}</th>))}</tr></thead><tbody>{children}</tbody></table>
      </div>
      {minor.length > 0 && <button className="link columns" onClick={() => setAll(!all)}>{all ? t('Show fewer columns') : t('Show every column')}</button>}
    </div>
  );
}
/** For lists that are cut without a way to ask for more: says so. */
export const Cut = ({ shown, of, children }: { shown: number; of: number; children?: ReactNode }) => (of > shown ? <p className="caption">{t('{shown} of {of} are shown.', { shown, of })} {children}</p> : null);
export function ReasonForm({ label, action, onDone, danger }: { label: string; action: (reason: string) => Promise<string | void>; onDone: () => void; danger?: boolean }) {
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const { busy, run, note } = useAction();
  if (!open) return <button className={danger ? 'plain danger' : 'plain'} onClick={() => setOpen(true)}>{label}</button>;
  const submit = (e: FormEvent) => { e.preventDefault(); void run(async () => { const text = await action(reason); setOpen(false); setReason(''); onDone(); return text; }); };
  return (
    <form className="reason" onSubmit={submit}>
      <label>{t('Reason, kept in the audit trail')}<input autoFocus value={reason} minLength={5} maxLength={500} required onChange={e => setReason(e.target.value)} /></label>
      <div className="row"><button disabled={busy}>{label}</button><button type="button" className="plain" onClick={() => setOpen(false)}>{t('Keep as is')}</button></div>
      {note}
    </form>
  );
}
