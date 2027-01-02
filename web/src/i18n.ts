import { createElement, Fragment, useSyncExternalStore, type ReactNode } from 'react';
import { codes, refusals, shop } from './words/shop';
import { staff, staffCodes } from './words/staff';

/**
 * Every text of the console is written in English where it is used, and that text is also its key. The lists in words/ hold the Thai for it.
 * A text without a translation does not compile, so no page can be half in one language.
 */
export type Text = keyof typeof shop | keyof typeof staff;
export type Lang = 'th' | 'en';

const KEY = 'pse-language';
const thai: Record<string, string> = { ...staff, ...shop };
/** What was chosen, else what the browser asks for. Many people in Thailand use an English browser, so the clock counts as well. */
const guess = (): Lang => (navigator.languages.some(l => l.startsWith('th')) || Intl.DateTimeFormat().resolvedOptions().timeZone === 'Asia/Bangkok' ? 'th' : 'en');
let lang: Lang = (['th', 'en'] as const).find(l => l === localStorage.getItem(KEY)) ?? guess();
const listeners = new Set<() => void>();
document.documentElement.lang = lang;

export const language = () => lang;
export function speak(next: Lang) {
  lang = next;
  localStorage.setItem(KEY, next);
  document.documentElement.lang = next;
  listeners.forEach(f => f());
}
/** Used once, at the top: everything below is drawn again when the language changes, and keeps what was typed into it. */
export const useLanguage = () => useSyncExternalStore(f => { listeners.add(f); return () => { listeners.delete(f); }; }, language);

const say = (text: string) => (lang === 'th' ? thai[text] ?? text : text);
export const t = (text: Text, vars: Record<string, string | number> = {}) => say(text).replace(/\{(\w+)\}/g, (whole, name: string) => String(vars[name] ?? whole));
/** The same with links or bold words inside the sentence, because their place in it differs between languages. */
export const tx = (text: Text, vars: Record<string, ReactNode>): ReactNode => createElement(Fragment, null, ...say(text).split(/(\{\w+\})/).map(part => vars[/^\{(\w+)\}$/.exec(part)?.[1] ?? ''] ?? part));
/** English has two forms, Thai has one. */
export const many = (n: number, one: Text, more: Text, vars: Record<string, string | number> = {}) => t(n === 1 ? one : more, { n: n.toLocaleString('en-US'), ...vars });

/** A code of the API, such as CAPTURE_PENDING, as words. */
export function words(code: string) {
  const plain = code.replaceAll('_', ' ').toLowerCase();
  return (lang === 'th' && (codes[code.toLowerCase()] ?? staffCodes[code.toLowerCase()])) || plain.charAt(0).toUpperCase() + plain.slice(1);
}
/** Why the API refused something. Its own sentence is for programmers, so what a person at a till can run into has words of its own. */
export function refusal(code: string, detail: string) {
  const [en, th] = refusals[code] ?? [];
  return (lang === 'th' ? th : en) ?? (lang === 'th' ? `ทำรายการไม่สำเร็จ (${detail})` : detail);
}

const locale = () => (lang === 'th' ? 'th-TH' : 'en-GB');
export const date = (iso: string | Date, options: Intl.DateTimeFormatOptions) => new Date(iso).toLocaleString(locale(), options);
