import { useMemo, useRef, useState } from 'react';
import { encode } from 'uqr';
import type { Receipt, SaleDetail, ShopProfile } from '../api';
import { date, t } from '../i18n';
import { icons } from '../icons';
import { money } from '../ui';
import { Picture } from './Picture';

/** The receipt of a sale as the customer gets it, made from what the shop sees. */
export const receiptOf = ({ sale: s, lines, refunds, promptpay }: SaleDetail, shop: ShopProfile, simulated: boolean): Receipt => ({
  shop: { name: shop.name, category: shop.category, address: shop.address, phone: shop.phone, tax_id: shop.tax_id, note: shop.receipt_note },
  number: s.number ?? 0, method: s.method, state: s.state, amount_minor: s.amount_minor, discount_minor: s.discount_minor, paid_minor: s.paid_minor, refunded_minor: s.refunded_minor, cash_received_minor: s.cash_received_minor,
  note: s.note, created_at: s.created_at, paid_at: s.paid_at, lines, refunds: refunds.filter(r => r.status !== 'FAILED'), promptpay, can_pay: false, simulated,
});

/** A link to this computer is of no use to a customer. */
export const othersCanOpen = !['localhost', '127.0.0.1', '[::1]'].includes(location.hostname);

const methods = { CASH: 'Cash', PROMPTPAY: 'PromptPay', CARD: 'Card' } as const;
export const methodName = (m: keyof typeof methods) => t(methods[m]);
export const receiptNumber = (n: number) => String(n).padStart(4, '0');
const moment = (iso: string) => date(iso, { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });

/** Everything on the paper below the goods, in order. The screen, the printer and the picture all draw this one list. */
function sums(r: Receipt): [name: string, amount: number, kind?: 'total'][] {
  const sum = r.lines.reduce((n, l) => n + l.unit_minor * l.quantity, 0), back = r.refunds.reduce((n, x) => n + x.amount_minor, 0);
  return [
    ...(r.discount_minor > 0 ? [[t('Together'), sum], [t('Discount'), -r.discount_minor]] as [string, number][] : []),
    [t('Total'), r.amount_minor, 'total'],
    ...(r.state === 'PAID' ? r.cash_received_minor !== null ? [[t('Cash received'), r.cash_received_minor], [t('Change'), r.cash_received_minor - r.amount_minor]] as [string, number][] : [[t('Paid by {method}', { method: methodName(r.method) }), r.paid_minor]] as [string, number][] : []),
    ...(back > 0 ? [[t('Given back'), -back]] as [string, number][] : []),
  ];
}
const titleOf = (r: Receipt) => (r.state === 'PAID' ? t('Receipt') : t('Bill'));
const about = (r: Receipt) => [r.shop.address, r.shop.phone && t('Phone {number}', { number: r.shop.phone }), r.shop.tax_id && t('Tax ID {number}', { number: r.shop.tax_id })].filter((x): x is string => !!x);
function stampOf(r: Receipt): [text: string, tone: string] | null {
  if (r.state === 'CANCELLED') return [t('Cancelled'), 'bad'];
  if (r.state !== 'PAID') return null;
  return r.refunded_minor >= r.paid_minor && r.paid_minor > 0 ? [t('Given back'), 'bad'] : [t('Paid'), 'done'];
}

export function Qr({ text, label }: { text: string; label: string }) {
  const [size, path] = useMemo(() => { const { data, size } = encode(text, { ecc: 'M', border: 4 }); return [size, data.map((row, y) => row.map((on, x) => (on ? `M${x} ${y}h1v1h-1z` : '')).join('')).join('')]; }, [text]);
  return <svg className="qr" viewBox={`0 0 ${size} ${size}`} role="img" aria-label={label} shapeRendering="crispEdges"><rect width={size} height={size} fill="#fff" /><path d={path} fill="#000" /></svg>;
}

/** What the customer takes home: the goods with their pictures, what they cost, and a stamp once it is paid. */
export function Paper({ of: r }: { of: Receipt }) {
  const stamp = stampOf(r);
  return (
    <article className="paper" aria-label={titleOf(r)}>
      <header><strong>{r.shop.name}</strong>{about(r).map(line => <span key={line}>{line}</span>)}</header>
      <p className="heading"><b>{titleOf(r)}</b><span>{t('No. {number}', { number: receiptNumber(r.number) })}</span><time dateTime={r.paid_at ?? r.created_at}>{moment(r.paid_at ?? r.created_at)}</time></p>
      <ul>{r.lines.map((l, i) => <li key={i}><Picture of={l.picture} name={l.name} /><span className="what">{l.name}{(l.quantity > 1 || r.lines.length > 1) && <small>{l.quantity} × {money(l.unit_minor)}</small>}</span><span className="amount">{money(l.unit_minor * l.quantity)}</span></li>)}</ul>
      <dl>{sums(r).map(([name, amount, kind]) => <div key={name} className={kind}><dt>{name}</dt><dd>{money(amount)}</dd></div>)}</dl>
      {r.promptpay && <div className="scan"><Qr text={r.promptpay} label={t('PromptPay QR code for {amount} baht', { amount: money(r.amount_minor) })} /><p>{t('Scan with any Thai banking app')}</p></div>}
      {stamp && <p className={`stamp ${stamp[1]}`}>{stamp[0]}</p>}
      {(r.note || r.shop.note) && <footer>{r.note && <p>{r.note}</p>}{r.shop.note && <p>{r.shop.note}</p>}</footer>}
      {r.simulated && <p className="unreal">{t('Simulated data. No real money.')}</p>}
    </article>
  );
}

/** Drawn by hand and not photographed from the page, because no browser can do that without help from outside. */
async function picture(r: Receipt): Promise<Blob> {
  const family = '"Anuphan Variable", "Leelawadee UI", sans-serif', width = 400, edge = 28, scale = 2.5;
  await Promise.all(['400 16px', '700 16px'].map(f => document.fonts.load(`${f} "Anuphan Variable"`, 'กA')));
  const canvas = document.createElement('canvas');
  const draw = (paint: boolean): number => {
    const c = canvas.getContext('2d')!;
    let y = 40;
    const write = (text: string, size: number, weight = 400, x = width / 2, align: CanvasTextAlign = 'center', room = width - 2 * edge, ink = '#17140c') => {
      c.font = `${weight} ${size}px ${family}`; c.textAlign = align; c.fillStyle = ink;
      const rows: string[] = [''];
      // Thai has no spaces between words, so the browser says where a line may break.
      for (const { segment } of new Intl.Segmenter('th', { granularity: 'word' }).segment(text)) { if (segment === '\n') rows.push(''); else if (rows.at(-1) && c.measureText(rows.at(-1)! + segment).width > room) rows.push(segment.trimStart()); else rows[rows.length - 1] += segment; }
      rows.forEach((row, i) => { if (paint) c.fillText(row, x, y + i * size * 1.5); });
      return rows.length * size * 1.5;
    };
    const rule = () => { if (paint) { c.strokeStyle = '#a79b7c'; c.setLineDash([5, 4]); c.beginPath(); c.moveTo(edge, y - 8); c.lineTo(width - edge, y - 8); c.stroke(); } y += 18; };
    const pair = (left: string, right: string, size: number, weight = 400) => { const tall = write(left, size, weight, edge, 'left', width - 2 * edge - 110); write(right, size, weight, width - edge, 'right'); y += tall; };
    y += write(r.shop.name, 22, 700);
    for (const line of about(r)) y += write(line, 13.5);
    y += 12; rule();
    pair(`${titleOf(r)} ${t('No. {number}', { number: receiptNumber(r.number) })}`, moment(r.paid_at ?? r.created_at), 13.5);
    y += 6; rule();
    for (const l of r.lines) { pair(l.name, money(l.unit_minor * l.quantity), 16); y += write(`${l.quantity} × ${money(l.unit_minor)}`, 13, 400, edge, 'left', width, '#6a614a') + 4; }
    y += 4; rule();
    for (const [name, amount, kind] of sums(r)) { pair(name, money(amount), kind ? 20 : 15, kind ? 700 : 400); y += 3; }
    if (r.promptpay) {
      const { data, size } = encode(r.promptpay, { ecc: 'M', border: 4 }), dot = Math.floor(260 / size), left = (width - dot * size) / 2;
      if (paint) { c.fillStyle = '#fff'; c.fillRect(left, y, dot * size, dot * size); c.fillStyle = '#000'; data.forEach((row, i) => row.forEach((on, j) => { if (on) c.fillRect(left + j * dot, y + i * dot, dot, dot); })); }
      y += dot * size + 26;
      y += write(t('Scan with any Thai banking app'), 14);
    }
    const stamp = stampOf(r);
    if (stamp) { y += 22; const ink = stamp[1] === 'done' ? '#08754a' : '#c1271a'; y += write(stamp[0], 21, 700, width / 2, 'center', width, ink); if (paint) { c.setLineDash([]); c.strokeStyle = ink; c.lineWidth = 2; const w = c.measureText(stamp[0]).width + 36; c.strokeRect((width - w) / 2, y - 57, w, 38); c.lineWidth = 1; } }
    for (const line of [r.note, r.shop.note]) if (line) { y += 6; y += write(line, 14); }
    if (r.simulated) { y += 6; y += write(t('Simulated data. No real money.'), 12.5, 400, width / 2, 'center', width, '#6a614a'); }
    return y + 6;
  };
  const height = draw(false);
  canvas.width = width * scale; canvas.height = height * scale;
  const c = canvas.getContext('2d')!;
  c.scale(scale, scale); c.fillStyle = '#fffdf5'; c.fillRect(0, 0, width, height);
  draw(true);
  return new Promise((done, fail) => canvas.toBlob(b => (b ? done(b) : fail(new Error('no picture'))), 'image/png'));
}

/** Prints what is given and nothing else of the page. */
export function printOnly(what: Element) {
  const sheet = document.createElement('div');
  sheet.id = 'sheet';
  sheet.append(what.cloneNode(true));
  document.body.append(sheet);
  addEventListener('afterprint', () => sheet.remove(), { once: true });
  print();
}
export function save(file: Blob, name: string) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(file); a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
}

/** The paper, and the ways to hand it over. */
export function PaperWithTools({ of: r, onUsed, link }: { of: Receipt; onUsed?: () => void; link?: string }) {
  const paper = useRef<HTMLDivElement>(null);
  const [said, setSaid] = useState('');
  const send = async () => {
    const name = `${titleOf(r)}-${receiptNumber(r.number)}.png`, blob = await picture(r), file = new File([blob], name, { type: 'image/png' });
    onUsed?.();
    // A phone offers LINE and the like. A computer gets a file.
    if (matchMedia('(pointer: coarse)').matches && navigator.canShare?.({ files: [file] })) await navigator.share({ files: [file] }).catch(() => {});
    else { save(blob, name); setSaid(t('The picture is in your downloads. Send it to the customer in LINE.')); }
  };
  return (
    <div className="handout">
      <div ref={paper}><Paper of={r} /></div>
      <div className="row tools">
        <button className="plain" onClick={() => { onUsed?.(); printOnly(paper.current!.firstElementChild!); }}>{icons.print}{t('Print')}</button>
        <button className="plain" onClick={() => void send()}>{icons.picture}{t('Save as a picture')}</button>
        {link && <button className="plain" onClick={() => void navigator.clipboard.writeText(link).then(() => setSaid(t('The link is copied.')))}>{icons.link}{t('Copy the link')}</button>}
      </div>
      <p className="note" role="status">{said}</p>
    </div>
  );
}
