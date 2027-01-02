import { createElement, type ReactNode } from 'react';
import type { Category } from './api';

/** One picture for the till. `draw` holds the children of an <svg viewBox="0 0 64 64">. */
export interface Drawing { for: Category; en: string; th: string; draw: ReactNode }

// Cut paper: the light comes from the upper left, so every body is one flat colour (mid), a darker piece on its
// right or lower side (lo) and a small lighter piece (hi). No outlines, no gradients, nothing that needs an id.
interface Tone { hi: string; mid: string; lo: string }
const tone = (hi: string, mid: string, lo: string): Tone => ({ hi, mid, lo });
const yellow = tone('#ffe391', '#f8c537', '#e29d1d'), orange = tone('#ffc079', '#f59331', '#d8701c');
const red = tone('#f7917f', '#e2503f', '#b8362f'), pink = tone('#fbc3cf', '#ee849d', '#cf5a79');
const purple = tone('#cfb0ea', '#a274cf', '#7a4fa8'), blue = tone('#a9d3f3', '#4f97d7', '#3471b0');
const teal = tone('#9fe0d6', '#3fb0a3', '#28867d'), green = tone('#b5da78', '#6aae42', '#478535');
const wood = tone('#d5a472', '#a8703f', '#7f4f2c'), bread = tone('#fbdca4', '#e7ab5c', '#c78440');
const cream = tone('#fbf1da', '#f1dfba', '#d8c090'), china = tone('#f3f6fa', '#dbe3ed', '#b2c0d2');
const steel = tone('#d3dbe6', '#a3afc0', '#77859a'), slate = tone('#8793ab', '#5d6985', '#4a556f');

const g = (...kids: ReactNode[]) => createElement('g', null, ...kids);
const move = (transform: string, ...kids: ReactNode[]) => createElement('g', { transform }, ...kids);
const p = (d: string, fill: string) => <path d={d} fill={fill} fillRule="evenodd" />;
/** A strip of paper: noodles, stems, handles. */
const l = (d: string, stroke: string, width: number) => <path d={d} fill="none" stroke={stroke} strokeWidth={width} strokeLinecap="round" strokeLinejoin="round" />;
const e = (cx: number, cy: number, rx: number, ry: number, fill: string, turn = 0) => <ellipse cx={cx} cy={cy} rx={rx} ry={ry} fill={fill} transform={turn ? `rotate(${turn} ${cx} ${cy})` : undefined} />;
const c = (cx: number, cy: number, r: number, fill: string) => <circle cx={cx} cy={cy} r={r} fill={fill} />;
const b = (x: number, y: number, w: number, h: number, r: number, fill: string, turn = 0) => <rect x={x} y={y} width={w} height={h} rx={r} fill={fill} transform={turn ? `rotate(${turn} ${x + w / 2} ${y + h / 2})` : undefined} />;

/** A shape in two pieces. Both begin at `start` and share `edge`; `rest` closes the body, `back` returns inside it. */
const cut = (start: string, edge: string, rest: string, back: string, t: Tone) => g(p(`${start}${edge}${rest}Z`, t.mid), p(`${start}${edge}${back}Z`, t.lo));
const orb = (cx: number, cy: number, rx: number, ry: number, t: Tone, turn = 0) => move(`translate(${cx} ${cy}) rotate(${turn}) scale(${rx} ${ry})`,
  <circle r="1" fill={t.mid} />, <path d="M.71-.71A1 1 0 0 1-.71.71A1.1 1.1 0 0 0 .71-.71" fill={t.lo} />);
/** A vessel seen from the front: straight top, sides leaning in by `t`, rounded foot, shaded from `s` of its width on. */
const tub = (x: number, y: number, w: number, h: number, t: number, { mid, lo }: Tone, r = 3, s = 0.74) => {
  const right = x + w, foot = y + h, edge = `H${right}L${right - t} ${foot - r}Q${right - t} ${foot} ${right - t - r} ${foot}H`;
  return g(p(`M${x} ${y}${edge}${x + t + r}Q${x + t} ${foot} ${x + t} ${foot - r}Z`, mid), p(`M${x + w * s} ${y}${edge}${x + t + (w - 2 * t) * s}Z`, lo));
};
const plate = (cy: number, t: Tone) => g(e(32, cy + 2.5, 27, 13, t.lo), e(32, cy, 27, 13, t.mid), e(32, cy - 0.5, 20, 8.6, t.hi));
const bowl = (cy: number, t: Tone, soup: string, ry = 9) => g(
  cut(`M43 ${cy}`, `H59C59 ${cy + 15} 51 ${cy + 25} 42 ${cy + 27}`, `H22C13 ${cy + 25} 5 ${cy + 15} 5 ${cy}`, `H32C40 ${cy + 22} 44 ${cy + 12} 43 ${cy}`, t),
  e(32, cy, 27, ry, t.hi), e(32, cy + 0.6, 23.5, ry - 2.4, soup));
/** The piece of an ellipse around (0, 0) between two uprights: one slice of a mango. */
const slice = (rx: number, ry: number, from: number, to: number, fill: string) => {
  const [u, v] = [from, to].map(x => +(ry * Math.sqrt(1 - (x / rx) ** 2)).toFixed(1));
  return p(`M${from} -${u}A${rx} ${ry} 0 0 1 ${to} -${v}V${v}A${rx} ${ry} 0 0 1 ${from} ${u}Z`, fill);
};
/** Grows from (x, y) upwards, then turns. */
const leaf = (x: number, y: number, size: number, turn: number, t = green, wide = 0.34) => move(`translate(${x} ${y}) rotate(${turn}) scale(${size * wide} ${size})`,
  <path d="M0 0C-1.3-.3-1.2-.75 0-1C1.2-.75 1.3-.3 0 0" fill={t.mid} />, <path d="M0 0C1.3-.3 1.2-.75 0-1" fill={t.lo} />);
const burst = (cx: number, cy: number, rx: number, ry: number, points: number, depth: number) => `M${Array.from({ length: points * 2 }, (_, i) => {
  const a = Math.PI * i / points, k = i % 2 ? 1 - depth : 1;
  return `${(cx + Math.sin(a) * rx * k).toFixed(1)} ${(cy - Math.cos(a) * ry * k).toFixed(1)}`;
}).join('L')}Z`;
const shrimp = (x: number, y: number, size: number, turn: number, body: string, bands: string) => move(`translate(${x} ${y}) rotate(${turn}) scale(${size})`,
  p('M7 3L15 6L10 8L11 13L4 9Z', bands), p('M-9 6C-16-4-8-13 2-12C11-11 14-3 9 6L4 4C7-1 5-5 1-5C-3-5-4-1-1 4C-2 9-7 10-9 6', body), l('M-6-1L-11-2M-3-5L-6-10M3-5L5-10.5M6-1L11-3', bands, 1.8));
const straw = (x: number, y: number, h: number, t: Tone, turn = 10) => move(`rotate(${turn} ${x} ${y + h})`, b(x - 2, y, 4, h, 1, t.mid), b(x, y, 2, h, 1, t.lo));
const glass = tone('#e3edf5', '#c9dae8', '#a9c0d4');
const book = (t: Tone, ...cover: ReactNode[]) => g(
  p('M11 13Q11 6 18 6H54V58H17Q11 58 11 52Z', t.lo), p('M15 52Q15 49 18 49H51V55H18Q15 55 15 52Z', cream.mid), p('M11 52V13Q11 6 18 6H54V49H17Q12 49 11 52Z', t.mid), p('M11 52V13Q11 6 18 6V49Q12 49 11 52Z', t.lo), ...cover);

const fruit = {
  mango: { for: 'fruit', en: 'Mango', th: 'มะม่วง', draw: move('translate(1.9 4.4) scale(0.94)',
    leaf(46, 13, 24, -72), l('M45 15L49 7', green.lo, 3.4),
    cut('M52 20', 'C61 33 55 47 42 54C29 61 14 57 9 46', 'C4 34 14 19 28 13C38 9 47 12 52 20', 'C26 53 46 45 52 20', yellow),
    p('M52 20C56 26 57.4 32 56 38C49 42 40 38 36 30C32 23 33 15 36 11.2C42 10.5 48 14 52 20', '#f9ac3d'), e(17, 33, 3.2, 8, yellow.hi, 40)) },
  'mango-sticky-rice': { for: 'fruit', en: 'Mango sticky rice', th: 'ข้าวเหนียวมะม่วง', draw: move('translate(2.6 -2) scale(.92)',
    leaf(2, 45, 60, 89, green, 0.28), orb(46, 29, 14.5, 15.5, tone('', cream.hi, cream.lo)),
    ...[[39, 19, 30], [46, 16.5, -20], [53, 21, 40], [49, 24, 10], [56, 28, -30], [44, 27, 60]].map(([x = 0, y = 0, turn = 0]) => e(x, y, 1.1, 2.1, yellow.lo, turn)),
    ...[[-20.5, -14.5], [-12.7, -5.7], [-3.9, 3.1], [4.9, 11.9], [13.7, 20.5]].map(([from = 0, to = 0], i) => move(`translate(24 ${37 + i % 2}) rotate(${i * 5 - 1}) skewX(-16)`, move('translate(0 4)', slice(21, 13, from, to, yellow.lo)), slice(21, 13, from, to, yellow.mid)))) },
  smoothie: { for: 'fruit', en: 'Smoothie', th: 'น้ำผลไม้ปั่น', draw: move('translate(-1.5 0.4)',
    straw(25, 5, 40, tone('', orange.mid, orange.mid), -8), tub(10, 18, 36, 40, 6, glass, 5), e(28, 18, 18, 3.6, glass.lo), tub(13.5, 23, 29, 32, 5, tone('', pink.mid, pink.mid), 4), p('M13.5 23H42.5L41 35C36 40 32 31 26 35C22 38 18 38 15.2 35Z', pink.hi),
    c(46, 19, 11, orange.mid), c(46, 19, 9.2, orange.hi), ...[0, 60, 120, 180, 240, 300].map(turn => move(`rotate(${turn} 46 19)`, p('M46 17.6L43 12.4Q46 10.4 49 12.4Z', orange.mid)))) },
  durian: { for: 'fruit', en: 'Durian', th: 'ทุเรียน', draw: g(
    l('M32 14L33 7', '#7f9335', 6), p(burst(32, 35, 27, 24, 26, 0.17), '#7f9335'), p(burst(31, 34, 24, 21, 24, 0.17), '#a9bc4c'),
    ...[[14, 28], [12, 38], [17, 47], [20, 21], [47, 22], [50, 31], [50, 41], [45, 49]].map(([x = 0, y = 0]) => p(`M${x - 2.4} ${y + 2}L${x} ${y - 3}L${x + 2.4} ${y + 2}Z`, '#7f9335')),
    p('M32 14C47 22 47 47 32 56C17 47 17 22 32 14', cream.mid), orb(32, 27, 8, 8.5, yellow), orb(32, 42.5, 8.5, 9, yellow), e(29, 24, 2, 3.5, yellow.hi, 30), e(29, 39, 2, 3.5, yellow.hi, 30)) },
  watermelon: { for: 'fruit', en: 'Watermelon', th: 'แตงโม', draw: g(
    p('M32 8L58.8 47.8A48 48 0 0 1 5.2 47.8Z', green.lo), p('M32 8L56.6 44.5A44 44 0 0 1 7.4 44.5Z', green.hi), p('M32 8L54.9 42A41 41 0 0 1 9.1 42Z', red.mid), p('M32 8L54.9 42A41 41 0 0 1 45 46.9Z', red.lo),
    ...[[32, 21], [26, 31], [37.5, 32], [20, 40], [31, 42], [42, 41]].map(([x = 0, y = 0]) => e(x, y, 1.9, 3, '#5a2c33'))) },
  coconut: { for: 'fruit', en: 'Coconut', th: 'มะพร้าว', draw: g(
    orb(32, 37, 26, 21, green), e(16, 36, 3.5, 8, green.hi, 20), e(32, 23, 18, 8, green.lo), e(32, 21.5, 17, 7.5, cream.hi), e(32, 22, 11, 4.6, china.lo), straw(33, 4, 19, tone('', red.mid, red.mid), 16)) },
  banana: { for: 'fruit', en: 'Banana', th: 'กล้วย', draw: move('translate(0.1 1.9) scale(0.88)',
    ...[-46, -23, 0].map(turn => move(`rotate(${turn} 45 10)`, cut('M48 9', 'C56 36 36 55 9 51', 'L7 46C28 44 43 28 42 10', 'C32 50 48 34 45 9', yellow), p('M9 51L7 46L11 45.5L12.5 51.2Z', wood.mid))),
    p('M40 13L42 5L49 4L51 13C48 16 43 16 40 13', wood.mid)) },
  orange: { for: 'fruit', en: 'Orange', th: 'ส้ม', draw: move('translate(2 4.2) scale(0.93)',
    orb(27, 30, 21, 21, orange), e(16, 23, 3, 6, orange.hi, 35), leaf(28, 11, 20, 72), l('M27 13L27 8', green.lo, 3),
    c(44, 44, 14.5, orange.lo), c(44, 44, 12.6, cream.hi), ...[0, 60, 120, 180, 240, 300].map(turn => move(`rotate(${turn} 44 44)`, p('M44 42.5L39.6 34.8Q44 31.4 48.4 34.8Z', orange.mid)))) },
  pineapple: { for: 'fruit', en: 'Pineapple', th: 'สับปะรด', draw: move('translate(0 1.1)',
    leaf(32, 28, 21, -58), leaf(32, 28, 21, 58), leaf(32, 28, 24, -32), leaf(32, 28, 24, 32), leaf(32, 28, 25, 0),
    orb(32, 41, 16, 17.5, orange), ...[[25, 30], [32, 29], [39, 30], [21.5, 36], [28.5, 36], [35.5, 36], [42.5, 36], [19.5, 42.5], [26, 42.5], [32.5, 42.5], [39, 42.5], [23, 49], [30, 49.5], [37, 49], [28, 55]].map(([x = 0, y = 0]) => b(x - 1.7, y - 1.7, 3.4, 3.4, 0.6, yellow.hi, 45))) },
} satisfies Record<string, Drawing>;

const noodles = {
  'noodle-soup': { for: 'noodles', en: 'Noodle soup', th: 'ก๋วยเตี๋ยวน้ำ', draw: g(
    bowl(31, blue, bread.lo, 10), l('M13 31C16 27 22 27 25 30M15 34.5C20 31 26 33 29 36M20 37C25 35 31 38 36 37.5', yellow.hi, 2.8),
    ...[29, 34, 39].map((x, i) => l(`M${x} 13C${x - 3} 20 ${x + 3} 24 ${x - 1} ${34 - i}`, yellow.hi, 3.6)),
    e(48, 31, 4.6, 2.8, green.mid), e(43, 36, 3.4, 1.8, green.mid), e(20, 27.5, 3.2, 1.6, green.mid), l('M21 17L57 7M23 21.5L58 14', bread.lo, 2.8)) },
  'tom-yum': { for: 'noodles', en: 'Tom yum', th: 'ต้มยำกุ้ง', draw: g(
    tub(18, 44, 28, 14, -4, steel), p('M26 58V53A6 6 0 0 1 38 53V58Z', orange.mid),
    cut('M42 29', 'H59C58 41 48 48 40 48', 'H24C16 48 6 41 5 29', 'H34C40 44 43 37 42 29', steel), e(32, 29, 27, 9, steel.hi), e(32, 29.5, 23, 6.8, red.mid),
    tub(25, 7, 14, 21, -2, steel, 2), e(32, 7, 7, 2.6, steel.lo), shrimp(17, 25, 0.8, -8, orange.mid, steel.hi), move('translate(64 0) scale(-1 1)', shrimp(17, 25, 0.8, -8, orange.mid, steel.hi)), leaf(27, 35, 11, 75, tone('', green.mid, green.mid), 0.42)) },
  dumplings: { for: 'noodles', en: 'Dumplings', th: 'ขนมจีบ', draw: move('translate(0 -2.4)',
    tub(5, 34, 54, 22, 1, bread, 5), e(32, 34, 27, 11, bread.lo), e(32, 34, 24, 9, wood.mid), l('M6 43Q32 58 58 43', wood.mid, 2),
    ...[[32, 24], [18, 29], [46, 29], [32, 34]].map(([x = 0, y = 0]) => move(`translate(${x} ${y})`, cut('M4-7', 'L10-7C8-2 10 3 7 7', 'H-7C-10 3-8-2-10-7', 'H1C4 3 4-2 4-7', tone('', yellow.mid, bread.mid)), p('M-10-7Q-8-11-5-9Q-3-13 0-10Q3-13 5-9Q8-11 10-7Q6-3 0-3Q-6-3-10-7', yellow.hi), c(0, -7.2, 2.6, orange.lo)))) },
  'fried-noodles': { for: 'noodles', en: 'Fried noodles', th: 'ผัดไทย', draw: move('translate(-0.5 -4.1)',
    plate(43, tone(teal.mid, teal.mid, teal.lo)), p('M10 43C8 30 18 19 31 18C45 18 55 30 53 43C48 51 16 51 10 43', bread.mid),
    l('M14 40C14 32 19 25 27 24M18 44C18 35 23 30 31 30M24 46C24 40 29 36 36 36C42 36 46 39 47 44M36 23C43 25 48 31 49 38M37 30C42 31 44 34 45 37', bread.hi, 3),
    l('M41 14L50 30M47 14L54 28', green.mid, 2.6), shrimp(24, 25, 0.9, -24, red.mid, bread.hi), shrimp(38, 32, 0.9, 20, red.mid, bread.hi), p('M44 48A9.5 9.5 0 0 1 60 38Q57 49 44 48', green.mid)) },
  meatballs: { for: 'noodles', en: 'Meatballs', th: 'ลูกชิ้น', draw: move('translate(-0 -1.1)',
    ...[-12, 12, 0].map(turn => move(`rotate(${turn} 32 112)`, l('M32 7V58', bread.mid, 2.6), ...[42.5, 29, 15.5].map(y => g(orb(32, y, 7.6, 7.2, wood), e(29.2, y - 2.8, 2.5, 1.6, wood.hi, -25)))))) },
} satisfies Record<string, Drawing>;

const restaurant = {
  'rice-plate': { for: 'restaurant', en: 'Rice plate', th: 'ข้าวราดแกง', draw: move('translate(0 -6)',
    plate(43, tone(blue.mid, blue.mid, china.lo)), p('M30 50C24 38 33 29 43 30C53 30 59 39 55 46C50 53 34 55 30 50', wood.mid), l('M41 34L43 36M49 35L51 37M42 48L45 49M51 47L53 45', orange.mid, 2.6), leaf(43, 46, 12, 48, tone('', green.mid, green.mid), 0.42), leaf(36, 38, 9, 66, tone('', green.mid, green.mid), 0.42),
    cut('M31 31', 'C38 34 42 42 39 47C35 52 28 53.5 22 53.5', 'C12 53.5 5 49 5.5 43C6 34 12 27.5 21 27C25 27 29 28.5 31 31', 'C32 49 36 41 31 31', china),
    ...[china.lo, china.mid].map((fill, i) => move(`translate(-4.5 ${8.5 - i * 2.5}) scale(1.12 1)`, p('M10 23C9 18.5 14 18.5 17 15.5C20 12.5 26 12.5 29 15.5C34 14.5 39 18.5 37 22.5C38 26.5 33 27 30 29.5C26 31.5 21 29.5 18 30.5C14 30.5 10 27.5 10 23', fill))), e(22, 27.5, 6.8, 5.2, orange.mid)) },
  curry: { for: 'restaurant', en: 'Green curry', th: 'แกงเขียวหวาน', draw: move('translate(0 -4.5)',
    bowl(29, orange, green.hi, 12), l('M14 33C18 37.5 26 38.5 33 37.5M37 21C43 21 48 23.5 50 26', cream.hi, 1.8),
    ...[[20, 27, -14], [40, 30, 14]].map(([x = 0, y = 0, turn = 0]) => b(x - 6.5, y - 4, 13, 7.5, 3, cream.hi, turn)),
    c(32, 21.5, 3.2, green.mid), c(49, 32.5, 3.4, green.mid), leaf(23, 36.5, 13, 72, tone('', green.mid, green.mid), 0.42), l('M22 21L25.5 20M38 36.5L42 37', orange.lo, 2.6)) },
  'papaya-salad': { for: 'restaurant', en: 'Papaya salad', th: 'ส้มตำ', draw: move('translate(-4.2 1.1)',
    move('rotate(38 42 28)', b(38.5, -2, 8, 34, 4, wood.mid), b(43, -2, 3.5, 34, 1.7, wood.lo)),
    tub(9, 29, 46, 29, 8, wood, 5), e(32, 29, 23, 8, wood.lo), p('M12 29C13 19 23 15 31 15C41 15 51 20 52 29C46 36 18 36 12 29', green.hi),
    l('M15 28L28 18M20 32L38 18M30 33L45 21M39 32L49 26M19 21L33 31M33 17L47 30', cream.hi, 2.2), l('M24 17L19 28M42 20L47 31', green.mid, 2.8), p('M26 27A7 7 0 0 1 38 22Q36 30 26 27', red.mid), p('M37 32A6 6 0 0 1 46 26Q45 33 37 32', red.mid)) },
  'grilled-chicken': { for: 'restaurant', en: 'Grilled chicken', th: 'ไก่ย่าง', draw: move('translate(1.9 2.3) scale(0.93)',
    move('translate(0 4)', leaf(4, 40, 58, 78, green, 0.36)),
    move('rotate(48 32 32)', l('M32 40V57', cream.mid, 5.5), c(29, 59, 4, cream.mid), c(35, 59, 4, cream.mid),
      cut('M40 4', 'C51 9 53 25 47 33C42 40 37 42 36 48', 'H28C27 42 22 40 17 33C10 23 15 2 32 2C35 2 38 3 40 4', 'H31C32 40 48 26 40 4', orange), l('M21 14L33 9M19 23L37 15M22 32L40 24M30 38L40 33', wood.lo, 2.8))) },
  'omelette-rice': { for: 'restaurant', en: 'Omelette on rice', th: 'ข้าวไข่เจียว', draw: move('translate(0 -6)',
    plate(43, tone(red.mid, red.mid, red.lo)), p('M8 42C8 30 18 24 30 24C43 24 52 31 52 42C46 51 14 51 8 42', china.mid),
    move('translate(0 7.5) scale(1 .8)', p('M5 31C4 37 9 39 13 36C16 42 22 42 25 38C28 43 34 43 37 38C40 42 47 40 48 36C54 37 57 33 55 28Z', yellow.lo),
      p('M55 27C57 32 51 35 48 32C46 38 40 39 37 34C34 39 28 40 25 35C22 39 16 38 13 33C9 36 3 32 5 27C3 22 8 18 13 19C16 13 24 13 28 15C33 11 42 13 44 17C51 16 56 21 55 27', yellow.mid),
      p('M10 27C12 22 19 22 20 25C19 29 12 31 10 27M22 19C25 16 31 17 32 20C30 23 23 23 22 19M39 20C42 18 47 20 48 23C46 26 40 25 39 20M26 30C29 26 35 26 37 29C34 33 27 34 26 30', yellow.lo)),
    ...[[52, 42, -14], [43, 47, -6]].map(([x = 0, y = 0, turn = 0]) => g(e(x, y, 6.4, 4.4, green.mid, turn), e(x, y - 0.6, 4.6, 2.9, china.mid, turn)))) },
} satisfies Record<string, Drawing>;

const cafe = {
  coffee: { for: 'cafe', en: 'Hot coffee', th: 'กาแฟร้อน', draw: g(
    e(29, 51, 24, 7, red.lo), e(29, 49.5, 24, 6.6, red.hi), l('M46 31C59 28 59 44 41 44', red.lo, 4.6),
    cut('M36 26', 'H48C48 41 42 51 35 51', 'H23C16 51 10 41 10 26', 'H28C35 44 37 35 36 26', red), e(29, 26, 19, 6.5, red.hi), e(29, 26.6, 15.8, 4.6, wood.lo), e(25, 26, 7, 2, wood.mid), l('M23 17C19 13 27 11 23 6M34 17C30 13 38 11 34 6', steel.mid, 3)) },
  'iced-coffee': { for: 'cafe', en: 'Iced coffee', th: 'กาแฟเย็น', draw: g(
    straw(34, 4, 30, tone('', green.mid, green.mid), 8), tub(14, 19, 36, 39, 6, wood, 5), p('M14 19H50L48 32C42 37 38 28 32 32C27 36 21 35 16 31Z', bread.hi), b(20, 23, 9.5, 9.5, 2, china.mid, 14), b(33, 22, 9.5, 9.5, 2, china.mid, -18), l('M22 39L23.5 50', bread.hi, 2.6), b(11, 14, 42, 6.5, 3, china.mid), b(15, 10, 34, 5, 2.5, china.lo)) },
  'thai-tea': { for: 'cafe', en: 'Thai iced tea', th: 'ชาเย็น', draw: g(
    straw(37, 4, 36, tone('', orange.lo, orange.lo), 12), tub(13, 14, 38, 44, 5, glass, 6), e(32, 14, 19, 3.6, glass.lo), tub(16.5, 20, 31, 35, 4, orange, 4), p('M16.5 20H47.5L46.5 29C41 34 38 25 32 28C27 32 21 32 17.6 28Z', cream.hi),
    b(20, 31, 10, 10, 2, orange.hi, 16), b(33, 35, 10, 10, 2, orange.hi, -14), b(23, 43, 9, 9, 2, orange.hi, -24)) },
  matcha: { for: 'cafe', en: 'Matcha', th: 'มัทฉะ', draw: move('translate(1.2 5.6) scale(0.89)',
    bowl(31, slate, green.mid, 10), e(18, 30, 3.2, 1.6, bread.hi), e(24, 34.5, 2.2, 1.2, bread.hi), e(25, 28, 1.6, 0.9, bread.hi),
    move('rotate(34 40 34)', p('M31 15H49L47 34H33Z', bread.hi), l('M36 17L37 33M40 17V33M44 17L43 33', bread.mid, 1.8), b(34.5, -3, 11, 19, 3, bread.mid), b(31, 13, 18, 4, 2, bread.mid))) },
  cake: { for: 'cafe', en: 'Cake', th: 'เค้ก', draw: g(
    p('M6 33H58V53Q58 56 55 56H9Q6 56 6 53Z', bread.mid), b(6, 42, 52, 5, 0, cream.hi),
    p('M6 33C16 26 34 18 46 17C54 17 58 23 58 33V36C56 41 52 41 50 37C48 34 45 34 43 38C41 43 36 42 35 38C33 34 29 34 27 38C25 42 20 41 19 38C17 34 14 34 12 37C10 40 6 39 6 36Z', pink.mid), p('M12 31.5C22 25 36 20 45 19.5C36 24 28 28 24 31.5Z', pink.hi),
    p('M36 17C36 10 48 10 49 17C49 23 44 28 42 28C40 28 36 23 36 17', red.mid), leaf(42, 13, 9, -60, tone('', green.mid, green.mid), 0.44), leaf(42, 13, 9, 60, tone('', green.mid, green.mid), 0.44), l('M39 17V17.5M43 16V16.5M46.5 18V18.5M41 21V21.5M44.5 22V22.5', pink.hi, 1.4)) },
} satisfies Record<string, Drawing>;

const bakery = {
  bread: { for: 'bakery', en: 'Bread', th: 'ขนมปัง', draw: move('translate(3.6 0.5) scale(0.93)',
    p('M20 13H46C60 13 62 26 55 30V50Q55 53 52 53H20Z', bread.mid), l('M43 14C52 17 51 27 47 30V51M34 14C43 17 42 27 38 30V51', bread.lo, 2.2),
    p('M18 13C32 13 38 24 31 31V52Q31 55 28 55H8Q5 55 5 52V31C-2 24 4 13 18 13', wood.mid), p('M18 16C29 16 34 25 28 29V50Q28 52 26 52H10Q8 52 8 50V29C2 25 7 16 18 16', bread.hi), l('M14 36L16 38M21 42L20 44M20 27L22 28M13 46L14 45', bread.mid, 2)) },
  croissant: { for: 'bakery', en: 'Croissant', th: 'ครัวซองต์', draw: move('translate(3.8 3.2) scale(0.88)',
    orb(9, 47, 5, 8, bread, 52), orb(55, 47, 5, 8, bread, -52), orb(13, 38, 8, 11, bread, 44), orb(51, 38, 8, 11, bread, -44), orb(21, 30, 9.5, 14, bread, 24), orb(43, 30, 9.5, 14, bread, -24), orb(32, 27, 11, 15, bread),
    e(28, 21, 2.6, 6, bread.hi, 12), e(17, 25, 2.2, 5, bread.hi, 34), e(9, 35, 1.8, 4, bread.hi, 50)) },
  donut: { for: 'bakery', en: 'Donut', th: 'โดนัท', draw: g(
    p('M6 34A26 24 0 1 1 58 34A26 24 0 1 1 6 34M24 31A8 6 0 1 0 40 31A8 6 0 1 0 24 31', bread.lo),
    p('M7 29A25 21 0 0 1 57 29C57 35 53 34 52 39C50 45 45 40 41 43C38 48 32 48 29 44C25 41 21 46 16 42C13 39 14 36 10 36C7 35 7 32 7 29M23 28A9 6.5 0 1 0 41 28A9 6.5 0 1 0 23 28', pink.mid), l('M13 25C15 18 21 14 28 13', pink.hi, 3),
    l('M36 15L39 17M49 23L48 26M20 36L22 38M45 34L48 33', yellow.hi, 2.6), l('M44 17L46 15M19 25L18 28M35 39L38 39M51 30L52 31', teal.mid, 2.6)) },
  cookie: { for: 'bakery', en: 'Cookie', th: 'คุกกี้', draw: g(
    p('M38 7A6 6 0 0 0 42 17A6 6 0 0 0 49 24A5.5 5.5 0 0 0 57 28A26 26 0 1 1 38 7', bread.lo), p('M38 7A6 6 0 0 0 42 17A6 6 0 0 0 49 24A5.5 5.5 0 0 0 54.5 28.5C55 43 42 55 27 54C14 53 6 43 6 31.5C6.5 14 23 3.5 38 7', bread.mid),
    ...[[20, 19, 4], [32, 27, 4.5], [17, 34, 3.8], [29, 41, 4.6], [44, 37, 4], [38, 49, 3], [30, 13, 2.6]].map(([x = 0, y = 0, r = 0]) => g(c(x, y, r, wood.lo), c(x - r * 0.25, y - r * 0.3, r * 0.5, wood.mid))), l('M10 27L11 25M23 49L25 50', bread.hi, 2.6)) },
  bun: { for: 'bakery', en: 'Bun', th: 'ขนมปังก้อน', draw: move('translate(0.6 -2.1)',
    ...['translate(23 3) scale(.6)', 'translate(1 17) scale(.72)'].map(place => move(place,
      p('M4 40C4 53 14 57 32 57C50 57 60 53 60 40Z', bread.hi), cut('M47 17', 'C56 22 60 31 60 40C60 50 48 50 32 50', 'C16 50 4 50 4 40C4 24 16 12 32 12C38 12 43 14 47 17', 'C50 47 55 32 47 17', wood), l('M13 32C15 25 20 20 27 18', wood.hi, 4),
      ...[[33, 21, 20], [41, 25, -30], [36, 31, 60], [26, 29, -20], [46, 34, 10], [20, 37, 40]].map(([x = 0, y = 0, turn = 0]) => e(x, y, 1.6, 2.7, cream.hi, turn))))) },
} satisfies Record<string, Drawing>;

const grocery = {
  water: { for: 'grocery', en: 'Drinking water', th: 'น้ำดื่ม', draw: g(
    b(25, 5, 14, 7, 2, blue.lo), cut('M40 12', 'C40 19 46 19 46 26V54Q46 59 41 59', 'H23Q18 59 18 54V26C18 19 24 19 24 12', 'H35Q38 58 38 52V26C38 20 35 19 35 12', tone('', blue.hi, '#86bce6')), b(18, 29, 28, 14, 0, blue.mid), b(38, 29, 8, 14, 0, blue.lo), p('M29 31C33 36 33 41 29 41C25 41 25 36 29 31', china.hi), b(21.5, 46.5, 3, 9, 1.5, china.hi)) },
  soda: { for: 'grocery', en: 'Soft drink', th: 'น้ำอัดลม', draw: g(
    p('M19 9H45L49 15V51L45 57H19L15 51V15Z', steel.mid), b(15, 15, 34, 36, 0, purple.mid), b(40, 15, 9, 36, 0, purple.lo), e(32, 9, 13, 3, steel.hi), e(32, 9, 8, 1.6, steel.lo), p('M15 41C22 33 28 46 36 39C42 34 46 36 49 38V51H15Z', purple.hi), c(26, 25, 4, purple.hi), c(34, 31, 2.6, purple.hi), c(33, 20, 2, purple.hi), c(22, 33, 1.8, purple.hi)) },
  eggs: { for: 'grocery', en: 'Eggs', th: 'ไข่ไก่', draw: move('translate(3.2 1.2) scale(0.9)',b(8, 34, 48, 12, 0, slate.mid),
    ...[[21, 24], [43, 24], [10.5, 32], [32, 32], [53.5, 32]].map(([x = 0, y = 0]) => g(orb(x, y, 8, 10.5, tone('', '#f0c49b', '#d9a074')), e(x - 3, y - 4, 1.8, 3, '#fbe3c8', 25))),
    p('M3 37C6 32 8 40 13 40C18 40 18 33 21.5 33C25 33 26 40 32 40C38 40 39 33 42.5 33C46 33 46 40 51 40C56 40 58 32 61 37L57 52Q56 55 53 55H11Q8 55 7 52Z', slate.hi), p('M7 48L57 48L57 52Q56 55 53 55H11Q8 55 7 52Z', slate.mid)) },
  'rice-bag': { for: 'grocery', en: 'Rice', th: 'ข้าวสาร', draw: g(
    p('M12 22C12 12 24 8 32 8C40 8 52 12 52 22Z', china.mid), p('M42 10C49 12 52 16 52 22H40Z', china.lo), cut('M42 22', 'H53C57 34 60 47 55 56Q54.5 58 52 58', 'H12Q9.5 58 9 56C4 47 7 34 11 22', 'H42C47 46 45 32 42 22', bread), b(8, 19, 48, 7, 3.5, bread.hi),
    l('M29 53V34', green.lo, 2.2), ...[-1, 1].flatMap(s => [35, 41, 47].map(y => leaf(29, y + 3, 9, s * 48, tone('', green.lo, green.lo), 0.4))), leaf(29, 37, 9, 0, tone('', green.lo, green.lo), 0.4)) },
  milk: { for: 'grocery', en: 'Milk', th: 'นม', draw: g(
    p('M12 25H38V58H14Q12 58 12 56Z', china.mid), p('M38 25L52 25V53L38 58Z', china.lo), p('M12 25L18 12H42L38 25Z', blue.mid), p('M38 25L42 12L52 25Z', blue.lo), b(17, 6, 26, 6.5, 1.5, blue.hi), p('M12 45C17 39 22 48 28 43C32 40 35 41 38 43V58H14Q12 58 12 56Z', blue.mid), p('M38 43L52 39V53L38 58Z', blue.lo), p('M25 29C30 35 29 39 25 39C21 39 20 35 25 29', blue.mid)) },
  crisps: { for: 'grocery', en: 'Crisps', th: 'มันฝรั่งทอด', draw: g(
    cut('M42 7', 'H51C48 20 48 44 51 57', 'H13C16 44 16 20 13 7', 'H41C44 44 44 20 42 7', red), b(11, 5, 42, 6, 1, red.hi), b(11, 53, 42, 6, 1, red.hi), l('M17 6V10M23 6V10M29 6V10M35 6V10M41 6V10M47 6V10M17 54V58M23 54V58M29 54V58M35 54V58M41 54V58M47 54V58', red.lo, 1.2),
    ...['translate(26 25) rotate(-20)', 'translate(37 38) rotate(12)'].map(place => move(place, p('M-12 3C-14-5-5-10 2-8C9-10 14-4 11 3C9 9 2 5-3 7C-7 9-11 8-12 3', yellow.lo), p('M-12 1C-13-6-5-11 2-9C9-11 13-5 11 1C9 6 2 3-3 5C-7 7-11 6-12 1', yellow.mid), l('M-8-1C-5-5 0-4 4-6M-5 2C-2-2 3 0 8-3', yellow.hi, 1.6)))) },
  soap: { for: 'grocery', en: 'Soap', th: 'สบู่', draw: g(
    p('M5 46H59C58 54 53 57 47 57H17C11 57 6 54 5 46', blue.mid), p('M44 46H59C58 54 53 57 47 57H40Q44 52 44 46', blue.lo), b(8, 31, 48, 18, 9, pink.lo), b(8, 26, 48, 18, 9, pink.mid), b(15, 30, 34, 9.5, 4.7, pink.hi),
    c(22, 14, 7.5, blue.hi), c(36, 18, 5, blue.hi), c(41, 9, 3.6, blue.hi), l('M22 10A4.2 4.2 0 0 0 18 14M36 15.5A2.6 2.6 0 0 0 33.5 18', blue.mid, 1.4)) },
  'instant-noodles': { for: 'grocery', en: 'Instant noodles', th: 'บะหมี่กึ่งสำเร็จรูป', draw: g(
    p('M13 23L21 7Q22 5 24 5H50Q53 5 53 8L52 23Z', steel.hi), tub(8, 24, 48, 34, 7, red, 4), e(32, 24, 25, 6.5, cream.mid), p('M10.5 24C10 16 21 13 32 13C43 13 54 16 53.5 24C50 30 14 30 10.5 24', yellow.lo),
    l('M14 23C16 18 20 18 22 21C24 25 28 25 29 21C31 17 35 17 37 21C39 25 42 25 44 21C46 18 49 19 50 22M20 27C25 24 27 28 32 28C37 28 40 25 45 26M22 16.5C26 14.5 29 17.5 33 16C37 14.5 39 17 43 16.5', yellow.hi, 2.5), p('M10 34C18 28 24 40 32 34C40 28 46 40 54 34L52.3 43C45 49 40 38 32 44C24 49 19 39 11.8 44Z', cream.mid)) },
} satisfies Record<string, Drawing>;

const books = {
  book: { for: 'books', en: 'Book', th: 'หนังสือ', draw: move('translate(-0.5 -2)',book(blue, b(25, 15, 22, 13, 2, blue.hi), b(29, 19, 14, 2.2, 1, blue.lo), b(31, 23, 10, 2.2, 1, blue.lo), p('M42 49H49V62L45.5 58.5L42 62Z', red.mid))) },
  notebook: { for: 'books', en: 'Notebook', th: 'สมุด', draw: g(
    b(14, 9, 42, 50, 4, cream.mid), b(12, 6, 42, 50, 4, teal.mid), p('M45 6H50Q54 6 54 10V52Q54 56 50 56H45Z', teal.lo), b(21, 15, 19, 12, 2, cream.hi), ...[11, 19, 27, 35, 43].map(y => b(7, y, 11, 4, 2, steel.mid))) },
  pen: { for: 'books', en: 'Pen', th: 'ปากกา', draw: g(
    l('M8 56C14 48 18 62 24 55C28 50 32 60 38 56', blue.mid, 3), move('rotate(42 32 32)', p('M26 48H38L33.5 60H30.5Z', steel.mid), b(25, 38, 14, 11, 2, blue.lo), b(25, 6, 14, 34, 2, blue.mid), b(34, 6, 5, 34, 2, blue.lo), b(27, -1, 10, 9, 2, steel.mid), p('M35 6Q35 4 37 4H41Q44 4 44 7V24Q42 27 40 24V9H35Z', steel.hi), b(28, 12, 2.6, 20, 1.3, blue.hi))) },
  comic: { for: 'books', en: 'Comic', th: 'หนังสือการ์ตูน', draw: move('translate(2.2 2.2) scale(0.93) rotate(-5 32 32)',
    b(12, 8, 44, 51, 3, slate.hi), b(8, 5, 45, 51, 3, cream.hi), b(12, 9, 37, 23, 1, blue.mid), p(burst(30, 20.5, 16, 11, 11, 0.36), yellow.mid), p(burst(30, 20.5, 9, 6, 11, 0.36), red.mid),
    b(12, 35, 18, 17, 1, yellow.mid), p('M14 42A7 5.5 0 1 1 22 46.5L17 50L18 46A6 5 0 0 1 14 42', cream.hi), b(33, 35, 16, 17, 1, red.mid), l('M36 49L46 38M36 43L41 38M41 49L46 44', yellow.mid, 2.2)) },
  atlas: { for: 'books', en: 'Atlas', th: 'สมุดแผนที่', draw: g(book(orange, c(36, 27, 14.5, blue.lo), c(36, 27, 13, blue.mid), p('M27 18C31 14 36 14 37 17C38 20 33 20 33 23C33 26 28 27 26 24C25 22 25 20 27 18M36 25C41 22 47 24 46.5 28C46 33 42 38 39 37C36 35 39 32 36 30C34 28 34 26 36 25', green.hi))) },
} satisfies Record<string, Drawing>;

const clothes = {
  shirt: { for: 'clothes', en: 'T-shirt', th: 'เสื้อยืด', draw: move('translate(2.9 3.1) scale(0.91)',
    cut('M43 9', 'L51 12L61 26L51 33L48 29V53Q48 56 45 56', 'H19Q16 56 16 53V29L13 33L3 26L13 12L21 9C25 16 39 16 43 9', 'H39Q41 40 40 28L44 18Z', teal), p('M21 9C25 16 39 16 43 9L39.5 7.5C36 11.5 28 11.5 24.5 7.5Z', teal.hi), b(20, 26, 10, 10, 2, teal.hi)) },
  trousers: { for: 'clothes', en: 'Trousers', th: 'กางเกง', draw: g(
    p('M16 6H48L53 58H36L32 27L28 58H11Z', blue.mid), p('M40 6H48L53 58H45Q46 30 40 6', blue.lo), p('M16 6H48L48.7 13H15.3Z', blue.lo), p('M12 52H28.8L28 58H11ZM35.2 52H52.4L53 58H36Z', blue.hi), l('M32 14V24M17 16Q23 21 25 15M47 16Q41 21 39 15', blue.hi, 1.8), c(32, 9.6, 1.8, yellow.mid)) },
  dress: { for: 'clothes', en: 'Dress', th: 'เดรส', draw: g(
    p('M21 5H26Q32 16 38 5H43L46 17C42 21 41 25 42 29L56 54C44 60 20 60 8 54L22 29C23 25 22 21 18 17Z', pink.mid), p('M42 31L56 54C52 56 48 57 44 57.7C46 48 44 38 38 31ZM30 33C31 42 30 50 27 58C24 57.9 22 57.6 20 57.3C25 49 28 41 30 33', pink.lo), b(21, 26, 22, 5.5, 2, purple.mid), l('M22 16L23 21', pink.hi, 3)) },
  cap: { for: 'clothes', en: 'Cap', th: 'หมวก', draw: move('translate(-1.1 1.7)',
    cut('M38 15', 'C48 19 52 30 51 44', 'C38 40 18 41 6 47C3 30 13 13 31 13C34 13 36 14 38 15', 'C46 42.5 43 42 40 41.7C42 31 41 22 38 15', red), p('M23 42C36 37 54 37 60 45C62 49 59 52 55 50C44 46 34 46 23 48.5Q21 45 23 42', blue.mid), p('M23 45.5C36 42 50 43 60 48.5C59 51.5 57 51 55 50C44 46 34 46 23 48.5Z', blue.lo),
    l('M30 14C23 20 19 30 19 41', red.lo, 1.8), e(31, 12.5, 4, 2.6, blue.mid), e(12.5, 30, 2.2, 6, red.hi, 22)) },
  shoes: { for: 'clothes', en: 'Shoes', th: 'รองเท้า', draw: move('translate(2.4 3.8) scale(0.91)',
    ...['translate(8 -13)', ''].map((place, i) => move(place,
      p('M4 45H53V50Q53 55 48 55H9Q4 55 4 50Z', china.lo), p('M5 26C5 23 8 22 10 23.5C14 27 19 26 21 23L25 20.5C27 19.5 28.5 20 29.5 21.5C33 28 38 32 45 33.5C51 35 53 39 53 47H4C4.5 40 6.5 34 5 26', i ? yellow.mid : yellow.lo),
      ...(i ? [p('M4 47C5 42 5.7 38 5.7 34C12 35 15 40 15 47ZM38 47C38 40 41 36 46 33.8C51.5 35.5 53 39 53 47Z', yellow.lo), l('M25 31L30 27M30 35.5L35 31', china.mid, 2.6)] : []), b(3.5, 46, 50, 4.5, 2.2, china.mid)))) },
  bag: { for: 'clothes', en: 'Bag', th: 'กระเป๋า', draw: g(
    l('M20 29V20C20 4 44 4 44 20V29', wood.lo, 4.6), cut('M46 26', 'H54L59 53Q59 58 54 58', 'H10Q5 58 5 53L10 26', 'H44Q49 56 48.5 50Z', wood), p('M10 26H54L51 40Q50 43 46 43H18Q14 43 13 40Z', wood.hi), b(28, 38, 8, 10, 2.5, yellow.mid)) },
} satisfies Record<string, Drawing>;

const rose = (cx: number, cy: number, r: number, t: Tone) => move(`translate(${cx} ${cy}) scale(${r / 14})`,
  cut('M10.5-7.5', 'C13-7.5 14-5 14-2C14 7 8 14 0 14', 'C-8 14-14 7-14-2C-14-5-13-7.5-10.5-7.5C-9-12-4-14 0-14C4-14 9-12 10.5-7.5', 'C8 11 13 3 10.5-7.5', t),
e(0, -6, 8.5, 6, t.lo), l('M-4-5C-5-9 3-10 4-6.5C4.5-3-2-2.5-1.5-5.5', t.hi, 2), l('M10-5C10 1 3 5-5 3.5M-10.5-4C-10.5 3-5 9 2 9.5', t.lo, 1.6));

const flowers = {
  rose: { for: 'flowers', en: 'Rose', th: 'กุหลาบ', draw: g(l('M32 32V58', green.lo, 3.4), leaf(32, 55, 21, -56, green, 0.42), leaf(32, 50, 20, 56, green, 0.42), leaf(32, 34, 13, -118), leaf(32, 34, 13, 118), rose(32, 21, 16, red)) },
  bouquet: { for: 'flowers', en: 'Bouquet', th: 'ช่อดอกไม้', draw: g(
    ...[[20, 30, 20, -50], [44, 30, 20, 50], [27, 24, 19, -16], [37, 24, 19, 16]].map(([x = 0, y = 0, size = 0, turn = 0]) => leaf(x, y, size, turn, tone('', green.mid, green.mid))), p('M10 30L54 30L38 48L43 58H21L26 48Z', cream.mid), p('M40 30H54L38 48L43 58H33L34 48Z', cream.lo),
    rose(19, 25, 9, pink), rose(45, 25, 9, pink), rose(32, 17, 9.5, pink), rose(32, 32, 9.5, pink), p('M25 45H39V50H25Z', pink.lo)) },
  garland: { for: 'flowers', en: 'Garland', th: 'พวงมาลัย', draw: move('translate(1.8 2.7) scale(.93)',
    <circle cx="32" cy="24" r="15" fill="none" stroke={cream.lo} strokeWidth="9.5" />,
    ...Array.from({ length: 24 }, (_, i) => move(`rotate(${i * 15} 32 24)`, e(32, 8.7, 1.9, 5.7, i % 6 === 3 ? red.mid : cream.hi))),
    ...[25, 32, 39].map((x, i) => g(l(`M32 42L${x} ${47 + i % 2 * 1.5}V52`, cream.lo, 5.4), ...[0, 1].map(j => e(x, 47.5 + j * 4.3 + i % 2 * 1.5, 1.9, 2.1, cream.hi)), e(x, 55.5 + i % 2 * 1.5, 2.9, 3, red.mid))), leaf(32, 42, 11, -100, tone('', green.mid, green.mid), 0.4), leaf(32, 42, 11, 100, tone('', green.mid, green.mid), 0.4), rose(32, 40, 8, red)) },
  orchid: { for: 'flowers', en: 'Orchid', th: 'กล้วยไม้', draw: move('translate(2.8 2.2) scale(0.92)',
    l('M34 58C50 50 56 34 53 12', green.mid, 3.2), orb(53, 10, 4, 5, purple), orb(56, 22, 4.5, 5.5, purple),
    ...[0, 128, 232].map(turn => move(`rotate(${turn} 28 32)`, e(28, 17, 7, 12, purple.hi))), orb(15, 28, 12, 10, purple, -10), orb(41, 28, 12, 10, purple, 10), p('M28 30C36 32 37 40 32 45Q28 48 24 45C19 40 20 32 28 30', pink.lo), c(28, 32, 3.4, yellow.mid)) },
  'potted-plant': { for: 'flowers', en: 'Potted plant', th: 'ไม้กระถาง', draw: g(
    leaf(32, 42, 28, -62, green, 0.38), leaf(32, 42, 28, 62, green, 0.38), leaf(32, 42, 34, -32, green, 0.34), leaf(32, 42, 34, 32, green, 0.34), leaf(32, 42, 38, 0, green, 0.32), tub(16, 42, 32, 17, 4, orange), b(13, 37, 38, 8, 2, orange.mid), p('M42 37H49Q51 37 51 39V43Q51 45 49 45H42Z', orange.lo), l('M21.5 49.5L22.2 54', orange.hi, 2.6)) },
} satisfies Record<string, Drawing>;

const pharmacy = {
  pills: { for: 'pharmacy', en: 'Pills', th: 'ยาเม็ด', draw: move('translate(0.4 1.4)',
    move('rotate(-12 26 28)', b(9, 7, 34, 44, 4, steel.lo), b(9, 5, 34, 44, 4, steel.mid), ...[14, 27, 40].flatMap(y => [18, 34].map(x => orb(x, y, 5.5, 5, yellow)))),
    move('rotate(-38 44 46)', b(28, 38, 32, 15, 7.5, china.mid), p('M44 38H52.5A7.5 7.5 0 0 1 52.5 53H44Z', red.mid))) },
  syrup: { for: 'pharmacy', en: 'Cough syrup', th: 'ยาน้ำ', draw: move('translate(-2.2 0)',
    b(20, 5, 16, 10, 2, china.lo), cut('M35 14', 'C35 20 46 20 46 28V54Q46 59 41 59', 'H15Q10 59 10 54V28C10 20 21 20 21 14', 'H35Q39 58 39 52V28C39 21 31 20 31 14', wood), b(10, 32, 36, 18, 0, cream.hi), p('M25.5 35H30.5V38.5H34V43.5H30.5V47H25.5V43.5H22V38.5H25.5Z', green.mid), l('M53 34V56', china.lo, 3.4), e(53, 27, 5.5, 8, china.lo), e(53, 27, 3.5, 5.6, red.mid)) },
  mask: { for: 'pharmacy', en: 'Face mask', th: 'หน้ากากอนามัย', draw: move('translate(3.8 1.2) scale(0.88)',
    l('M12 24C0 20 0 44 13 42M52 24C64 20 64 44 51 42', china.lo, 2.8), p('M10 20Q32 10 54 20V40Q48 55 32 55Q16 55 10 40Z', teal.hi), p('M46 17.2Q50 18.2 54 20V40Q49 52 38 54.5Q47 45 46 17.2', teal.mid), p('M10 20Q32 10 54 20V25Q32 15 10 25Z', china.mid), l('M13 32Q32 25 51 32M13 39Q32 35 51 39M17 46Q32 45 47 46', teal.lo, 1.8)) },
  plaster: { for: 'pharmacy', en: 'Plaster', th: 'พลาสเตอร์ปิดแผล', draw: move('translate(1.9 1.9) scale(0.93) rotate(-40 32 32)',
    b(-1, 23, 66, 21, 10.5, bread.lo), b(-1, 21, 66, 21, 10.5, bread.mid), b(21, 21, 22, 21, 0, bread.hi), ...[26, 32, 38].flatMap(x => [27, 31.5, 36].map(y => c(x, y, 1.3, bread.lo))), ...[7, 13, 51, 57].flatMap(x => [28.5, 34.5].map(y => c(x, y, 1.3, bread.lo)))) },
  thermometer: { for: 'pharmacy', en: 'Thermometer', th: 'ปรอทวัดไข้', draw: move('translate(2.7 2.4) scale(0.92) rotate(38 32 32)',
    b(22.5, -2, 19, 54, 9.5, china.mid), p('M34-1.7A9.5 9.5 0 0 1 41.5 7.5V46H36.5V7Q36.5 1 34-1.7', china.lo), c(32, 52, 13, china.mid), p('M43.4 45.7A13 13 0 0 1 23 61.4A15 15 0 0 0 43.4 45.7', china.lo), c(32, 52, 8.5, red.mid), b(29.5, 12, 5, 38, 2.5, red.mid), c(29.2, 49.5, 2.3, red.hi), l('M37.5 11H41M37.5 18H41M37.5 25H41M37.5 32H41', steel.lo, 2)) },
} satisfies Record<string, Drawing>;

const beauty = {
  shampoo: { for: 'beauty', en: 'Shampoo', th: 'แชมพู', draw: g(
    p('M17 9Q17 5 21 5H34Q38 5 38 9V18H27V11.5H23Q23 14 20 14Q17 14 17 9', steel.mid), b(23, 16, 18, 7, 2, steel.mid), cut('M42 22', 'C48 23 50 27 50 32V54Q50 59 45 59', 'H19Q14 59 14 54V32C14 27 16 23 22 22', 'H37Q42 57 42 50V32C42 26 40 23 36 22', purple), b(14, 34, 36, 15, 0, purple.hi), leaf(32, 48, 13, -38, green, 0.42), leaf(32, 48, 13, 38, green, 0.42), b(18, 27, 3, 5, 1.5, purple.hi)) },
  lipstick: { for: 'beauty', en: 'Lipstick', th: 'ลิปสติก', draw: g(
    cut('M37 5', 'C42 8 42 14 42 24', 'H22V17C22 12 32 7 37 5', 'H35C36 16 37 10 37 5', red), b(21, 23, 22, 14, 1, yellow.mid), b(36, 23, 7, 14, 1, yellow.lo), b(16, 35, 32, 24, 3, slate.mid), p('M38 35H45Q48 35 48 38V56Q48 59 45 59H38Z', slate.lo)) },
  scissors: { for: 'beauty', en: 'Scissors', th: 'กรรไกร', draw: g(
    ...[1, -1].map(s => move(`translate(32 33) scale(${s} 1) rotate(22)`, p('M-4 6L-4.5-26Q-3.5-31 0-29Q5-20 4 6Z', s > 0 ? steel.mid : steel.hi), l('M0 5L-3 10', s > 0 ? red.lo : red.mid, 7), <ellipse cx="-5.5" cy="18" rx="7" ry="8.5" fill="none" stroke={s > 0 ? red.lo : red.mid} strokeWidth="5" />)), c(32, 33, 2.8, steel.lo)) },
  'nail-polish': { for: 'beauty', en: 'Nail polish', th: 'ยาทาเล็บ', draw: g(
    p('M25 6Q25 5 27 5H37Q39 5 39 6L41 30H23Z', slate.mid), p('M34 5H37Q39 5 39 6L41 30H35Z', slate.lo), b(24, 29, 16, 5, 0, glass.lo), cut('M42 33', 'Q52 35 52 43V53Q52 59 46 59', 'H18Q12 59 12 53V43Q12 35 22 33', 'H38Q44 56 43 48Q43 36 36 33', pink), b(17, 41, 4, 11, 2, pink.hi)) },
} satisfies Record<string, Drawing>;

const repair = {
  spanner: { for: 'repair', en: 'Spanner', th: 'ประแจ', draw: move('translate(2.1 4.7) scale(0.89) rotate(42 32 32)',
    p('M25 -3V9L32 13L39 9V-3C48 1 49 16 39 21V44C47 49 45 66 32 66C19 66 17 49 25 44V21C15 16 16 1 25-3M32 48.5L26.5 51.7V58.3L32 61.5L37.5 58.3V51.7Z', steel.mid), p('M39-3C48 1 49 16 39 21V44C47 49 45 66 32 66V61.5L37.5 58.3V51.7L34 49.6V20Q41 17 39 9Z', steel.lo), b(28, 24, 3, 18, 1.5, steel.hi)) },
  tyre: { for: 'repair', en: 'Tyre', th: 'ยางรถ', draw: g(
    <circle cx="32" cy="32" r="25" fill="none" stroke={slate.lo} strokeWidth="5" strokeDasharray="5.045 1.5" />, c(32, 32, 24.5, slate.mid), p('M32 12A20 20 0 0 1 52 32H49A17 17 0 0 0 32 15Z', slate.hi), c(32, 32, 14.5, steel.mid), c(32, 32, 12, steel.hi), ...[0, 72, 144, 216, 288].map(turn => move(`rotate(${turn} 32 32)`, p('M29 22Q32 20.5 35 22L33.5 28H30.5Z', slate.lo))), c(32, 32, 3, slate.lo)) },
  battery: { for: 'repair', en: 'Battery', th: 'แบตเตอรี่', draw: g(
    b(12, 8, 12, 9, 2, red.mid), b(40, 8, 12, 9, 2, slate.lo), tub(7, 20, 50, 36, 0, teal, 4), b(5, 15, 54, 9, 2.5, slate.mid), p('M45 15H56.5Q59 15 59 17.5V21.5Q59 24 56.5 24H45Z', slate.lo), p('M35 27L22 43H30L27 53L41 37H33Z', yellow.mid)) },
  'light-bulb': { for: 'repair', en: 'Light bulb', th: 'หลอดไฟ', draw: g(
    cut('M46 9.5', 'C55 16 55 30 48 36C44 40 43 42 42 46', 'H22C21 42 20 40 16 36C6 26 12 5 32 5C37 5 42 6.5 46 9.5', 'H36C38 38 52 28 46 9.5', yellow), l('M27 44L25 29L29 32L32 28L35 32L39 29L37 44', orange.lo, 2.2), e(19, 20, 2.8, 6.5, yellow.hi, 28), b(21, 45, 22, 5, 2.5, steel.mid), b(22, 50, 20, 4.5, 2.2, steel.lo), p('M25 54.5H39L36 59H28Z', steel.mid)) },
  phone: { for: 'repair', en: 'Phone', th: 'โทรศัพท์มือถือ', draw: move('translate(2.4 3.1) scale(0.9) rotate(8 32 32)',
    b(18, 5, 32, 55, 6, slate.lo), b(16, 4, 32, 55, 6, slate.mid), b(19, 8, 26, 47, 3, blue.hi), c(37, 21, 5, yellow.mid), p('M19 41C24 34 29 36 33 41C37 34 42 34 45 38V52Q45 55 42 55H22Q19 55 19 52Z', blue.mid), b(28, 5.5, 8, 3.6, 1.8, slate.mid), b(26, 51, 12, 1.8, 0.9, blue.hi)) },
} satisfies Record<string, Drawing>;

const other = {
  box: { for: 'other', en: 'Box', th: 'กล่อง', draw: g(
    p('M32 7L59 18L32 30L5 18Z', bread.hi), p('M5 18L32 30V59L5 47Z', bread.mid), p('M59 18L32 30V59L59 47Z', bread.lo), p('M15 14L42 25.5V37L48 34V23L21 11.5Z', wood.hi)) },
  gift: { for: 'other', en: 'Gift', th: 'ของขวัญ', draw: g(
    tub(9, 27, 46, 31, 0, red, 3), b(5, 19, 54, 11, 2.5, red.mid), p('M45 19H56.5Q59 19 59 21.5V27.5Q59 30 56.5 30H45Z', red.lo), b(27, 19, 10, 39, 0, yellow.mid), p('M32 19C22 21 12 17 14 10C16 3 28 6 32 19', yellow.mid), p('M32 19C42 21 52 17 50 10C48 3 36 6 32 19', yellow.lo), p('M28.5 15.5C23 16 18 14 19 11C21 8 26 11 28.5 15.5M35.5 15.5C41 16 46 14 45 11C43 8 38 11 35.5 15.5', orange.lo), b(28, 14, 8, 7, 2.5, yellow.hi)) },
  ticket: { for: 'other', en: 'Ticket', th: 'ตั๋ว', draw: move('translate(4.5 3.9) scale(0.85) rotate(-18 32 32)',
    p('M4 20Q4 17 7 17H57Q60 17 60 20V27A5 5 0 0 0 60 37V46Q60 49 57 49H7Q4 49 4 46V37A5 5 0 0 0 4 27Z', orange.mid), p('M44 17H57Q60 17 60 20V27A5 5 0 0 0 60 37V46Q60 49 57 49H44Z', orange.lo), l('M44 20.5V21M44 26V26.5M44 31.5V32M44 37V37.5M44 42.5V43', cream.hi, 2.6), p(burst(25, 33, 10, 10, 5, 0.55), cream.hi)) },
  basket: { for: 'other', en: 'Basket', th: 'ตะกร้า', draw: g(
    l('M12 30C12 0 52 0 52 30', wood.lo, 4.6), tub(7, 30, 50, 28, 6, bread, 5), ...[0, 1, 2].flatMap(row => [0, 1, 2, 3, 4].map(i => b(11.5 + row * 1.2 + i * 8.6 - row * i * 0.5 + (row % 2) * 2.5, 36.5 + row * 6.8, 5.5, 3.6, 1.8, i > 3 ? wood.mid : bread.lo))), b(4, 27, 56, 7, 3.5, wood.mid)) },
} satisfies Record<string, Drawing>;

export const art = { ...fruit, ...noodles, ...restaurant, ...cafe, ...bakery, ...grocery, ...books, ...clothes, ...flowers, ...pharmacy, ...beauty, ...repair, ...other } satisfies Record<string, Drawing>;
