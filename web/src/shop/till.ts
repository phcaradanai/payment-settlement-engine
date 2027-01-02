import { createContext, useContext, useSyncExternalStore } from 'react';
import type { Category, Product, ShopProfile } from '../api';
import { digits, parseMoney } from '../ui';

/** The shop that is signed in, for every page of it. */
export const ShopContext = createContext<{ shop: ShopProfile; refresh: () => Promise<void> }>(null!);
export const useShop = () => useContext(ShopContext);

export interface Line { key: string; product_id: string | null; name: string; picture: string | null; unit_minor: number; quantity: number }
/** A basket has a name once it was kept under one, so that Table 4 stays Table 4 when it orders more. */
export interface Basket { id: string; lines: Line[]; discount: string; name?: string }
export interface Parked extends Basket { name: string; at: string }
/** `emptied` is what was thrown away last. It can come back until the next thing happens. */
interface Till { basket: Basket; parked: Parked[]; emptied?: Basket }

/**
 * What lies on the counter. It is kept in this browser, so a reload or a power cut does not empty it, and it becomes a sale only when somebody pays.
 * All tabs of the browser are the same counter. Two of them with a basket each would write over what the other one keeps.
 */
const empty = (): Basket => ({ id: crypto.randomUUID(), lines: [], discount: '' });
let key = '', till: Till = { basket: empty(), parked: [] };
const listeners = new Set<() => void>();
const read = () => { try { till = JSON.parse(localStorage.getItem(key) ?? 'null') ?? till; } catch { /* What this tab knows is all there is. */ } };
/** Every change starts from what is there now, and not from what this tab saw last. */
function set(next: (now: Till) => Partial<Till>) {
  read();
  till = { ...till, emptied: undefined, ...next(till) };
  try { localStorage.setItem(key, JSON.stringify(till)); } catch { /* No room left. The basket then lives as long as this tab. */ }
  listeners.forEach(f => f());
}
addEventListener('storage', e => { if (e.key === key) { read(); listeners.forEach(f => f()); } });
export function openTill(shop: string) {
  if (key === `pse-till-${shop}`) return;
  key = `pse-till-${shop}`;
  till = { basket: empty(), parked: [] };
  read();
}
export const useTill = () => useSyncExternalStore(f => { listeners.add(f); return () => { listeners.delete(f); }; }, () => till);

/** A basket whose last piece is taken out is a new basket: the discount belonged to the customer who left. */
const lines = (change: (l: Line[]) => Line[]) => set(({ basket }) => { const left = change(basket.lines); return { basket: left.length ? { ...basket, lines: left } : empty() }; });
export const add = (line: Omit<Line, 'key' | 'quantity'>) => lines(all => {
  const same = line.product_id ? all.find(l => l.product_id === line.product_id) : undefined;
  return same ? all.map(l => (l === same ? { ...l, quantity: Math.min(999, l.quantity + 1) } : l)) : [...all, { ...line, key: crypto.randomUUID(), quantity: 1 }];
});
export const change = (line: string, by: number) => lines(all => all.map(l => (l.key === line ? { ...l, quantity: Math.min(999, l.quantity + by) } : l)).filter(l => l.quantity > 0));
export const count = (line: string, quantity: number) => lines(all => all.map(l => (l.key === line ? { ...l, quantity } : l)));
export const discount = (text: string) => set(({ basket }) => ({ basket: { ...basket, discount: text } }));
/** Only this one. In another tab, the next customer may have begun already. */
export const clear = (id: string) => set(({ basket }) => (basket.id === id ? { basket: empty() } : {}));
export const throwAway = () => set(({ basket }) => ({ basket: empty(), emptied: basket }));
export const bringBack = () => set(({ basket, emptied }) => (emptied && !basket.lines.length ? { basket: emptied } : {}));
/** The same goods as a basket that was never paid. */
export const renew = (id: string) => set(({ basket }) => (basket.id === id ? { basket: { ...basket, id: crypto.randomUUID() } } : {}));
const aside = (now: Till, name: string) => (now.basket.lines.length ? [...now.parked, { ...now.basket, name: now.basket.name ?? name, at: new Date().toISOString() }] : now.parked);
export const park = (name: string) => set(now => ({ basket: empty(), parked: aside({ ...now, basket: { ...now.basket, name } }, name) }));
/** What stands on the counter in the meantime is kept under the name, and never thrown away. */
export const refill = (from: Omit<Line, 'key'>[], off: number, name: string) => set(now => ({ parked: aside(now, name), basket: { ...empty(), lines: from.map(l => ({ ...l, key: crypto.randomUUID() })), discount: off ? String(off / 100) : '' } }));
export const resume = (id: string, name: string) => set(now => {
  const found = now.parked.find(p => p.id === id);
  return found ? { basket: { id: found.id, lines: found.lines, discount: found.discount, name: found.name }, parked: aside(now, name).filter(p => p.id !== id) } : {};
});

/** With today's names and prices. A product that is no longer sold is left standing, marked, for a person to take out. */
export const fresh = (all: Line[], products: Product[] | undefined) => all.map(l => {
  const p = l.product_id ? products?.find(x => x.id === l.product_id) : undefined;
  return p ? { ...l, name: p.name, picture: p.picture, unit_minor: p.price_minor, gone: false } : { ...l, gone: !!l.product_id && !!products };
});
/** "20" takes off 20 baht and "10%" a tenth. Null if it is neither. */
export function takenOff(typed: string, sum: number) {
  const text = digits(typed);
  if (!text.trim()) return 0;
  const percent = /^\s*(\d{1,3}(?:\.\d{1,2})?)\s*%\s*$/.exec(text);
  const off = percent ? Math.round((sum * Number(percent[1])) / 100) : parseMoney(text);
  return off === null || off >= sum ? null : off;
}
/** What people hand over for an amount: the notes that cover it. */
export const handfuls = (total: number) => [...new Set([2_000, 5_000, 10_000, 50_000, 100_000].map(note => Math.ceil(total / note) * note))].filter(n => n > total).sort((a, b) => a - b).slice(0, 4);

/** Something to start from: what such a shop often sells, and what it often costs. The name of the drawing is the name of the product. */
export const samples: Record<Category, [art: string, baht: number][]> = {
  fruit: [['mango', 60], ['mango-sticky-rice', 120], ['smoothie', 45], ['durian', 180], ['watermelon', 30], ['coconut', 40], ['banana', 35], ['orange', 50], ['pineapple', 30]],
  noodles: [['noodle-soup', 50], ['tom-yum', 60], ['fried-noodles', 60], ['dumplings', 50], ['meatballs', 40], ['water', 10], ['soda', 20]],
  restaurant: [['rice-plate', 50], ['curry', 60], ['papaya-salad', 50], ['grilled-chicken', 120], ['omelette-rice', 45], ['water', 10], ['soda', 20]],
  cafe: [['coffee', 50], ['iced-coffee', 60], ['thai-tea', 45], ['matcha', 70], ['cake', 85], ['croissant', 65], ['cookie', 35]],
  bakery: [['bread', 55], ['croissant', 65], ['donut', 30], ['cookie', 35], ['bun', 25], ['cake', 85], ['coffee', 50]],
  grocery: [['water', 10], ['soda', 20], ['eggs', 65], ['rice-bag', 220], ['milk', 48], ['crisps', 20], ['soap', 25], ['instant-noodles', 8]],
  books: [['book', 285], ['notebook', 60], ['pen', 15], ['comic', 95], ['atlas', 950]],
  clothes: [['shirt', 290], ['trousers', 490], ['dress', 590], ['cap', 190], ['shoes', 790], ['bag', 450]],
  flowers: [['rose', 40], ['bouquet', 590], ['garland', 30], ['orchid', 250], ['potted-plant', 120]],
  pharmacy: [['pills', 45], ['syrup', 85], ['mask', 40], ['plaster', 25], ['thermometer', 120]],
  beauty: [['scissors', 250], ['shampoo', 150], ['nail-polish', 300], ['lipstick', 290]],
  repair: [['spanner', 300], ['tyre', 950], ['battery', 1800], ['light-bulb', 80], ['phone', 500]],
  other: [['box', 100], ['gift', 200], ['ticket', 80], ['basket', 150]],
};
