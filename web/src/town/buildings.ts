import { CylinderGeometry, ExtrudeGeometry, type Group, type Material, Mesh, PlaneGeometry, Shape, TorusGeometry } from 'three';
import type { Category } from '../api';
import type { Pile } from '../stage';
import { Kit, drawn, lamp, paint } from './kit';

// Every building stands on its own origin and faces +z. The coins lie beside it, on the side of the centre line.
// Shapes and things only, no people and no words: this is a map of accounts.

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

// ---- The shops ----
// What a shop sells decides its building, and one large thing on its roof says it from far away. How much it sells decides the size.

/** Stall, shop, or shop with another floor. */
export type Size = 0 | 1 | 2;
interface Look { wall: string; cloth: string }
/** The things on the roofs are turned towards the visitor, who looks down from the right. */
const facing: [number, number, number] = [-0.42, 0.5, 0];
const gold = () => paint('#ffbf47', 0.3, 0.6), white = () => paint('#fffaf0', 0.5);

/** Wall and cloth of a shop. They come from its name, so that a shop keeps them and its neighbour in the same trade has others. */
const looks: Record<Category, [wall: string, cloth: string][]> = {
  fruit: [['#fff3d6', '#f0663f'], ['#fff3d6', '#3fa06f'], ['#fff3d6', '#c2447a'], ['#fff3d6', '#2f8f9d'], ['#fff3d6', '#7d5bb5']],
  noodles: [['#7a3a2c', '#d6432f'], ['#4a3b34', '#1f7a6d'], ['#6b2f3f', '#b32d55'], ['#5a4632', '#dd6a24'], ['#3d4350', '#5a4fa0']],
  restaurant: [['#f4e4cf', '#8f2f3b'], ['#e7ecdf', '#2f6b50'], ['#f2dfd6', '#b9532f'], ['#e6e2ee', '#4f4585'], ['#efe6d6', '#1f5f6e']],
  cafe: [['#8a5b42', '#f6ead2'], ['#e9dccb', '#6d4632'], ['#46685f', '#f6ead2'], ['#c98f77', '#fff6ea'], ['#54506e', '#f3dfcf']],
  bakery: [['#e9b48c', '#b5562f'], ['#f3d9bf', '#d9774b'], ['#d9938a', '#fff1dd'], ['#efe2cc', '#8a5a3c'], ['#c9a58c', '#7b3f34']],
  grocery: [['#eef0e4', '#2f9a5f'], ['#dcebe6', '#e5533d'], ['#f0e6da', '#2f7fa8'], ['#e6e9d2', '#7a9a2c'], ['#efe3ea', '#a8447f']],
  books: [['#3f7f78', '#2b5c57'], ['#8b4a4f', '#5f2c33'], ['#4c5f8f', '#2f3d66'], ['#7a6a4f', '#4d4231'], ['#6b4f86', '#46315d']],
  clothes: [['#f1d9e0', '#d9577f'], ['#d8e6ea', '#2f7f93'], ['#ece2d3', '#a5613a'], ['#dfe3f3', '#5a63b8'], ['#e3ecdc', '#558a4a']],
  flowers: [['#e4f3ea', '#ff7d9a'], ['#f1ecf8', '#a86bd1'], ['#fdeee2', '#ff8a5c'], ['#e8f1f4', '#e8557a'], ['#f3f1dc', '#d95fb0']],
  pharmacy: [['#f7faf8', '#1fa36b'], ['#eef4f8', '#1b9a7d'], ['#f8f4ec', '#2c9c4e'], ['#eaf5f1', '#168a63'], ['#f3f3f7', '#34a878']],
  beauty: [['#f5cfd6', '#b83a5e'], ['#e3d3ee', '#7c4aa3'], ['#f8dccb', '#d0523f'], ['#2f3340', '#e08aa3'], ['#d6e4e4', '#a63d6c']],
  repair: [['#7d8894', '#e0562f'], ['#a34b3b', '#3a424c'], ['#4f7286', '#f07f2e'], ['#6b7a5c', '#d9482f'], ['#8d7b6a', '#2f6f8f']],
  other: [['#8aa5a0', '#d2604f'], ['#b79ac0', '#5a7fa8'], ['#c98d7d', '#3f8f7f'], ['#9aa77a', '#a8557a'], ['#8e9ab8', '#cf7a45']],
};
const hash = (name: string) => [...name].reduce((n, c) => Math.imul(n ^ c.codePointAt(0)!, 16777619) >>> 0, 2166136261);
/** Which of the looks a shop has. `taken` are those of the shops in the same trade before it. */
export function dress(p: Pile, taken: number[]) {
  const n = looks[p.category ?? 'other'].length;
  let i = (hash(p.name) >>> 7) % n;
  for (let tries = 0; tries < n && taken.includes(i); tries++) i = (i + 1) % n;
  return i;
}

/** A shape cut out of a board. */
function cut(k: Kit, m: Material, points: (g: Shape) => void, thick: number, bevel = 0.05) {
  const g = new Shape(); points(g);
  k.add(new ExtrudeGeometry(g, { depth: thick, bevelEnabled: true, bevelSize: bevel, bevelThickness: bevel, bevelSegments: 2, curveSegments: 10 }), m, 0, 0, -thick / 2);
}
function crate(k: Kit, x: number, y: number, z: number, w: number, colors: string[], r = 0.13, tilt = 0.16) {
  const n = Math.max(2, Math.round(w / (r * 1.7)));
  k.box(paint('#c78b5c'), w, 0.24, 0.72, x, y, z, [tilt, 0, 0], 0.03);
  for (let i = 0; i < n * 3; i++) { const row = Math.floor(i / n); k.puff(paint(colors[(i * 7 + row) % colors.length]!, 0.5), r, x + (i % n - (n - 1) / 2) * r * 1.75, y + 0.29 - (row - 1) * tilt * 0.22, z + (row - 1) * 0.22, [1.1, 0.95, 1], [0, i, 0.2]); }
}
/** A house with a shop window and a door. The smallest is a kiosk with a counter, the largest has a floor above. */
function house(k: Kit, size: Size, { wall, cloth }: Look, trim = '#f6ead2', door = cloth) {
  const w = [2.15, 2.8, 3.4][size]!, d = [1.25, 1.75, 2.0][size]!, h = [1.55, 2.2, 2.2][size]!, z = 0.5 - d / 2, t = paint(trim), m = paint(wall);
  k.box(paint('#d9cdb8'), w + 0.24, 0.12, d + 0.24, 0, 0, z).box(m, w, h, d, 0, 0.1, z, undefined, 0.07);
  let top = h + 0.1;
  const pane = size ? { x: -w * 0.16, y: 0.62, w: w * 0.56, h: 1.12 } : { x: 0, y: 0.78, w: w * 0.78, h: 0.62 };
  k.box(t, pane.w + 0.16, pane.h + 0.16, 0.08, pane.x, pane.y - 0.08, 0.5).box(warm(), pane.w, pane.h, 0.06, pane.x, pane.y, 0.53, undefined, 0.02);
  if (size) k.box(t, 0.72, 1.6, 0.08, w * 0.33, 0.1, 0.5).box(paint(door), 0.58, 1.48, 0.06, w * 0.33, 0.12, 0.55).ball(gold(), 0.045, w * 0.33 - 0.2, 0.85, 0.6);
  else k.box(t, w * 0.9, 0.1, 0.42, 0, 0.68, 0.66, undefined, 0.03).box(paint(cloth), w * 0.82, 0.56, 0.1, 0, 0.1, 0.56);
  const aside = (y: number) => k.box(t, 0.08, 0.86, 0.72, w / 2, y, z).box(warm(), 0.06, 0.7, 0.56, w / 2 + 0.03, y + 0.08, z, undefined, 0.02);
  if (size) aside(0.85);
  if (size === 2) {
    aside(top + 0.34);
    k.box(t, w + 0.14, 0.14, d + 0.14, 0, top, z);
    k.box(m, w - 0.12, 1.32, d - 0.12, 0, top + 0.14, z, undefined, 0.07);
    for (const x of [-1, 0, 1]) k.box(t, 0.62, 0.86, 0.08, x * 1.02, top + 0.34, 0.44).box(warm(), 0.48, 0.72, 0.06, x * 1.02, top + 0.41, 0.47, undefined, 0.02).box(t, 0.7, 0.08, 0.2, x * 1.02, top + 0.28, 0.5, undefined, 0.02);
    top += 1.46;
  }
  k.box(paint(cloth), w + 0.2, 0.16, d + 0.2, 0, top, z);
  return { w, d, z, top: top + 0.16, pane, scale: [0.82, 1, 1.1][size]!, awning: () => awning(k, cloth === '#f6ead2' || cloth.startsWith('#ff') ? wall : cloth, '#fff6e0', w + 0.15, size ? 1.95 : 1.52, 0.5 + (size ? 0.4 : 0.32), size ? 0.85 : 0.68, 0.42) };
}
function flowerpot(k: Kit, x: number, z: number, s = 1, pot = '#b5653f') { k.rod(paint(pot), 0.13 * s, 0.24 * s, x, 0, z, 0.18 * s).puff(paint('#3fa06f', 0.85), 0.25 * s, x, 0.42 * s, z); }

const shops: Record<Category, (k: Kit, size: Size, look: Look) => void> = {
  fruit(k, size, { wall, cloth }) {
    const w = [1.95, 2.9, 3.5][size]!, n = [2, 3, 4][size]!, high = [2.15, 2.45, 3.1][size]!, m = wood(), sorts = [['#ffb52e', '#ff9130'], ['#ff6b4a', '#e8452f'], ['#8fc93f', '#6fae35'], ['#ffd34d', '#ffb52e']];
    k.box(m, w, 0.8, 1.15, 0, 0.1, 0).box(paint('#a8714b'), w + 0.2, 0.1, 1.35, 0, 0.88, 0);
    for (const x of [-w / 2 + 0.05, w / 2 - 0.05]) k.rod(m, 0.06, high + 0.25, x, 0, -0.55).rod(m, 0.06, high - 0.2, x, 0, 0.6);
    k.box(paint(wall), w - 0.1, high - 1, 0.08, 0, 0.95, -0.58);
    awning(k, cloth, '#fff6e0', w + 0.5, high, 0.1, 1.75, 0.26);
    for (let i = 0; i < n; i++) crate(k, (i - (n - 1) / 2) * (w / n), 0.97, 0.16, w / n - 0.08, sorts[i]!);
    if (size === 2) {
      // More of everything: a second row above the first, and boxes that just came in.
      for (let i = 0; i < 4; i++) crate(k, (i - 1.5) * (w / 4), 1.52, -0.36, w / 4 - 0.08, sorts[(i + 2) % 4]!, 0.12);
      for (const [x, y, z, i] of [[-1.35, 0, 1.15, 0], [-0.55, 0, 1.2, 2], [1.3, 0, 1.1, 1], [1.3, 0.3, 1.1, 3]] as const) crate(k, x, y, z, 0.7, sorts[i]!, 0.12, 0);
      awning(k, cloth, '#fff6e0', 2.3, high + 0.55, -0.25, 1.1, 0.26);
    }
    for (const x of [-0.6, 0.6]) hang(k, x, high - 0.42, 0.38, 0.13);
    // One mango the size of a person says what is sold here.
    const s = [0.88, 1, 1.12][size]!;
    k.group(0, high + (size === 2 ? 1.35 : 0.85), -0.2, s, [0, 0, 0], () => k.ball(paint('#ffb01f', 0.5), 0.66, 0, 0.1, 0, [1.28, 0.9, 0.86], [0, 0.35, 0.3]).ball(paint('#ff8a3c', 0.5), 0.5, 0.26, 0.24, 0.12, [1.1, 0.82, 0.86], [0, 0.35, 0.3]).ball(paint('#3f8f4d'), 0.26, 0.74, 0.6, -0.05, [1.5, 0.22, 0.7], [0, 0.3, 0.5]).rod(m, 0.045, 0.26, 0.6, 0.46, 0).rod(m, 0.05, 0.6, 0, -0.85, 0));
  },

  noodles(k, size, { wall, cloth }) {
    const red = paint(cloth, 0.65), m = wood(), w = [2.1, 2.9, 3.3][size]!, floors = size === 2 ? 2 : 1, bowl = white();
    k.box(paint(wall), w, size ? 2 : 1.65, 1.5, 0, 0.1, -0.5).box(warm(), w * 0.8, size ? 1.0 : 0.7, 0.06, 0, 0.92, 0.24, undefined, 0.03);
    k.box(m, w + 0.2, 0.14, 0.75, 0, 0.88, 0.55).box(red, w, 0.76, 0.12, 0, 0.1, 0.5);
    const stools = [-1, 0, 1].slice(size ? 0 : 1);
    for (const [i, x] of stools.entries()) k.rod(dark(), 0.05, 0.5, x * w / 3 - (size ? 0 : w / 6), 0.05, 1.25).rod(paint(['#ffbf47', '#fff6e0', '#ffbf47'][i]!), 0.21, 0.1, x * w / 3 - (size ? 0 : w / 6), 0.54, 1.25);
    let y = size ? 2.05 : 1.7;
    /** A roof whose corners are lifted a little. */
    const roof = (at: number, s: number) => {
      k.box(red, (w + 0.75) * s, 0.16, 2.3 * s, 0, at, -0.25, undefined, 0.08).box(paint(cloth, 0.5), (w + 0.25) * s, 0.24, 1.8 * s, 0, at + 0.14, -0.25, undefined, 0.1).box(gold(), (w + 0.3) * s, 0.05, 1.86 * s, 0, at + 0.13, -0.25, undefined, 0.02);
      for (const x of [-1, 1]) k.box(red, 0.5, 0.13, 2.3 * s, x * (w / 2 + 0.41) * s, at + 0.06, -0.25, [0, 0, x * 0.5], 0.06);
    };
    roof(y, 1);
    if (floors === 2) {
      k.box(paint(wall), w * 0.82, 1.25, 1.3, 0, y + 0.3, -0.4);
      for (const x of [-0.8, 0, 0.8]) k.box(warm(), 0.56, 0.72, 0.06, x, y + 0.6, 0.25, undefined, 0.03).box(m, 0.05, 0.72, 0.08, x, y + 0.6, 0.26, undefined, 0.02);
      y += 1.5;
      roof(y, 0.86);
      for (const x of [-1.25, 1.25]) hang(k, x, y - 0.24, 0.62, 0.17);
    }
    if (size) roof(y + 0.48, size === 2 ? 0.56 : 0.66);
    // The bowl on the roof, with its noodles and chopsticks.
    k.group(0, y + (size ? 0.86 : 0.36), -0.25, [0.88, 1, 1.12][size]!, [0, 0, 0], () => {
      k.rod(bowl, 0.36, 0.52, 0, 0, 0, 0.8).add(new TorusGeometry(0.78, 0.055, 8, 32), paint('#3b7fb8', 0.4), 0, 0.52, 0, [Math.PI / 2, 0, 0]).rod(paint('#e8a04a', 0.5), 0.75, 0.02, 0, 0.51, 0);
      for (let i = 0; i < 4; i++) k.add(new TorusGeometry(0.18 + i * 0.11, 0.06, 6, 24), paint('#ffe3a0', 0.7), (i % 2) * 0.06, 0.53 + (3 - i) * 0.035, 0, [Math.PI / 2, 0, 0]);
      k.ball(paint('#4fa35b'), 0.16, -0.4, 0.56, 0.24, [1.2, 0.5, 1]).ball(paint('#fff6e0'), 0.17, -0.36, 0.56, -0.26, [1, 0.6, 1]).ball(paint('#ffb01f'), 0.09, -0.36, 0.66, -0.26, [1, 0.5, 1]);
      for (const x of [0.12, 0.32]) k.add(new CylinderGeometry(0.05, 0.035, 1.6, 8), m, x + 0.18, 1.05, 0.05, [0.12, 0, -0.32]);
    });
    for (const x of size ? [-w / 2 - 0.12, -0.55, 0.55, w / 2 + 0.12] : [-w / 2, w / 2]) hang(k, x, size ? 1.74 : 1.42, 0.78, size ? 0.2 : 0.17);
  },

  restaurant(k, size, look) {
    const h = house(k, size, look), linen = paint('#fffdf6', 0.85), steel = paint('#cfd6dc', 0.3, 0.6);
    h.awning();
    k.box(paint('#b5653f'), 0.36, 0.9, 0.36, -h.w / 2 + 0.35, h.top - 0.05, h.z - h.d / 2 + 0.4).box(paint('#8d4a2e'), 0.46, 0.1, 0.46, -h.w / 2 + 0.35, h.top + 0.85, h.z - h.d / 2 + 0.4);
    // Tables with white cloth, as many as there is custom for.
    for (const [x, z] of ([[-0.95, 1.5], [0.75, 1.55], [2.35, 1.0]] as const).slice(0, size + 1)) {
      k.rod(dark(), 0.05, 0.5, x, 0, z).rod(linen, 0.45, 0.2, x, 0.42, z, 0.4).rod(linen, 0.41, 0.04, x, 0.6, z).rod(paint('#dfe6ea', 0.4), 0.14, 0.03, x - 0.12, 0.64, z + 0.08).rod(paint('#8fbfd6', 0.3), 0.05, 0.16, x + 0.14, 0.64, z - 0.08).ball(paint(look.cloth), 0.08, x + 0.14, 0.86, z - 0.08);
      for (const s of [-1, 1]) k.box(wood(), 0.26, 0.07, 0.26, x + s * 0.56, 0.32, z + 0.05).box(wood(), 0.05, 0.42, 0.26, x + s * 0.68, 0.32, z + 0.05).rod(wood(), 0.03, 0.32, x + s * 0.56, 0, z + 0.05);
    }
    // A plate between fork and knife.
    k.group(0.05, h.top + 0.86, h.z, h.scale, facing, () => {
      const lie: [number, number, number] = [Math.PI / 2, 0, 0];
      k.add(new CylinderGeometry(0.72, 0.58, 0.12, 32), linen, 0, 0, 0, lie).add(new TorusGeometry(0.47, 0.03, 6, 32), paint(look.cloth), 0, 0, 0.07).add(new CylinderGeometry(0.42, 0.42, 0.03, 28), paint('#efe9dc'), 0, 0, 0.055, lie);
      k.box(steel, 0.13, 0.85, 0.09, -1.02, -0.72, 0).box(steel, 0.42, 0.14, 0.09, -1.02, 0.1, 0);
      for (const x of [-0.15, 0, 0.15]) k.box(steel, 0.09, 0.5, 0.08, -1.02 + x, 0.2, 0);
      k.box(paint('#3a2c28'), 0.15, 0.62, 0.11, 1.02, -0.72, 0).box(steel, 0.25, 0.86, 0.08, 1.04, -0.12, 0, undefined, 0.04);
    });
    k.rod(dark(), 0.05, 0.4, 0, h.top - 0.05, h.z);
  },

  cafe(k, size, look) {
    const h = house(k, size, look), cup = white(), band = paint(look.cloth === '#6d4632' ? look.cloth : look.wall);
    h.awning();
    for (const [x, z] of ([[-0.6, 1.5], [1.1, 1.55]] as const).slice(0, size)) {
      k.rod(dark(), 0.035, 1.55, x, 0, z).rod(white(), 0.36, 0.05, x, 0.6, z).rod(dark(), 0.2, 0.04, x, 0, z).add(new CylinderGeometry(0.04, 0.78, 0.36, 8), band, x, 1.62, z).add(new CylinderGeometry(0.4, 0.785, 0.02, 8), paint('#fff6e0'), x, 1.44, z);
      for (const s of [-1, 1]) k.rod(paint('#8a5a3c'), 0.15, 0.34, x + s * 0.52, 0, z + 0.1);
    }
    flowerpot(k, h.w / 2 + 0.08, 0.72); if (size) flowerpot(k, -h.w / 2 - 0.05, 0.72);
    // The cup, full and hot.
    k.group(-0.05, h.top, h.z, h.scale, [0, 0.35, 0], () => {
      k.rod(cup, 0.62, 0.07, 0, 0.02, 0, 1.0).rod(cup, 0.44, 0.92, 0, 0.09, 0, 0.72).rod(band, 0.555, 0.3, 0, 0.36, 0, 0.65).rod(paint('#5b321c', 0.4), 0.665, 0.02, 0, 1.0, 0).add(new TorusGeometry(0.7, 0.045, 8, 32), cup, 0, 1.0, 0, [Math.PI / 2, 0, 0]);
      k.add(new TorusGeometry(0.27, 0.085, 8, 20, Math.PI * 1.25), cup, 0.72, 0.6, 0, [0, 0, -Math.PI * 0.62]);
      for (const [x, y, s] of [[-0.18, 1.2, 0.9], [0.24, 1.3, 1.05]] as const) for (let i = 0; i < 3; i++) k.add(new TorusGeometry(0.15 * s, 0.05 * (1 - i * 0.2), 6, 12, Math.PI), cup, x, y + (0.15 + i * 0.3) * s, 0, [0, 0, i % 2 ? Math.PI / 2 : -Math.PI / 2]);
    });
  },

  bakery(k, size, look) {
    const h = house(k, size, look, '#fff1dd'), crust = paint('#b9682f'), loaf = paint('#d98c45');
    h.awning();
    // The oven: brick, with its fire and its chimney.
    const ox = -h.w / 2 - 0.12;
    k.rod(paint('#a5523a'), 0.55, 0.62, ox, 0, h.z - 0.1).ball(paint('#b8634a'), 0.56, ox, 0.62, h.z - 0.1, [1, 0.8, 1]).rod(paint('#8d4a2e'), 0.15, h.top + 0.5, ox, 0.6, h.z - 0.3).rod(paint('#6d3a26'), 0.2, 0.1, ox, h.top + 1.05, h.z - 0.3).box(lamp('#ff8a3c', 2.2), 0.4, 0.3, 0.08, ox, 0.34, h.z + 0.42, undefined, 0.06);
    const { pane } = h;
    for (let r = 0; r < (size ? 2 : 1); r++) { k.box(wood(), pane.w, 0.05, 0.2, pane.x, pane.y + 0.02 + r * 0.55, 0.6, undefined, 0.02); for (let i = 0, n = Math.round(pane.w / 0.38); i < n; i++) k.ball(i % 2 ? crust : loaf, 0.17, pane.x + (i - (n - 1) / 2) * 0.37, pane.y + 0.18 + r * 0.55, 0.64, [1, 0.75, 0.6]); }
    if (size === 2) for (const x of [-0.75, 0.2]) { k.rod(paint('#c9995f'), 0.24, 0.5, x, 0, 1.15, 0.3); for (let i = 0; i < 5; i++) k.add(new CylinderGeometry(0.06, 0.06, 0.85, 8), i % 2 ? crust : loaf, x + Math.cos(i * 1.26) * 0.12, 0.72, 1.15 + Math.sin(i * 1.26) * 0.12, [Math.sin(i * 1.26) * 0.2, 0, -Math.cos(i * 1.26) * 0.2]); }
    // A slice of the loaf.
    const slice = (g: Shape) => { g.moveTo(-0.62, -0.75); g.lineTo(0.62, -0.75); g.quadraticCurveTo(0.72, -0.75, 0.72, -0.62); g.lineTo(0.72, 0.12); g.bezierCurveTo(1.12, 0.3, 0.98, 0.86, 0.5, 0.84); g.quadraticCurveTo(0, 0.98, -0.5, 0.84); g.bezierCurveTo(-0.98, 0.86, -1.12, 0.3, -0.72, 0.12); g.lineTo(-0.72, -0.62); g.quadraticCurveTo(-0.72, -0.75, -0.62, -0.75); };
    k.group(0, h.top + 0.72, h.z, h.scale, facing, () => cut(k, crust, slice, 0.36));
    k.group(0, h.top + 0.72, h.z, h.scale, facing, () => k.group(0, 0, 0.2, 0.86, [0, 0, 0], () => cut(k, paint('#ffe9c2', 0.85), slice, 0.1, 0.03)));
  },

  grocery(k, size, look) {
    const h = house(k, size, look), wicker = paint('#c78b5c'), wickerDark = paint('#a66d42');
    h.awning();
    const stock = [['#5fae4a', '#7cc35a'], ['#ff8a3c', '#ffa64d'], ['#e8452f', '#ff6b4a'], ['#f3ead8', '#e6d3a8']];
    for (let i = 0; i < size + 1; i++) crate(k, -h.w / 2 + 0.45 + i * 0.86, size ? 0.42 : 0.02, 1.2, 0.78, stock[i]!, 0.12, 0.3);
    if (size) k.box(wood(), size * 0.86 + 0.8, 0.34, 0.5, -h.w / 2 + 0.45 + size * 0.43, 0.02, 1.15);
    if (size === 2) { k.box(paint('#eef5f8', 0.4), 0.9, 0.7, 0.55, h.w / 2 - 0.35, 0, 1.2).box(paint('#8cc4dd', 0.3), 0.78, 0.05, 0.43, h.w / 2 - 0.35, 0.7, 1.2); }
    // The week's shopping in one basket.
    k.group(0, h.top, h.z, h.scale, [0, 0.4, 0], () => {
      k.add(new CylinderGeometry(0.92, 0.7, 0.62, 28), wicker, 0, 0.33, 0, [0, 0, 0], [1.1, 1, 0.78]);
      for (const y of [0.14, 0.36]) k.add(new TorusGeometry(0.76 + y * 0.32, 0.035, 6, 30), wickerDark, 0, y, 0, [Math.PI / 2, 0, 0], [1.1, 0.78, 1]);
      k.add(new TorusGeometry(0.92, 0.06, 8, 32), wickerDark, 0, 0.64, 0, [Math.PI / 2, 0, 0], [1.1, 0.78, 1]).add(new TorusGeometry(0.95, 0.06, 8, 28, Math.PI), wickerDark, 0, 0.62, 0.05, [0, 0, 0], [1, 1.15, 1]);
      k.box(paint('#fffdf6'), 0.42, 0.75, 0.36, -0.42, 0.55, -0.12, [0, 0.3, 0.08]).box(paint(look.cloth), 0.43, 0.22, 0.37, -0.42, 0.78, -0.12, [0, 0.3, 0.08]);
      for (const [x, z, t] of [[0.3, -0.2, -0.3], [0.45, -0.05, -0.42]] as const) k.add(new CylinderGeometry(0.09, 0.09, 1.2, 10), paint('#d98c45'), x, 0.95, z, [0, 0, t]);
      k.puff(paint('#5fae4a', 0.85), 0.33, 0.02, 0.78, 0.2).puff(paint('#8fd06a', 0.85), 0.22, 0.05, 0.95, 0.28);
      k.ball(paint('#e8452f', 0.5), 0.21, 0.5, 0.74, 0.28).ball(paint('#ff8a3c', 0.5), 0.2, -0.34, 0.74, 0.36);
    });
  },

  books(k, size, look) {
    const h = house(k, size, look, '#f6ead2', '#e8674f'), spines = ['#e8674f', '#ffbf47', '#62bdfb', '#f6ead2', '#9c7bd1', '#4fa37a'], { pane } = h, page = paint('#fffaf0', 0.9);
    h.awning();
    const shelf = (x0: number, w: number, y: number, z: number, from = 0) => {
      k.box(wood(), w, 0.05, 0.18, x0 + w / 2, y, z, undefined, 0.02);
      for (let i = from, x = x0 + 0.03; x < x0 + w - 0.12; i++) { const b = 0.09 + ((i * 7) % 4) * 0.018, t = 0.3 + ((i * 5) % 4) * 0.04; k.box(paint(spines[i % 6]!), b, t, 0.13, x + b / 2, y + 0.05, z, undefined, 0.012); x += b + 0.02; }
    };
    for (let r = 0; r < (size ? 2 : 1); r++) shelf(pane.x - pane.w / 2, pane.w, pane.y + 0.02 + r * 0.55, 0.62, r * 2);
    // Boxes of old books by the door.
    if (size === 2) for (const x of [-1.25, -0.2]) { k.box(wood(), 0.9, 0.42, 0.42, x, 0, 1.2); shelf(x - 0.42, 0.84, 0.4, 1.2, x < -1 ? 3 : 0); }
    if (size) k.box(wood(), 0.8, 0.08, 0.32, h.w / 2 + 0.05, 0.38, 1.05).box(wood(), 0.07, 0.38, 0.28, h.w / 2 - 0.25, 0, 1.05).box(wood(), 0.07, 0.38, 0.28, h.w / 2 + 0.35, 0, 1.05);
    if (size === 2) for (const [i, c] of ['#62bdfb', '#ffbf47', '#9c7bd1'].entries()) k.box(paint(c), 1.5 - i * 0.12, 0.17, 1.05, 0, h.top + i * 0.17, h.z, [0, i * 0.16 - 0.1, 0], 0.03);
    // An open book for a roof sign.
    k.group(0, h.top + (size === 2 ? 0.68 : 0.3), h.z + 0.05, h.scale, [0.42, 0.3, 0], () => {
      for (const s of [-1, 1]) {
        k.box(page, 1.0, 0.16, 1.32, s * 0.5, 0.16, 0, [0, 0, s * 0.26], 0.04).box(paint('#e8674f'), 1.08, 0.07, 1.44, s * 0.53, 0.07, 0, [0, 0, s * 0.26], 0.02);
        for (let i = 0; i < 4; i++) k.box(paint('#b9ad98'), 0.66, 0.02, 0.07, s * 0.52, 0.325, -0.4 + i * 0.26, [0, 0, s * 0.26], 0.005);
      }
      k.box(paint(look.cloth), 0.12, 0.04, 1.6, 0.22, 0.25, 0.16, [0, 0, 0.26], 0.01);
    });
  },

  clothes(k, size, look) {
    const h = house(k, size, look, '#fffdf6'), shades = [look.cloth, '#ffbf47', '#3f7f78', '#f2ede2', '#e8674f', '#5a63b8'];
    h.awning();
    const shirt = (g: Shape) => { g.moveTo(-0.5, -0.85); g.lineTo(0.5, -0.85); g.lineTo(0.5, 0.18); g.lineTo(0.78, -0.02); g.lineTo(1.08, 0.38); g.quadraticCurveTo(0.75, 0.78, 0.36, 0.84); g.quadraticCurveTo(0, 0.5, -0.36, 0.84); g.quadraticCurveTo(-0.75, 0.78, -1.08, 0.38); g.lineTo(-0.78, -0.02); g.lineTo(-0.5, 0.18); g.lineTo(-0.5, -0.85); };
    /** A rail with shirts on it. */
    const rail = (x: number, z: number, n: number) => {
      const w = n * 0.24 + 0.2;
      for (const s of [-1, 1]) k.rod(dark(), 0.03, 1.12, x + s * w / 2, 0, z).box(dark(), 0.05, 0.05, 0.4, x + s * w / 2, 0, z);
      k.box(dark(), w, 0.05, 0.05, x, 1.1, z);
      for (let i = 0; i < n; i++) k.box(paint(shades[i % 6]!, 0.85), 0.13, 0.62, 0.42, x + (i - (n - 1) / 2) * 0.24, 0.42, z, undefined, 0.05).box(paint(shades[i % 6]!, 0.85), 0.12, 0.16, 0.56, x + (i - (n - 1) / 2) * 0.24, 0.88, z, undefined, 0.05);
    };
    if (size) rail(-0.75, 1.4, size === 2 ? 6 : 5); else rail(0, 1.35, 4);
    if (size === 2) rail(1.25, 1.45, 4);
    // In the window, two more.
    if (size) for (const s of [-1, 1]) k.group(h.pane.x + s * h.pane.w * 0.24, h.pane.y + 0.58, 0.62, 0.36, [0, 0, 0], () => cut(k, paint(shades[s + 2]!, 0.85), shirt, 0.12));
    k.group(0, h.top + 0.98, h.z, h.scale, facing, () => {
      cut(k, paint(look.cloth, 0.85), shirt, 0.26, 0.06);
      k.box(paint('#fffdf6', 0.85), 1.02, 0.2, 0.42, 0, -0.42, 0, undefined, 0.03);
      k.add(new TorusGeometry(0.15, 0.035, 6, 16, Math.PI * 1.3), paint('#cfd6dc', 0.3, 0.6), 0, 1.0, 0, [0, 0, -0.9]).box(wood(), 0.62, 0.09, 0.1, 0, 0.72, 0);
    });
    k.rod(dark(), 0.05, 0.5, 0, h.top - 0.05, h.z);
  },

  flowers(k, size, { wall, cloth }) {
    // A glasshouse, with everything that does not fit inside standing in front.
    const w = [1.9, 2.7, 3.3][size]!, d = [1.2, 1.7, 1.9][size]!, h = [1.25, 1.6, 2.5][size]!, z = 0.4 - d / 2, frame = paint('#ffffff', 0.6), glass = lamp('#c9efe2', 0.85), kinds = [cloth, '#ffd34d', '#fff6ea', '#a86bd1', '#ff8a5c', '#ff5f7f'];
    k.box(paint(wall), w, 0.5, d, 0, 0.05, z).box(glass, w - 0.08, h - 0.5, d - 0.08, 0, 0.55, z, undefined, 0.03);
    for (let i = 0; i <= 3; i++) for (const s of [-1, 1]) k.box(frame, 0.09, h - 0.45, 0.09, (i / 3 - 0.5) * (w - 0.06), 0.52, z + s * (d / 2 - 0.03), undefined, 0.02);
    if (size === 2) k.box(frame, w + 0.04, 0.09, d + 0.04, 0, 1.45, z, undefined, 0.02);
    k.box(frame, w + 0.12, 0.12, d + 0.12, 0, h + 0.02, z);
    const r = w * 0.58;
    k.add(new CylinderGeometry(r, r, d, 3), glass, 0, h + 0.13 + r * 0.21, z, [Math.PI / 2, Math.PI, 0], [1, 1, 0.42]);
    for (const e of [-1, 0, 1]) k.add(new CylinderGeometry(r + 0.05, r + 0.05, 0.09, 3), frame, 0, h + 0.13 + r * 0.21, z + e * (d / 2 - 0.02), [Math.PI / 2, Math.PI, 0], [1, 1, 0.42]);
    k.box(paint(cloth), 0.58, 1.12, 0.08, size ? w * 0.3 : 0.45, 0.05, 0.42);
    const bucket = (x: number, bz: number, i: number, s = 1) => {
      k.rod(paint('#9fb4bd', 0.4), 0.15 * s, 0.32 * s, x, 0, bz, 0.2 * s).puff(paint('#3f8f5d', 0.85), 0.22 * s, x, 0.42 * s, bz);
      for (let n = 0; n < 6; n++) k.puff(paint(kinds[i % 6]!, 0.7), 0.105 * s, x + Math.cos(n * 1.05 + i) * 0.17 * s * (n ? 1 : 0), (0.6 + (n ? 0 : 0.08)) * s, bz + Math.sin(n * 1.05 + i) * 0.17 * s * (n ? 1 : 0));
    };
    const n = [3, 4, 5][size]!;
    for (let i = 0; i < n; i++) bucket((i - (n - 1) / 2) * (w / n + 0.05), 0.95 + (i % 2) * 0.1, i, 1.12);
    if (size === 2) for (let i = 0; i < 4; i++) bucket((i - 1.5) * 0.78 - 0.1, 1.55, i + 2, 1.1);
    // One blossom, wide open.
    k.group(0.05, h + r * 0.55 + 0.72, z + 0.1, [0.86, 1, 1.14][size]!, facing, () => {
      for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4; k.ball(paint(cloth, 0.6), 0.36, Math.cos(a) * 0.58, Math.sin(a) * 0.58, i % 2 ? 0.02 : -0.05, [1.25, 0.72, 0.34], [0, 0, a]); }
      k.ball(paint('#ffd34d', 0.6), 0.33, 0, 0, 0.08, [1, 1, 0.6]);
      for (const s of [-1, 1]) k.ball(paint('#3f8f5d'), 0.34, s * 0.5, -0.92, -0.1, [1.3, 0.4, 0.4], [0, 0, s * 0.6]);
    });
    k.rod(paint('#3f8f5d'), 0.06, 0.7, 0.03, h + r * 0.35, z);
  },

  pharmacy(k, size, look) {
    const h = house(k, size, look, '#ffffff'), green = lamp(look.cloth, 1.5), { pane } = h, jars = ['#7fc7e8', '#ffffff', '#f2a65a', '#8fd6b0'];
    k.box(paint(look.cloth), h.w + 0.12, 0.3, 0.42, 0, size ? 1.88 : 1.46, 0.6);
    for (let r = 0; r < (size ? 2 : 1); r++) { k.box(paint('#ffffff'), pane.w, 0.05, 0.18, pane.x, pane.y + 0.02 + r * 0.55, 0.6, undefined, 0.02); for (let i = 0, n = Math.floor(pane.w / 0.25); i < n; i++) k.rod(paint(jars[(i + r) % 4]!, 0.4), 0.085, 0.24, pane.x + (i - (n - 1) / 2) * 0.25, pane.y + 0.07 + r * 0.55, 0.62).rod(paint(look.cloth), 0.06, 0.06, pane.x + (i - (n - 1) / 2) * 0.25, pane.y + 0.31 + r * 0.55, 0.62); }
    if (size) for (const x of size === 2 ? [-h.w / 2, -h.w * 0.08] : [-h.w / 2]) flowerpot(k, x, 0.95, 1.2, '#ffffff');
    // The cross that is lit wherever there is one.
    k.group(0, h.top + 0.92, h.z, h.scale, facing, () => k.box(paint('#ffffff', 0.6), 1.86, 0.72, 0.26, 0, -0.36, -0.06, undefined, 0.1).box(paint('#ffffff', 0.6), 0.72, 1.86, 0.26, 0, -0.93, -0.06, undefined, 0.1).box(green, 1.62, 0.5, 0.36, 0, -0.25, 0, undefined, 0.06).box(green, 0.5, 1.62, 0.36, 0, -0.81, 0, undefined, 0.06));
    k.rod(paint('#ffffff'), 0.08, 0.4, 0, h.top - 0.05, h.z);
  },

  beauty(k, size, look) {
    const h = house(k, size, look, '#fff3f0'), { pane } = h;
    h.awning();
    // Round mirrors with lamps around them.
    for (const x of size ? [-0.36, 0.36] : [0]) {
      const cx = pane.x + x, cy = pane.y + pane.h / 2;
      k.add(new CylinderGeometry(0.26, 0.26, 0.05, 24), paint('#e6f2f7', 0.2), cx, cy, 0.58, [Math.PI / 2, 0, 0]).add(new TorusGeometry(0.28, 0.035, 6, 24), gold(), cx, cy, 0.6);
      for (let i = 0; i < 6; i++) k.puff(lamp('#fff0c9', 2.2), 0.045, cx + Math.cos(i * 1.05) * 0.36, cy + Math.sin(i * 1.05) * 0.36, 0.62);
    }
    // The turning pole.
    const pole = (x: number) => { k.rod(gold(), 0.17, 0.1, x, 0.55, 0.68).rod(gold(), 0.17, 0.1, x, 1.5, 0.68).ball(white(), 0.15, x, 1.68, 0.68).rod(dark(), 0.05, 0.55, x, 0, 0.68); for (let i = 0; i < 6; i++) k.rod(paint(['#ffffff', '#d6433f', '#ffffff', '#3b6fb8'][i % 4]!, 0.5), 0.13, 0.142, x, 0.65 + i * 0.142, 0.68); };
    pole(h.w / 2 + 0.12); if (size === 2) pole(-h.w / 2 - 0.12);
    if (size) flowerpot(k, -h.w * 0.32, 1.25, 1.1, '#fff3f0'); if (size === 2) flowerpot(k, 0.25, 1.25, 1.1, '#fff3f0');
    // A lipstick, as tall as a floor.
    k.group(0, h.top, h.z, h.scale, [0, 0, -0.12], () => {
      k.box(paint('#2a2630', 0.4), 0.92, 0.82, 0.92, 0, 0, 0, undefined, 0.12).box(gold(), 0.76, 0.42, 0.76, 0, 0.8, 0, undefined, 0.08);
      const red = paint(look.cloth === '#e08aa3' ? '#d6335c' : look.cloth, 0.4);
      k.rod(red, 0.31, 0.62, 0, 1.2, 0).add(new CylinderGeometry(0.31, 0.31, 0.1, 24), red, 0, 1.84, 0).ball(red, 0.31, 0, 1.86, 0, [1, 1.35, 1], [0, 0, 0]);
    });
  },

  repair(k, size, look) {
    // A garage: a roller door, tyres, and a roof of corrugated iron.
    const w = [2.1, 2.9, 3.4][size]!, d = [1.4, 1.8, 2.0][size]!, h = [1.6, 2.1, 2.4][size]!, z = 0.5 - d / 2, m = paint(look.wall), trim = paint(look.cloth), iron = paint('#b9c2c9', 0.4), tyre = paint('#2b2d33');
    k.box(m, w, h, d, 0, 0.05, z, undefined, 0.05).box(paint('#39404a'), w * 0.7, h * 0.72, 0.06, -w * 0.06, 0.06, 0.49).box(warm(), w * 0.62, h * 0.32, 0.05, -w * 0.06, 0.1, 0.52, undefined, 0.02);
    for (let i = 0; i < 4; i++) k.box(iron, w * 0.72, 0.12, 0.1, -w * 0.06, h * 0.42 + i * 0.135, 0.52, undefined, 0.03);
    k.box(trim, w + 0.06, 0.24, 0.14, 0, h - 0.16, 0.5);
    let top = h + 0.05;
    if (size === 2) { k.box(m, w * 0.58, 1.25, d * 0.8, -w * 0.18, top, z - 0.1); for (const x of [-1.05, -0.25]) k.box(warm(), 0.5, 0.55, 0.06, x, top + 0.38, z - 0.1 + d * 0.4 + 0.01, undefined, 0.02); k.box(trim, w * 0.58 + 0.14, 0.12, d * 0.8 + 0.14, -w * 0.18, top + 1.22, z - 0.1); }
    for (let i = 0, n = Math.round(w / 0.24); i < n; i++) if (size < 2 || (i + 0.5) / n > 0.64) k.add(new CylinderGeometry(0.11, 0.11, d + 0.3, 8), iron, (i - (n - 1) / 2) * 0.24, top + 0.06, z + 0.02, [Math.PI / 2 + 0.05, 0, 0]);
    const wheel = (x: number, y: number, wz: number, turn: [number, number, number] = [Math.PI / 2, 0, 0]) => k.add(new TorusGeometry(0.27, 0.12, 8, 20), tyre, x, y, wz, turn);
    for (let i = 0; i < size + 2; i++) wheel(w / 2 - 0.15, 0.12 + i * 0.22, 1.0);
    if (size) { wheel(-w / 2 + 0.2, 0.38, 0.75, [-0.25, 0, 0]); k.box(trim, 0.6, 0.5, 0.36, 0.1, 0, 1.15).box(dark(), 0.62, 0.05, 0.38, 0.1, 0.24, 1.15, undefined, 0.01); }
    if (size === 2) for (let i = 0; i < 3; i++) wheel(-w / 2 + 0.35, 0.12 + i * 0.22, 1.35);
    // Spanner and cogwheel.
    top += size === 2 ? 1.34 : 0.16;
    k.group(size === 2 ? -0.45 : 0, top + 0.86, z, [0.84, 1, 1.12][size]!, facing, () => {
      const steel = paint('#dfe5ea', 0.3, 0.6), cog = trim;
      k.add(new CylinderGeometry(0.62, 0.62, 0.22, 28), cog, 0, 0, -0.12, [Math.PI / 2, 0, 0]);
      for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4; k.box(cog, 0.3, 0.3, 0.22, Math.cos(a) * 0.72, Math.sin(a) * 0.72 - 0.15, -0.12, [0, 0, a], 0.04); }
      k.group(0, 0, 0.12, 1, [0, 0, -0.75], () => k.box(steel, 0.27, 1.5, 0.18, 0, -0.75, 0, undefined, 0.05).add(new TorusGeometry(0.27, 0.13, 8, 20, Math.PI * 1.45), steel, 0, 0.98, 0, [0, 0, Math.PI * 0.775], [1, 1, 0.8]).add(new TorusGeometry(0.22, 0.12, 8, 24), steel, 0, -0.95, 0, [0, 0, 0], [1, 1, 0.8]));
    });
    k.rod(dark(), 0.06, 0.4, size === 2 ? -0.45 : 0, top - 0.05, z);
  },

  other(k, size, look) {
    const h = house(k, size, look), bag = paint('#e2b67c', 0.85), { pane } = h;
    h.awning();
    for (let i = 0; i < (size ? 3 : 2); i++) k.box(paint(['#e8674f', '#f6ead2', '#4fa37a'][i]!), 0.32, 0.3 + (i % 2) * 0.16, 0.18, pane.x + (i - (size ? 1 : 0.5)) * 0.46, pane.y + 0.02, 0.62);
    for (let i = 0; i < size; i++) k.box(paint('#c99a68'), 0.62, 0.5, 0.5, -h.w * 0.34 + i * 0.2, i * 0.5, 1.1, [0, i * 0.3, 0]).box(paint('#e9d3ae'), 0.12, 0.51, 0.51, -h.w * 0.34 + i * 0.2, i * 0.5, 1.1, [0, i * 0.3, 0]);
    // Everything else is carried home in a bag.
    k.group(0, h.top, h.z, h.scale * 1.12, [0, 0.45, 0], () => {
      k.box(bag, 1.25, 1.3, 0.72, 0, 0, 0, undefined, 0.05).box(paint(look.cloth), 1.27, 0.36, 0.74, 0, 0.36, 0, undefined, 0.03).box(paint('#8a6238'), 1.1, 0.03, 0.56, 0, 1.285, 0, undefined, 0.01);
      for (const z of [-0.22, 0.24]) k.add(new TorusGeometry(0.3, 0.045, 8, 20, Math.PI), paint('#fff6e0'), 0, 1.28, z, [0, 0, 0], [1, 1.25, 1]);
    });
  },
};

/** Where the market has no room left, all other shops share one hall: many small roofs next to each other, and something of everything under them. */
function hall() {
  const k = new Kit(), m = wood(), roofs = ['#d6432f', '#2f8f9d', '#f6ead2', '#3fa06f', '#a8447f'], goods = [['#ffb52e', '#ff9130'], ['#5fae4a', '#8fd06a'], ['#e8452f', '#ff6b4a'], ['#fff6ea', '#a86bd1'], ['#62bdfb', '#ffbf47']];
  k.box(paint('#d9cdb8'), 4.1, 0.12, 2.9, 0, 0, -0.1);
  roofs.forEach((color, i) => {
    const x = (i - 2) * 0.79;
    k.add(new CylinderGeometry(0.47, 0.47, 2.9, 3), paint(color), x, 2.42, -0.15, [Math.PI / 2, Math.PI, 0], [1, 1, 0.9]);
    k.box(m, 0.7, 0.55, 0.62, x, 0.1, 0.72); crate(k, x, 0.66, 0.74, 0.68, goods[i]!, 0.11);
    k.box(m, 0.7, 0.55, 0.62, x, 0.1, -0.75); crate(k, x, 0.66, -0.73, 0.68, goods[(i + 2) % 5]!, 0.11);
  });
  for (let i = 0; i <= 5; i++) for (const z of [-1.4, 1.1]) k.rod(m, 0.055, 2.1, (i - 2.5) * 0.79, 0.1, z);
  for (const z of [-1.4, 1.1]) k.box(m, 4.05, 0.12, 0.12, 0, 2.12, z);
  for (let i = 0; i < 5; i++) hang(k, (i - 2) * 0.79, 1.78, 1.1, 0.13);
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

export function building(p: Pile, size: Size, look: number): Group {
  if (p.kind === 'provider') return provider();
  if (p.kind === 'bank') return bank();
  if (p.kind === 'fees') return fees();
  if (p.key === 'others') return hall();
  const k = new Kit(), category = p.category ?? 'other', [wall, cloth] = looks[category][look]!;
  shops[category](k, size, { wall, cloth });
  return k.build();
}

// ---- What grows and stands around them. Put into one kit, so that all of it is drawn as one. ----
export function tree(k: Kit, x: number, z: number, s: number) {
  const leaves = paint('#3fa06f', 0.85), light = paint('#69c08a', 0.85), puff = (m: Material, r: number, dx: number, y: number, dz: number) => k.puff(m, r * s, x + dx * s, y * s, z + dz * s);
  k.rod(wood(), 0.09 * s, 0.75 * s, x, 0, z, 0.07 * s, 7);
  puff(leaves, 0.6, 0, 1.1, 0); puff(light, 0.4, 0.24, 1.52, 0.12); puff(leaves, 0.36, -0.32, 1.42, -0.1);
}
export function bush(k: Kit, x: number, z: number, s: number, turn = 0) {
  for (const [i, dx] of [-0.36, 0.02, 0.38].entries()) k.puff(paint(i === 1 ? '#57b57f' : '#3fa06f', 0.85), [0.27, 0.36, 0.25][i]! * s, x + Math.cos(turn) * dx * s, 0.17 * s, z + Math.sin(turn) * dx * s, [1, 0.85, 1]);
}
export function lampPost(k: Kit, x: number, z: number) {
  k.rod(dark(), 0.13, 0.12, x, 0, z).rod(dark(), 0.045, 1.7, x, 0.1, z).ball(lamp('#ffe0a3', 2.4), 0.19, x, 1.95, z);
}
