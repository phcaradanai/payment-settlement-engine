import { useEffect, useRef, useSyncExternalStore } from 'react';
import type { Account, Category, Payment } from './api';
import { t } from './i18n';

/**
 * What the town in the background is told. Pages say where to look and the ledger says how much lies where.
 * The town only draws this. Nothing in the console depends on it being there.
 */
export interface Pile {
  key: string; kind: 'provider' | 'bank' | 'fees' | 'merchant'; name: string;
  /** What we hold, or what someone is owed. Below zero when it is the other way round. */
  minor: number; to?: string;
  /** What a shop sells. Decides what its building looks like. */
  category?: Category;
  /** Everything this shop has earned so far, in satang. Decides how large its building is next to the others. */
  turnover?: number;
}
export interface Stage {
  piles: Pile[];
  /** Keys of the places to look at. None means the whole town. */
  focus: string[];
  /** Debits minus credits of the whole ledger, and whether anyone could check. A town whose books do not balance stands crooked. */
  books: 'level' | 'left' | 'right' | 'unknown';
  night: boolean;
  /** The largest amount that is going to be drawn, so that a coin keeps its value while the past is played. */
  most: number;
  /** What the amounts are about: the ledger now, its past, or one payment. Coins only travel between two pictures of the same thing. */
  about: string;
  /** The account under the pointer in a list. Its building lights up. */
  point: string;
}

const THEME = 'pse-theme';
let state: Stage = { piles: [], focus: [], books: 'level', night: localStorage.getItem(THEME) === 'night', most: 0, about: '', point: '' };
const listeners = new Set<() => void>();
const subscribe = (f: () => void) => { listeners.add(f); return () => { listeners.delete(f); }; };
export const stage = () => state;
export function setStage(change: Partial<Stage>) {
  if (Object.entries(change).every(([k, v]) => JSON.stringify(state[k as keyof Stage]) === JSON.stringify(v))) return;
  state = { ...state, ...change };
  listeners.forEach(f => f());
}
export const useStage = () => useSyncExternalStore(subscribe, stage);

/** The ledger as it is now. Kept aside while someone looks at the past, and drawn again afterwards. */
let live: Pile[] = [], past = false;
export function setLive(piles: Pile[]) { live = piles; if (!past) setStage({ piles, most: 0, about: 'now' }); }
export function setPast(piles: Pile[] | null, most = 0) { past = piles !== null; setStage({ piles: piles ?? live, most, about: past ? 'past' : 'now' }); }

export function applyTheme(night: boolean, remember = false) {
  document.documentElement.dataset.theme = night ? 'night' : 'day';
  document.querySelector('meta[name=theme-color]')?.setAttribute('content', night ? '#14294b' : '#9cc7f8');
  if (remember) localStorage.setItem(THEME, night ? 'night' : 'day');
  setStage({ night });
}

/** While the page that asks is open, the town looks at these places. What was opened last decides, and what lies under it takes over again when it closes. */
const asked = new Map<object, string>();
export function useFocus(...keys: (string | undefined)[]) {
  const me = useRef({}).current, list = keys.filter(Boolean).join(' ');
  useEffect(() => {
    const look = () => setStage({ focus: [...asked.values()].findLast(Boolean)?.split(' ') ?? [] });
    asked.set(me, list);
    look();
    return () => { asked.delete(me); look(); };
  }, [me, list]);
}

const kinds: Record<string, Pile['kind']> = { PROVIDER_CLEARING: 'provider', BANK_CLEARING: 'bank', FEE_REVENUE: 'fees', MERCHANT_PAYABLE: 'merchant' };
const nameOf = (kind: Pile['kind']) => ({ provider: t('Card provider'), bank: t('Our bank'), fees: t('Our fees'), merchant: '' })[kind];
export const keyOf = (a: Account) => (a.merchant_id ? `m-${a.merchant_id}` : kinds[a.type] ?? 'fees');
/** One place for each account. The market has room for twelve shops. With more merchants the last place is a hall that all the others share, so that both sides still add up. */
const ROOM = 12;
/** What a merchant owes us is taken off what we owe them, and our own money lies with our fees: one pile, one owner. */
const into: Record<string, [Pile['kind'], 1 | -1]> = { MERCHANT_RECEIVABLE: ['merchant', -1], PLATFORM_FUNDS: ['fees', 1] };
export function pilesOf(accounts: Account[]): Pile[] {
  const all = accounts.filter(a => kinds[a.type]).map((a): Pile => ({ key: keyOf(a), kind: kinds[a.type]!, name: a.merchant_name ?? nameOf(kinds[a.type]!), minor: a.balance_minor, to: `/ledger/${a.id}`, ...(a.merchant_category && { category: a.merchant_category, turnover: a.credit_minor }) }));
  for (const a of accounts) {
    const [kind, sign] = into[a.type] ?? [], pile = kind && all.find(p => p.key === (kind === 'merchant' ? `m-${a.merchant_id}` : kind));
    if (pile) pile.minor += sign! * a.balance_minor;
  }
  const shops = all.filter(p => p.kind === 'merchant');
  if (shops.length <= ROOM) return all;
  const others = shops.slice(ROOM - 1);
  return [...all.filter(p => !others.includes(p)), { key: 'others', kind: 'merchant', name: t('{n} other shops', { n: others.length }), minor: others.reduce((n, p) => n + p.minor, 0) }];
}

export const nobodysMoney: Pick<Payment, 'captured_minor' | 'refunded_minor' | 'fee_minor' | 'fee_reversed_minor' | 'merchant_net_minor' | 'provider_settled_at'> = { captured_minor: 0, refunded_minor: 0, fee_minor: 0, fee_reversed_minor: 0, merchant_net_minor: 0, provider_settled_at: null };
/** Where the money of a single payment is. All a merchant may see, and enough for the example on the sign-in page. `late` is what the merchant owes back, because it was refunded after it had been paid out. */
export function pilesOfPayment(p: Pick<Payment, 'captured_minor' | 'refunded_minor' | 'fee_minor' | 'fee_reversed_minor' | 'merchant_net_minor' | 'provider_settled_at'>, merchant: { key: string; name: string; category?: Category }, paidOut: boolean, late = 0): Pile[] {
  const fee = p.fee_minor - p.fee_reversed_minor, held = p.captured_minor - p.refunded_minor;
  return [
    { key: 'provider', kind: 'provider', name: nameOf('provider'), minor: p.provider_settled_at ? 0 : held },
    { key: 'bank', kind: 'bank', name: nameOf('bank'), minor: p.provider_settled_at ? (paidOut ? fee - late : held) : 0 },
    { ...merchant, kind: 'merchant', minor: paidOut ? -late : p.merchant_net_minor },
    { key: 'fees', kind: 'fees', name: nameOf('fees'), minor: fee },
  ];
}
