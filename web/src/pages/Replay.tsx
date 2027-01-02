import { useEffect, useState, type ReactNode } from 'react';
import { get, type Account, type Journal } from '../api';
import { language, t } from '../i18n';
import { icons } from '../icons';
import { pilesOf, setPast } from '../stage';
import { money, time, useAction, words } from '../ui';

const MOST = 500;
interface Past { accounts: Account[]; journals: Journal[]; /** Balances before the first journal, then after each. */ stands: Map<string, number>[]; /** The largest pile, and the most we ever held, over all of them. */ most: number; widest: number }
/** The accounts as they stood at one journal. */
export interface Then { accounts: Account[]; widest: number; when: string }

const put = (accounts: Account[], stand: Map<string, number>) => accounts.map(a => { const n = stand.get(a.id) ?? 0, net = a.normal_side === 'D' ? n : -n; return { ...a, balance_minor: n, debit_minor: Math.max(0, net), credit_minor: Math.max(0, -net) }; });

/** Journals never change, so the books can be put back to any of them: today's balances, minus everything posted since. */
async function load(): Promise<Past> {
  for (let tries = 0; ; tries++) {
    const accounts = await get<Account[]>('/v1/admin/ledger/accounts');
    const journals = (await get<Journal[]>(`/v1/admin/ledger/journals?limit=${MOST}`)).reverse();
    // The two answers have to be about the same moment. If something was posted in between, ask again.
    const after = await get<Account[]>('/v1/admin/ledger/accounts');
    if (accounts.length !== after.length || accounts.some((a, i) => a.debit_minor !== after[i]?.debit_minor || a.credit_minor !== after[i]?.credit_minor)) {
      if (tries < 4) continue;
      throw new Error(t('New journals keep coming in, so the past cannot be put together. Try again in a moment.'));
    }
    const sides = new Map(accounts.map(a => [a.id, a.normal_side]));
    const apply = (from: Map<string, number>, j: Journal, sign: 1 | -1) => { const to = new Map(from); for (const p of j.postings) to.set(p.account_id, (to.get(p.account_id) ?? 0) + (p.side === sides.get(p.account_id) ? sign : -sign) * p.amount_minor); return to; };
    const stands = [new Map(accounts.map(a => [a.id, a.balance_minor]))];
    for (const j of [...journals].reverse()) stands.unshift(apply(stands[0]!, j, -1));
    // Known in advance, so that a coin and a length are worth the same from the first journal to the last.
    let most = 0, widest = 0;
    for (const s of stands) {
      const then = put(accounts, s);
      for (const p of pilesOf(then)) most = Math.max(most, Math.abs(p.minor));
      widest = Math.max(widest, then.reduce((n, a) => n + a.debit_minor, 0));
    }
    return { accounts, journals, stands, most, widest };
  }
}

/** `said` and `children` stand here while nothing is played. `onStand` hears which books are shown, and nothing once it is today again. */
export function Replay({ said, children, onStand }: { said: ReactNode; children: ReactNode; onStand: (then?: Then) => void }) {
  const [past, setPastBooks] = useState<Past>();
  const [at, setAt] = useState(0);
  const [playing, setPlaying] = useState(false);
  const { busy, run, note } = useAction();
  const last = past?.journals.length ?? 0;
  const j = past?.journals[at - 1];
  const first = last === MOST ? t('before the last {n} journals', { n: MOST }) : t('before the first journal');
  useEffect(() => {
    if (!past) return;
    const accounts = put(past.accounts, past.stands[at]!);
    setPast(pilesOf(accounts), past.most);
    onStand({ accounts, widest: past.widest, when: j ? t('after journal {n}', { n: j.seq }) : first });
    // The names in the town and the words above the accounts are handed over from here, so they are handed over again in the other language.
  }, [past, at, language()]);
  useEffect(() => () => { setPast(null); onStand(); }, []);
  useEffect(() => {
    if (!playing) return;
    if (at >= last) { setPlaying(false); return; }
    const next = setTimeout(() => setAt(at + 1), at === 0 ? 900 : Math.min(750, Math.max(110, 45_000 / last)));
    return () => clearTimeout(next);
  }, [playing, at, last]);
  const start = () => run(async () => { const p = await load(); if (p.journals.length === 0) return t('Nothing has been posted yet.'); setPastBooks(p); setAt(0); setPlaying(true); });
  if (!past) return (
    <div className="player">
      <button className="round" aria-label={t('Replay the books')} title={t('Replay the books')} disabled={busy} onClick={() => void start()}>{icons.play}</button>
      <div><strong>{t('Replay the books')}</strong>{said}</div>
      {children}
      {note}
    </div>
  );
  const verb = playing ? t('Pause') : at >= last ? t('Play again') : t('Play');
  return (
    <section className="player" aria-label={t('Replay of the books')}>
      <button className="round" aria-label={verb} title={verb} onClick={() => { if (at >= last) setAt(0); setPlaying(!playing); }}>{playing ? icons.pause : icons.play}</button>
      <div>
        {j ? <><strong>{words(j.purpose)}, {money(j.total_minor)}</strong><span className="caption">{t('Journal {n}, {time}', { n: j.seq, time: time(j.created_at) })}</span></>
          : <strong>{first[0]!.toUpperCase() + first.slice(1)}</strong>}
        <input type="range" min={0} max={last} value={at} aria-label={t('Journal to go back to')} aria-valuetext={j ? t('Journal {n}, {kind}, {amount} baht', { n: j.seq, kind: words(j.purpose), amount: money(j.total_minor) }) : t('Before the first one')} onPointerDown={() => setPlaying(false)} onChange={e => { setPlaying(false); setAt(Number(e.target.value)); }} />
      </div>
      <button className="plain" onClick={() => { setPlaying(false); setPastBooks(undefined); setPast(null); onStand(); }}>{t('Back to now')}</button>
    </section>
  );
}
