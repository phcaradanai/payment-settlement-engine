import { CylinderGeometry, type Group, Mesh, PlaneGeometry, TorusGeometry } from 'three';
import type { Pile } from '../stage';
import { Kit, drawn, lamp, paint } from './kit';

// Every building stands on its own origin and faces +z. The coins lie in front of it, around (0, 0, 2.1).
// Shapes and things only, no people: this is a map of accounts.

const wood = () => paint('#8a5a3c'), stone = () => paint('#f3ead8'), dark = () => paint('#12313d', 0.5);
const warm = () => lamp('#ffc978', 1.9), lantern = () => lamp('#ff5f45', 1.9);

/** Striped cloth over a counter, with a scalloped edge. */
function awning(k: Kit, a: string, b: string, w: number, y: number, z: number, depth = 1.1, tilt = 0.42) {
  const n = Math.max(5, Math.round(w / 0.36) | 1), step = w / n;
  for (let i = 0; i < n; i++) {
    const x = -w / 2 + step * (i + 0.5), m = paint(i % 2 ? b : a, 0.85);
    k.box(m, step, 0.07, depth, x, y, z, [tilt, 0, 0], 0.03);
    k.add(new CylinderGeometry(step / 2, step / 2, 0.06, 16, 1, false, 0, Math.PI), m, x, y - Math.sin(tilt) * depth / 2 + 0.03, z + Math.cos(tilt) * depth / 2, [Math.PI / 2, Math.PI / 2, 0]);
  }
}
function hang(k: Kit, x: number, y: number, z: number, r = 0.2) {
  k.rod(dark(), 0.012, 0.3, x, y + r * 0.7, z).ball(lantern(), r, x, y, z, [1, 0.86, 1]).rod(dark(), r * 0.5, 0.05, x, y + r * 0.76, z).rod(dark(), r * 0.5, 0.05, x, y - r * 0.92, z);
}

/** The card provider is the thing everyone knows it by: the terminal on the counter. */
function provider() {
  const k = new Kit(), body = paint('#255f86', 0.45), deep = paint('#173f5c', 0.5), key = paint('#d6ecf5', 0.6);
  const lean: [number, number, number] = [-0.2, 0, 0];
  k.box(deep, 2.6, 0.35, 2.2, 0, 0, -0.1, undefined, 0.14);
  k.box(body, 2.1, 3.5, 0.75, 0, 0.25, -0.15, lean, 0.24);
  const screen = lamp('#fff', 1.15, drawn(256, 176, g => {
    g.fillStyle = '#0c3f55'; g.fillRect(0, 0, 256, 176);
    g.strokeStyle = '#8ff0c6'; g.lineWidth = 16; g.lineCap = g.lineJoin = 'round';
    g.beginPath(); g.moveTo(92, 78); g.lineTo(118, 104); g.lineTo(168, 48); g.stroke();
    g.fillStyle = '#bfe9f5'; g.fillRect(58, 134, 140, 12);
  }));
  k.box(dark(), 1.76, 1.24, 0.1, 0, 2.05, 0.05, lean, 0.1);
  for (let r = 0; r < 3; r++) for (let c = 0; c < 3; c++) k.box(r === 2 && c !== 1 ? paint(c ? '#4fc79a' : '#ff7a6b', 0.6) : key, 0.4, 0.24, 0.12, -0.52 + c * 0.52, 1.42 - r * 0.36, 0.42 + r * 0.075, lean, 0.05);
  // A card in the slot, and the receipt coming out at the top.
  k.box(paint('#ffbf47', 0.4), 1.15, 0.06, 0.9, 0, 0.42, 1.05, [0.05, 0, 0], 0.03).box(dark(), 1.15, 0.065, 0.16, 0, 0.42, 1.18, [0.05, 0, 0], 0.02);
  k.box(paint('#fffaf0', 0.9), 1.2, 0.95, 0.03, 0, 3.5, -0.62, [-0.32, 0, 0], 0.01).box(paint('#fffaf0', 0.9), 1.2, 0.5, 0.03, 0, 4.32, -0.98, [-0.75, 0, 0], 0.01);
  const g = k.build();
  const glass = new Mesh(new PlaneGeometry(1.56, 1.04), screen);
  glass.position.set(0, 2.68, 0.115); glass.rotation.x = lean[0];
  g.add(glass);
  return g;
}

function bank() {
  const k = new Kit(), s = stone(), roof = paint('#2f6f8f', 0.6);
  k.box(s, 4.1, 0.22, 2.7, 0, 0, -0.1).box(s, 3.8, 0.22, 2.4, 0, 0.22, -0.15).box(s, 3.5, 0.2, 2.1, 0, 0.44, -0.2);
  k.box(paint('#e2d6bf'), 2.9, 1.9, 1.3, 0, 0.6, -0.5);
  for (const x of [-1.35, -0.62, 0.62, 1.35]) k.rod(s, 0.17, 1.72, x, 0.68, 0.55, 0.14).box(s, 0.44, 0.12, 0.44, x, 0.62, 0.55).box(s, 0.44, 0.12, 0.44, x, 2.34, 0.55);
  k.box(warm(), 0.72, 1.35, 0.06, 0, 0.64, 0.16, undefined, 0.03);
  k.box(s, 3.4, 0.28, 2.05, 0, 2.44, -0.2);
  // The gable: a three-sided prism with a coin set into it.
  k.add(new CylinderGeometry(1.95, 1.95, 1.95, 3), roof, 0, 3.12, -0.2, [Math.PI / 2, Math.PI, 0], [1, 1, 0.42]);
  k.add(new CylinderGeometry(0.3, 0.3, 0.1, 28), paint('#ffbf47', 0.3, 0.6), 0, 3.08, 0.8, [Math.PI / 2, 0, 0]);
  return k.build();
}

function mangoStall() {
  const k = new Kit(), w = wood(), fruit = paint('#ffb52e', 0.5), ripe = paint('#ff9130', 0.5), leaf = paint('#4f9d5b');
  k.box(w, 2.9, 0.85, 1.2, 0, 0.12, 0).box(paint('#a8714b'), 3.1, 0.1, 1.4, 0, 0.95, 0);
  for (const x of [-1.4, 1.4]) k.rod(w, 0.06, 2.7, x, 0, -0.55).rod(w, 0.06, 2.25, x, 0, 0.6);
  k.box(paint('#fff3d6'), 2.8, 1.5, 0.08, 0, 1.0, -0.58);
  awning(k, '#ffc83d', '#fff6e0', 3.4, 2.45, 0.1, 1.75, 0.26);
  for (const [i, x] of [-0.95, 0, 0.95].entries()) {
    k.box(paint('#c78b5c'), 0.84, 0.24, 0.8, x, 1.04, 0.12, [0.16, 0, 0], 0.03);
    for (let n = 0; n < 9; n++) k.ball(n % 4 === i ? ripe : fruit, 0.15, x - 0.25 + (n % 3) * 0.25, 1.33 + (n > 5 ? 0 : 0.05) - Math.floor(n / 3) * 0.03, -0.1 + Math.floor(n / 3) * 0.23, [1.25, 0.9, 0.9], [0, n * 0.9, 0.2]);
    k.ball(leaf, 0.09, x + 0.12, 1.5, 0.02, [1.6, 0.3, 0.8], [0, i, 0.3]);
  }
  hang(k, -0.7, 2.02, 0.35, 0.13); hang(k, 0.7, 2.02, 0.35, 0.13);
  // One mango the size of a person says what is sold here.
  k.ball(fruit, 0.62, 0, 3.42, -0.25, [1.25, 0.88, 0.85], [0, 0.35, 0.3]).ball(leaf, 0.24, 0.62, 3.86, -0.3, [1.5, 0.22, 0.7], [0, 0.3, 0.5]).rod(w, 0.05, 0.5, 0, 2.62, -0.25);
  return k.build();
}

function noodleBar() {
  const k = new Kit(), red = paint('#c8412f', 0.65), w = wood(), white = paint('#fff7ea', 0.4);
  k.box(paint('#7a3a2c'), 3.0, 2.0, 1.5, 0, 0.1, -0.5).box(warm(), 2.4, 1.0, 0.06, 0, 0.95, 0.24, undefined, 0.03);
  k.box(w, 3.2, 0.14, 0.75, 0, 0.92, 0.55).box(red, 3.0, 0.78, 0.12, 0, 0.12, 0.5);
  for (const [i, x] of [-1.0, 0, 1.0].entries()) k.rod(dark(), 0.05, 0.5, x, 0.05, 1.25).rod(paint(['#ffbf47', '#62bdfb', '#ffbf47'][i]!), 0.21, 0.1, x, 0.54, 1.25);
  // Two roofs, each with its corners lifted a little.
  for (const [y, s] of [[2.1, 1], [2.62, 0.68]] as const) {
    k.box(red, 3.7 * s, 0.16, 2.3 * s, 0, y, -0.25, undefined, 0.08).box(paint('#e35a43', 0.6), 3.2 * s, 0.24, 1.8 * s, 0, y + 0.14, -0.25, undefined, 0.1);
    for (const x of [-1, 1]) k.box(red, 0.5, 0.13, 2.3 * s, x * 1.86 * s, y + 0.05, -0.25, [0, 0, x * 0.5], 0.06);
  }
  // The bowl on the roof, with its noodles and chopsticks.
  k.rod(white, 0.36, 0.5, 0, 3.0, -0.25, 0.78, 32).add(new TorusGeometry(0.76, 0.05, 8, 36), paint('#3b7fb8', 0.4), 0, 3.5, -0.25, [Math.PI / 2, 0, 0]);
  for (let i = 0; i < 4; i++) k.add(new TorusGeometry(0.2 + i * 0.11, 0.055, 8, 28), paint('#ffd98a', 0.7), (i % 2) * 0.06, 3.47 + (3 - i) * 0.035, -0.25, [Math.PI / 2, 0, 0]);
  for (const x of [0.1, 0.28]) k.rod(w, 0.035, 1.5, x, 3.4, -0.1, 0.045, 10);
  for (const x of [-1.62, -0.55, 0.55, 1.62]) hang(k, x, 1.78, 0.78, 0.2);
  return k.build();
}

function bookshop() {
  const k = new Kit(), wall = paint('#3f7f78'), trim = paint('#f6ead2'), spines = ['#e8674f', '#ffbf47', '#62bdfb', '#f6ead2', '#9c7bd1', '#4fa37a'];
  k.box(wall, 2.7, 3.0, 1.9, 0, 0.1, -0.45, undefined, 0.08).box(paint('#2b5c57'), 2.95, 0.2, 2.15, 0, 3.08, -0.45);
  k.box(trim, 1.72, 1.36, 0.08, -0.32, 0.66, 0.52).box(warm(), 1.54, 1.18, 0.06, -0.32, 0.75, 0.55, undefined, 0.02);
  for (const y of [0.78, 1.36]) {
    k.box(wood(), 1.54, 0.05, 0.16, -0.32, y, 0.62, undefined, 0.02);
    for (let i = 0, x = -1.0; x < 0.36; i++) { const w = 0.08 + ((i * 7) % 4) * 0.018, h = 0.3 + ((i * 5) % 4) * 0.045; k.box(paint(spines[(i + (y > 1 ? 2 : 0)) % 6]!), w, h, 0.13, x + w / 2, y + 0.05, 0.62, undefined, 0.012); x += w + 0.02; }
  }
  k.box(trim, 0.7, 1.62, 0.08, 0.95, 0.12, 0.52).box(paint('#e8674f'), 0.56, 1.5, 0.06, 0.95, 0.14, 0.57);
  awning(k, '#2b5c57', '#f6ead2', 2.9, 2.3, 0.85, 0.8, 0.5);
  for (const x of [-0.75, 0.05, 0.85]) k.box(trim, 0.44, 0.5, 0.06, x, 2.5, 0.52).box(warm(), 0.34, 0.4, 0.06, x, 2.55, 0.54, undefined, 0.02);
  // An open book for a roof sign.
  for (const s of [-1, 1]) k.box(paint('#fffaf0', 0.9), 0.95, 0.12, 1.25, s * 0.45, 3.52, -0.35, [0.45, 0, s * 0.28], 0.03).box(paint('#e8674f'), 1.02, 0.06, 1.35, s * 0.48, 3.44, -0.36, [0.45, 0, s * 0.28], 0.02);
  k.box(wood(), 0.9, 0.09, 0.34, -1.9, 0.4, 0.55).rod(wood(), 0.04, 0.4, -2.2, 0, 0.55).rod(wood(), 0.04, 0.4, -1.6, 0, 0.55);
  return k.build();
}

function shop(name: string) {
  const k = new Kit(), hue = [...name].reduce((n, c) => (n * 31 + c.charCodeAt(0)) % 360, 7);
  const wall = `hsl(${hue}, 34%, 58%)`, cloth = `hsl(${(hue + 40) % 360}, 62%, 56%)`;
  k.box(paint(wall), 2.7, 2.3, 1.7, 0, 0.1, -0.45).box(paint(cloth), 2.95, 0.18, 1.95, 0, 2.36, -0.45);
  k.box(warm(), 1.3, 0.95, 0.06, -0.5, 0.75, 0.42, undefined, 0.02).box(wood(), 0.66, 1.45, 0.08, 0.8, 0.12, 0.42);
  awning(k, cloth, '#fff6e0', 2.9, 1.95, 0.8, 0.85, 0.42);
  return k.build();
}

/** What we earn ourselves: a small round booth with a money slot in its roof. */
function fees() {
  const k = new Kit(), jade = paint('#3d9b7d', 0.6), cream = stone();
  k.rod(cream, 1.0, 0.16, 0, 0, -0.2, 1.0, 36).rod(jade, 0.78, 0.8, 0, 0.16, -0.2, 0.78, 36).rod(cream, 0.88, 0.09, 0, 0.94, -0.2, 0.88, 36);
  k.rod(warm(), 0.58, 0.66, 0, 1.03, -0.2, 0.58, 32);
  for (let i = 0; i < 6; i++) k.rod(cream, 0.05, 0.66, Math.sin(i * 1.047 + 0.5) * 0.72, 1.03, -0.2 + Math.cos(i * 1.047 + 0.5) * 0.72);
  k.ball(jade, 0.98, 0, 1.66, -0.2, [1, 0.62, 1]).rod(cream, 1.0, 0.08, 0, 1.66, -0.2, 1.0, 36);
  k.add(new CylinderGeometry(0.34, 0.34, 0.09, 28), paint('#ffbf47', 0.3, 0.6), 0, 2.42, -0.2, [Math.PI / 2, 0, 0]).box(dark(), 0.62, 0.05, 0.2, 0, 2.23, -0.2, undefined, 0.02);
  return k.build();
}

export function building(p: Pile): Group {
  if (p.kind === 'provider') return provider();
  if (p.kind === 'bank') return bank();
  if (p.kind === 'fees') return fees();
  if (/mango|fruit/i.test(p.name)) return mangoStall();
  if (/noodle|soup|kitchen/i.test(p.name)) return noodleBar();
  if (/book|paper/i.test(p.name)) return bookshop();
  return shop(p.name);
}
export const heights: Record<Pile['kind'], number> = { provider: 4.6, bank: 4.2, fees: 3.0, merchant: 4.4 };

/** Put into one kit, so that all trees together are drawn as one. */
export function tree(k: Kit, x: number, z: number, s: number) {
  const leaves = paint('#3fa06f', 0.85), light = paint('#69c08a', 0.85);
  k.rod(wood(), 0.09 * s, 0.75 * s, x, 0, z);
  k.ball(leaves, 0.6 * s, x, 1.1 * s, z, [1, 0.95, 1]).ball(light, 0.4 * s, x + 0.24 * s, 1.52 * s, z + 0.12 * s).ball(leaves, 0.36 * s, x - 0.32 * s, 1.42 * s, z - 0.1 * s);
}
export function lampPost() {
  const k = new Kit();
  k.rod(dark(), 0.13, 0.12, 0, 0, 0).rod(dark(), 0.045, 1.7, 0, 0.1, 0).ball(lamp('#ffe0a3', 2.4), 0.19, 0, 1.95, 0);
  return k.build();
}
