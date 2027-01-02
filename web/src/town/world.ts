import {
  AdditiveBlending, Box3, BoxGeometry, BufferGeometry, CatmullRomCurve3, Color, DirectionalLight, ExtrudeGeometry, Float32BufferAttribute, Fog, Group, HemisphereLight, InstancedMesh, LatheGeometry, MathUtils, Matrix4, Mesh,
  MeshBasicMaterial, MeshStandardMaterial, NeutralToneMapping, type Object3D, PCFShadowMap, PMREMGenerator, PerspectiveCamera, PlaneGeometry, PointLight, Points, PointsMaterial, Quaternion, Raycaster, Scene, Shape, ShapeGeometry, Vector2, Vector3, WebGLRenderer,
} from 'three';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import type { Pile, Stage } from '../stage';
import { type Size, building, bush, dress, lampPost, tree } from './buildings';
import { Kit, drawn, lamp, lightUp, paint } from './kit';

const FOV = 24, MAX_COINS = 1400, COIN = { r: 0.36, h: 0.15 };
const still = matchMedia('(prefers-reduced-motion: reduce)');
const { damp, clamp, lerp } = MathUtils;

/**
 * Who stands where. What we hold stands left of the centre line, what we owe stands right of it, in up to three columns once there are many shops.
 * The coins always lie between a building and the line, so the line has the whole balance on its two sides.
 */
interface Lot { x: number; z: number; turn: number; tray: number; tile: number; w: number; deep: number }
interface Plan { lots: Map<string, Lot>; free: Lot[]; hold: number; owe: number; half: number; many: boolean; columns: number }
const pitchOf = (rows: number) => (rows > 5 ? 4.45 : rows > 4 ? 4.7 : 5.1);
/** The number of columns that shows the shops largest in the free part of the page. The town does not move house for a small gain. */
function columnsFor(owe: number, room: { w: number; h: number }, now: number) {
  const scale = (c: number) => { const rows = Math.ceil(owe / c); return Math.min(room.w / (12 + c * 7.25), room.h / (rows * pitchOf(rows) * 0.84 + 3)); };
  let best = owe > 6 ? 2 : 1;
  if (owe > 6 && scale(3) > scale(2) * 0.97) best = 3; // further apart, and so easier to tell from each other
  return now && best !== now && owe > (now - 1) * 6 && scale(best) < scale(now) * 1.25 && (owe > 6) === (now > 1) ? now : best;
}
function plan(piles: Pile[], columns: number): Plan {
  const owe = piles.filter(isMango), hold = piles.filter(p => !isMango(p)), many = columns > 1, rows = Math.ceil(owe.length / columns);
  const pitch = pitchOf(rows), wide = many ? 7.25 : 8.2, half = Math.max(rows * pitch / 2, 2.6), apart = clamp(rows * pitch / 2.8, 7.2, 10.5);
  const at = (row: number, column: number): Lot => ({ x: (many ? 5.05 : 5.3) + column * wide, z: (row - (rows - 1) / 2) * pitch - 0.3, turn: -0.16, tray: 1.75 + column * wide, tile: (many ? 4.1 : 4.75) + column * wide, w: many ? 6.75 : 8, deep: Math.min(pitch, 5.8) - 0.5 });
  const all = Array.from({ length: rows * columns }, (_, i) => at(Math.floor(i / columns), i % columns)), lots = new Map<string, Lot>();
  // Our own fees close the row, next to the line.
  const fees = owe.find(p => p.kind === 'fees');
  if (fees) lots.set(id(fees), all.splice((rows - 1) * columns, 1)[0]!);
  for (const p of owe) if (p !== fees) lots.set(id(p), all.shift()!);
  hold.forEach((p, i) => lots.set(id(p), { x: -5.4, z: (i - (hold.length - 1) / 2) * apart - 0.3, turn: 0.16, tray: -1.75, tile: -4.75, w: 8, deep: 5.3 }));
  return { lots, free: all, hold: 9, owe: 0.9 + columns * wide, half, many, columns };
}
const order: Pile['kind'][] = ['provider', 'bank', 'merchant', 'fees'];
const isMango = (p: Pile) => p.kind === 'fees' || p.kind === 'merchant';
/** Compared with the shop that sold most. Where there is nothing to compare with, a shop is a shop. */
function sizes(piles: Pile[]) {
  const known = piles.filter(p => p.turnover !== undefined), most = Math.max(0, ...known.map(p => p.turnover!));
  return (p: Pile): Size => { if (p.turnover === undefined || known.length < 2) return 1; const share = most ? p.turnover / most : 0; return share >= 0.55 ? 2 : share >= 0.18 ? 1 : 0; };
}

/** By day and by night. The two sides have their colour everywhere, and nothing else in the console has either of them. */
type Pair = [day: string, night: string];
const FIELD: Record<'hold' | 'owe', Pair> = { hold: ['#8fbff7', '#16325c'], owe: ['#ffc64f', '#5a3a0c'] };
const PLOT: Record<'hold' | 'owe', Pair> = { hold: ['#cfe5ff', '#274a7d'], owe: ['#ffe6ab', '#7c5418'] };
/** Fields, a little lighter and a little deeper than the ground, so that the land around the market is not empty and says nothing about money. */
const LIGHT: Record<'hold' | 'owe', Pair> = { hold: ['#9ccaff', '#1b3a6a'], owe: ['#ffd06b', '#664513'] };
const DEEP: Record<'hold' | 'owe', Pair> = { hold: ['#82b4f3', '#132c51'], owe: ['#fabb3c', '#4f330a'] };
const WAY: Record<'hold' | 'owe', Pair> = { hold: ['#bcdaff', '#23457a'], owe: ['#ffdf95', '#74501a'] };

interface Place { pile: Pile; group: Group; size: Size; look: string; top: number; lot: Lot; tray: Vector3; at: Vector3; shown: number; pool: Mesh; label: HTMLElement; sign: { w: number; h: number }; plot: Mesh; tile: string; grow: number }
interface Flight { from: Vector3; to: Vector3; start: number; length: number; mango: boolean; lift: number }

const id = (p: Pile) => (p.kind === 'merchant' ? p.key : p.kind); // two shops may have the same name
/** 1, 2 or 5 times a power of ten: the value of one coin, so that the tallest pile stays a pile. */
export function coinValue(most: number) { const raw = Math.max(most, 1) / 60, ten = 10 ** Math.floor(Math.log10(raw)); return Math.max(1, ten * ([1, 2, 5].find(n => n * ten >= raw) ?? 10)); }

/** The seven spots of a tray: one in the middle, six around it. Filled one after another, nine coins high. */
const HIGH = 9;
const spots = [[0, 0], ...Array.from({ length: 6 }, (_, i) => [Math.cos(i * Math.PI / 3 + 0.5) * 0.8, Math.sin(i * Math.PI / 3 + 0.5) * 0.8])] as [number, number][];

export class World {
  private renderer: WebGLRenderer;
  private scene = new Scene();
  private camera = new PerspectiveCamera(FOV, 1, 1, 200);
  private land = new Group();
  private places = new Map<string, Place>();
  private coins: Record<'hold' | 'owe', InstancedMesh>;
  private flights: Flight[] = [];
  private unit = 1;
  private fog = new Fog('#fff', 60, 130);
  /** Everything that is only one of the two sides, and so has that side's colour by day and by night. */
  private tints: { material: MeshStandardMaterial; day: string; night: string }[] = [];
  private sun = new DirectionalLight('#fff', 1);
  private sky = new HemisphereLight('#fff', '#fff', 1);
  /** The light around lamps, and the light that falls out of a shop onto the ground before it. */
  private halos: PointsMaterial[] = [];
  private pools = new MeshBasicMaterial({ map: soft(), color: '#ffb565', blending: AdditiveBlending, depthWrite: false, transparent: true, opacity: 0, fog: false });
  /** Real lamps are few, because every one of them costs on every pixel: they stand where the visitor looks. */
  private glows: PointLight[] = []; private lit = false;
  private around?: Group; private plan?: Plan; private planned = '';
  /** The free part of the page when the whole town was last looked at. */
  private room = { w: 640, h: 700 };
  private tones = { light: { hold: this.tint(...LIGHT.hold), owe: this.tint(...LIGHT.owe) }, deep: { hold: this.tint(...DEEP.hold), owe: this.tint(...DEEP.owe) }, way: { hold: this.tint(...WAY.hold), owe: this.tint(...WAY.owe) } };
  private water = this.tint('#d3eaff', '#33609c');
  private plots = { hold: this.tint(...PLOT.hold), owe: this.tint(...PLOT.owe) };
  private night = 1; private wantNight = 1;
  private tilt = 0; private wantTilt = 0;
  private dim = 1; private wantDim = 1;
  private view = { x: 0, z: 0, y: 1, az: 0.3, el: 0.7, d: 60, cx: 0, cy: 0 };
  private want = { ...this.view };
  private turn = { az: 0, el: 0 };
  private lean = { x: 0, y: 0 };
  private placed = false;
  /** Nothing on the page leaves room for the town. */
  private bare = false;
  private last = 0; private awake = 0; private frame = 0;
  private stage!: Stage;
  /** Set for good once frames keep taking too long, as they do without a graphics card. */
  private tight = false; private slow: boolean; private rest = 0; private pause = 0; private late = 0; private frames = 0; private before = 0;
  /** Show how things are and skip how they got there. */
  private get calm() { return still.matches || this.slow; }
  private ray = new Raycaster();
  private hovered = '';
  private stop: (() => void)[] = [];
  private watched: Element | null = null;
  private watcher = new ResizeObserver(() => this.aim());

  /** `light`: nothing here but the processor draws. Then a picture is drawn once when something changed, without shadows. */
  constructor(private host: HTMLElement, private canvas: HTMLCanvasElement, context: WebGL2RenderingContext, private light: boolean, private open: (to: string) => void) {
    this.slow = light;
    this.renderer = new WebGLRenderer({ canvas, context, alpha: true });
    this.renderer.setClearAlpha(0);
    this.renderer.toneMapping = NeutralToneMapping;
    this.renderer.shadowMap.enabled = !light;
    this.renderer.shadowMap.type = PCFShadowMap;
    this.renderer.shadowMap.autoUpdate = false;
    if (!light) {
      const pmrem = new PMREMGenerator(this.renderer), room = new RoomEnvironment();
      this.scene.environment = pmrem.fromScene(room, 0.04).texture;
      room.dispose(); pmrem.dispose();
    }
    this.scene.fog = this.fog;
    this.sun.castShadow = true;
    this.sun.shadow.mapSize.set(2048, 2048);
    this.sun.shadow.normalBias = 0.05; this.sun.shadow.radius = 3;
    this.scene.add(this.land, this.sun, this.sun.target, this.sky);
    if (!light) for (let i = 0; i < 6; i++) { const l = new PointLight('#ffb565', 0, 7, 1.7); this.glows.push(l); this.land.add(l); }
    this.ground();
    const edge = 0.035, coin = new LatheGeometry([[0, 0], [COIN.r * 0.72, 0], [COIN.r * 0.76, edge * 0.7], [COIN.r - edge, 0], [COIN.r, edge], [COIN.r, COIN.h - edge], [COIN.r - edge, COIN.h], [COIN.r * 0.76, COIN.h - edge * 0.7], [COIN.r * 0.72, COIN.h - edge * 0.4], [0, COIN.h - edge * 0.4]].map(([x, y]) => new Vector2(x, y)), 28);
    const make = (color: string, glow: string) => {
      const m = new InstancedMesh(coin, new MeshStandardMaterial({ color, roughness: 0.32, metalness: 0.55, emissive: glow, emissiveIntensity: 0.32 }), MAX_COINS); m.castShadow = m.receiveShadow = true; m.count = 0; m.frustumCulled = false; this.land.add(m); return m; };
    this.coins = { hold: make('#4fb4ff', '#0d5fa8'), owe: make('#ffbe3d', '#a35d00') };
    this.listen();
  }

  // ---- The ground everything stands on ----
  private tint(day: string, night: string) {
    const material = new MeshStandardMaterial({ roughness: 0.92 });
    this.tints.push({ material, day, night });
    return material;
  }
  /** The whole world is one opening of the ledger: what we hold on the left, whom it belongs to on the right, and a line between them that does not end. */
  private ground() {
    const field = (x: number, material: MeshStandardMaterial) => { const m = new Mesh(new PlaneGeometry(200, 400), material); m.rotation.x = -Math.PI / 2; m.position.x = x; m.receiveShadow = true; this.land.add(m); };
    field(-100, this.tint(...FIELD.hold)); field(100, this.tint(...FIELD.owe));
    const line = new Mesh(new BoxGeometry(0.22, 0.07, 400), lamp('#ffffff', 1.5)); line.position.y = 0.03;
    this.land.add(line);
  }
  /** Open land around the market: fields, hedges, trees and lanes. Every building in the picture is an account, so nothing here may look like one. */
  private landscape({ lots, free, hold, owe, half }: Plan) {
    if (this.around) { this.around.traverse(o => { if (o instanceof Mesh || o instanceof Points) o.geometry.dispose(); }); this.land.remove(this.around); }
    this.halos.forEach(m => m.dispose()); this.halos = [];
    const land = (this.around = new Group()), flat = new Kit(), green = new Kit(), halos: Record<'big' | 'small', number[]> = { big: [], small: [] };
    let seed = 11;
    const dice = (from: number, to: number) => { seed = (seed * 16807) % 2147483647; return from + (seed / 2147483647) * (to - from); };
    const taken = [...lots.values(), ...free];
    const px = -hold - 9, pz = -Math.max(half, 7) - 8;
    /** Nothing tall may stand on a plot, or between it and the visitor. */
    const clear = (x: number, z: number, tall: number) => Math.abs(x) > 1.5 && !taken.some(l => Math.abs(x - l.tile) < l.w / 2 + 0.7 && z > l.z - l.deep / 2 - 0.3 && z < l.z + l.deep / 2 + 0.9 + tall * 1.2);
    const plant = (x: number, z: number, s: number) => { if (clear(x, z, 2 * s)) tree(green, x, z, s); }, shrub = (x: number, z: number, s: number, turn = 0) => { if (clear(x, z, 0)) bush(green, x, z, s, turn); };
    for (const side of ['hold', 'owe'] as const) {
      const sign = side === 'hold' ? -1 : 1, edge = side === 'hold' ? hold : owe, near = Math.max(half, 7);
      const light = this.tones.light[side], deep = this.tones.deep[side], way = this.tones.way[side];
      // A lane goes along the outer side of the plots, and wanders off where the market ends.
      const lane = [-70, -52, -38, -near - 9, -near - 2, 0, near + 2, near + 10, near + 24, 60].map((z, i) => new Vector3(sign * (edge + 1.5 + [7, 1, 6, 2.6, 0.2, 0, 0.2, 2.2, 5, 2][i]!), 0.034, z));
      flat.add(strip(new CatmullRomCurve3(lane).getPoints(70), 1.15), way);
      // The fields. The columns follow the plots, so that they never lie under one.
      const across = [1.2, (edge + 1.2) / 2 + 0.4, edge + 0.5, edge + 3.4, edge + 12, edge + 21.5, edge + 31, edge + 41];
      for (let c = 0; c < across.length - 1; c++) for (let r = -8; r < 6; r++) {
        if (c === 2) continue; // the lane
        const high = 7.4 + (c % 3) * 0.7, z0 = r * high + (c % 2) * 2.3, z1 = z0 + high, x0 = across[c]!, x1 = across[c + 1]!;
        if (c < 2 && z1 > -near - 1.2 && z0 < near + 1.6) continue;
        const w = x1 - x0 - 0.7, d = z1 - z0 - 0.7, x = sign * (x0 + x1) / 2, z = (z0 + z1) / 2, kind = dice(0, 1);
        if (w < 1.5 || (side === 'hold' && Math.abs(x - px) < w / 2 + 6 && Math.abs(z - pz) < d / 2 + 3.4)) continue;
        flat.add(patch(w, d), kind < 0.5 ? light : deep, x, 0.012, z);
        if (kind > 0.24 && kind < 0.68) for (let i = 0, n = Math.floor((w - 0.8) / 0.95); i < n; i++) flat.add(new BoxGeometry(0.34, 0.12, d - 0.9), kind < 0.5 ? deep : light, x + (i - (n - 1) / 2) * 0.95, 0.03, z);
        // A hedge along some of them, and a tree where fields meet.
        if (dice(0, 1) < 0.42) for (let i = 0, n = Math.floor(w / 1.02); i < n; i++) if (dice(0, 1) < 0.9) shrub(x + (i - (n - 1) / 2) * 1.02, z0 + 0.02, dice(0.85, 1.15), dice(-0.2, 0.2));
        if (dice(0, 1) < 0.62) plant(sign * x1 + dice(-0.4, 0.4), z0 + dice(-0.3, 0.3), dice(0.85, 1.35));
        if (dice(0, 1) < 0.2) for (let i = 0; i < 4; i++) plant(x + dice(-w / 2.4, w / 2.4), z + dice(-d / 2.6, d / 2.6), dice(0.8, 1.4));
      }
      for (let z = -near - 1; z < near + 4; z += dice(3.4, 5.4)) { plant(sign * (edge + 2.9), z, dice(0.8, 1.15)); if (dice(0, 1) < 0.5) shrub(sign * (edge + 2.8), z + 1.9, dice(0.8, 1.1), 1.4); }
      // Where no shop stands there is grass.
      for (let i = 0; i < 7; i++) { const x = sign * dice(2.4, edge - 0.6), z = dice(-near, near + 3); plant(x, z, dice(0.75, 1.1)); shrub(x + 0.95, z + 0.5, dice(0.7, 0.95), dice(-0.4, 0.4)); if (i % 2) shrub(x - 0.8, z + 0.9, 0.65, dice(0, 2)); }
      if (side === 'hold') for (let z = -near; z <= near + 1; z += (near * 2) / 3) { lampPost(green, sign * (edge + 0.55), z); halos.big.push(sign * (edge + 0.55), 1.95, z); }
    }
    // Water, far enough away not to be mistaken for anything we hold.
    const pond = new Shape(); pond.moveTo(-4.6, 0.4); pond.bezierCurveTo(-4.8, -2.8, -1, -3.4, 1.4, -2.6); pond.bezierCurveTo(4.6, -2.2, 5.6, 0.6, 3.4, 2.1); pond.bezierCurveTo(1, 3.6, -4.2, 3.4, -4.6, 0.4);
    flat.add(new ShapeGeometry(pond, 14).rotateX(-Math.PI / 2), this.tones.deep.hold, px, 0.045, pz, [0, 0, 0], [1.14, 1, 1.16]).add(new ShapeGeometry(pond, 14).rotateX(-Math.PI / 2), this.water, px, 0.05, pz);
    for (const [x, z, s] of [[-5.4, -1.6, 1.1], [-4.9, 2.6, 0.9], [4.9, -2.6, 1.2], [1.2, 4.0, 0.8]] as const) plant(px + x, pz + z, s);
    // A lot nobody has taken yet: four pegs and a rope.
    for (const l of free) {
      const a = l.w / 2 - 0.7, b = l.deep / 2 - 0.4, peg = paint('#a8714b'), rope = paint('#fff6e0');
      flat.add(patch(l.w, l.deep), this.tones.way.owe, l.tile, 0.02, l.z + 0.35);
      for (const x of [-a, a]) for (const z of [-b, b]) green.rod(peg, 0.06, 0.62, l.tile + x, 0, l.z + 0.35 + z);
      for (const s of [-1, 1]) green.box(rope, a * 2, 0.035, 0.035, l.tile, 0.46, l.z + 0.35 + s * b, undefined, 0.01).box(rope, 0.035, 0.035, b * 2, l.tile + s * a, 0.46, l.z + 0.35, undefined, 0.01);
      bush(green, l.tile + 0.9, l.z + 0.2, 0.9); bush(green, l.tile - 1.3, l.z + 0.7, 0.6, 1);
    }
    // Strings of lights over the market side.
    const end = Math.max(half, 7) + 0.9, posts: [number, number, number][] = [[1.0, 4.4, -end], [owe + 0.7, 5.0, -end], [owe + 0.7, 4.8, 0], ...(lots.size > 1 ? [[owe + 0.7, 4.6, end] as [number, number, number]] : [])], cord = paint('#9a8150');
    for (let n = 1; n < posts.length; n++) {
      const a = new Vector3(...posts[n - 1]!), b = new Vector3(...posts[n]!), curve = new CatmullRomCurve3([a, a.clone().lerp(b, 0.5).setY(3.5), b]);
      for (let i = 1; i < 15; i++) { const p = curve.getPoint(i / 15); green.add(bulbs, lamp('#ffe3ad', 3), p.x, p.y, p.z); if (i % 2) halos.small.push(p.x, p.y, p.z); }
      const way = curve.getPoints(16);
      for (let i = 0; i < 16; i++) { const p = way[i]!, q = way[i + 1]!, along = new Vector3().subVectors(q, p); green.add(new BoxGeometry(0.022, 0.022, along.length()), cord, (p.x + q.x) / 2, (p.y + q.y) / 2, (p.z + q.z) / 2, [-Math.asin(along.y / along.length()), Math.atan2(along.x, along.z), 0]); }
    }
    for (const [x, h, z] of posts) green.add(poleShape(h), paint('#2a2f3a', 0.5), x, 0, z);
    land.add(flat.build(false), green.build());
    for (const [size, at] of [[14, halos.big], [4.2, halos.small]] as const) {
      const m = new PointsMaterial({ map: soft(), color: '#ffd58a', size, blending: AdditiveBlending, depthWrite: false, transparent: true, opacity: 0, fog: false });
      this.halos.push(m); land.add(new Points(new BufferGeometry().setAttribute('position', new Float32BufferAttribute(at, 3)), m));
    }
    this.land.add(land);
    // The sun's shadow covers the market and not the fields.
    const x = (owe - hold) / 2, r = Math.hypot((owe + hold) / 2, Math.max(half, 5)) + 3;
    this.sun.target.position.set(x, 0, 0); this.sun.position.set(x - 14, 26, 14);
    Object.assign(this.sun.shadow.camera, { left: -r, right: r, top: r * 0.92, bottom: -r * 0.92, near: 1, far: 72 }); this.sun.shadow.camera.updateProjectionMatrix();
  }
  /** The piece of ground an account stands on. */
  private plot(mango: boolean) { const m = new Mesh(new BufferGeometry(), mango ? this.plots.owe : this.plots.hold); m.receiveShadow = m.castShadow = true; this.land.add(m); return m; }

  // ---- What the console says ----
  update(stage: Stage) {
    const first = !this.stage, same = this.stage?.about === stage.about, pointed = this.stage?.point ?? '';
    this.stage = stage;
    this.wantNight = stage.night ? 1 : 0;
    this.wantTilt = stage.books === 'left' ? 0.12 : stage.books === 'right' ? -0.12 : 0;
    this.wantDim = stage.books === 'unknown' ? 0.35 : 1;
    if (first) { this.night = this.wantNight; this.look(); }
    this.build(stage.piles, same);
    this.aim();
    if (stage.point !== pointed) this.hover([...this.places].find(([, p]) => p.pile.key === stage.point)?.[0] ?? '');
    this.wake(2500);
  }

  private build(unsorted: Pile[], same: boolean) {
    const piles = [...unsorted].sort((a, b) => order.indexOf(a.kind) - order.indexOf(b.kind));
    const keep = new Set(piles.map(id));
    if (piles.length === 0) return;
    let changed = false;
    for (const [key, p] of this.places) if (!keep.has(key)) { this.land.remove(p.group, p.plot, p.pool); p.plot.geometry.dispose(); empty(p.group); p.label.remove(); this.places.delete(key); changed = true; }
    const before = new Map([...this.places].map(([k, p]) => [k, p.pile.minor]));
    const next = plan(piles, columnsFor(piles.filter(isMango).length, this.room, this.plan?.columns ?? 0)), key = JSON.stringify([[...next.lots.values()], next.free]);
    if (key !== this.planned) { this.planned = key; this.plan = next; this.landscape(next); changed = true; }
    const size = sizes(piles), worn = new Map<string | undefined, number[]>();
    for (const p of piles) {
      const mango = isMango(p), key = id(p), lot = next.lots.get(key)!, big = size(p);
      let place = this.places.get(key);
      if (!place) {
        const label = document.createElement('div'), pool = new Mesh(poolShape, this.pools);
        label.className = 'place'; label.append(document.createElement('strong'), document.createElement('span'));
        label.onclick = () => { const to = this.places.get(key)?.pile.to; if (to) this.open(to); };
        label.onpointerenter = () => this.hover(key); label.onpointerleave = () => this.hover('');
        this.host.append(label);
        this.land.add(pool);
        place = { pile: p, group: new Group(), size: big, look: '', top: 0, lot, tray: new Vector3(), at: new Vector3(), shown: 0, pool, label, sign: { w: 0, h: 0 }, plot: this.plot(mango), tile: '', grow: 1 };
        this.places.set(key, place);
      }
      // A building is put up again only when it stands for something else than before.
      const taken = worn.get(p.category) ?? [], dressed = p.kind === 'merchant' ? dress(p, taken) : 0, look = `${p.category} ${dressed}`;
      if (p.kind === 'merchant') worn.set(p.category, [...taken, dressed]);
      if (place.size !== big || place.look !== look) {
        this.land.remove(place.group); empty(place.group);
        place.group = building(p, big, dressed); place.size = big; place.look = look; place.top = new Box3().setFromObject(place.group).max.y; place.group.scale.setScalar(place.grow);
        place.group.userData.key = key; this.land.add(place.group);
        changed = true;
      }
      place.pile = p; place.lot = lot;
      if (`${lot.w} ${lot.deep}` !== place.tile) { place.tile = `${lot.w} ${lot.deep}`; place.plot.geometry.dispose(); place.plot.geometry = tile(lot.w, lot.deep); }
      place.plot.position.set(lot.tile, 0, lot.z + 0.35);
      place.group.position.set(lot.x, 0.16, lot.z); place.group.rotation.y = lot.turn;
      place.pool.position.set(lot.x, 0.175, lot.z + 1.3);
      place.at.set(lot.x, 0, lot.z);
      place.tray.set(lot.tray, 0.17, lot.z + 0.75);
      const [name, amount] = place.label.children as unknown as [HTMLElement, HTMLElement];
      name.textContent = p.name;
      amount.textContent = p.minor ? (p.minor / 100).toLocaleString('en-US', { minimumFractionDigits: 2 }).replace('-', '\u2212') : '';
      place.label.classList.toggle('owe', mango === p.minor >= 0);
      place.label.classList.toggle('opens', !!p.to);
    }
    const unit = coinValue(Math.max(this.stage.most, ...piles.map(p => Math.abs(p.minor))));
    // Coins travel when the ledger changed while someone watched. Coming to the page is not a change.
    if (same && unit === this.unit && !this.calm && !document.hidden && [...keep].every(k => before.has(k))) this.move(piles, before);
    this.unit = unit;
    if (changed) this.renderer.shadowMap.needsUpdate = true;
  }

  /**
   * Drawn from the postings and not from a story about money going from left to right. Within one side coins go from what shrank to what grew.
   * What is left over was posted against the other side: both sides grow from the centre line, or both shrink into it.
   */
  private move(piles: Pile[], before: Map<string, number>) {
    const now = performance.now();
    for (const mango of [false, true]) {
      const change = piles.filter(p => isMango(p) === mango).map(p => ({ place: this.places.get(id(p))!, by: p.minor - (before.get(id(p)) ?? 0) }));
      const gone = change.filter(c => c.by < 0).map(c => ({ place: c.place, left: -c.by })), come = change.filter(c => c.by > 0).map(c => ({ place: c.place, left: c.by }));
      const send = (from: Vector3, to: Vector3, minor: number) => { for (let i = 0, n = clamp(Math.round(minor / this.unit), 1, 14); i < n; i++) this.flights.push({ from, to, start: now + i * 85, length: 950, mango, lift: 1.4 + from.distanceTo(to) * (this.plan?.many ? 0.4 : 0.24) }); };
      const middle = (p: Place) => new Vector3(0, 0.2, p.tray.z);
      for (const c of come) for (const g of gone) { const n = Math.min(c.left, g.left); if (n > 0) { send(g.place.tray, c.place.tray, n); c.left -= n; g.left -= n; } }
      for (const c of come) if (c.left > 0) send(middle(c.place), c.place.tray, c.left);
      for (const g of gone) if (g.left > 0) send(g.place.tray, middle(g.place), g.left);
    }
    this.wake(3500);
  }

  // ---- Where to look from ----
  private look() { const spot = document.querySelector('[data-view]')?.getBoundingClientRect(); if (spot?.width) this.room = { w: spot.width, h: spot.height }; }
  aim = () => {
    const box = this.canvas.getBoundingClientRect();
    const view = document.querySelector('[data-view]'), spot = view?.getBoundingClientRect();
    if (view !== this.watched) { this.watcher.disconnect(); if (view) this.watcher.observe(view); this.watched = view; }
    this.bare = !spot || spot.width === 0;
    this.host.classList.toggle('bare', this.bare);
    if (this.bare) return;
    const region = { x: spot!.x, y: spot!.y, w: spot!.width, h: spot!.height };
    const focus = this.stage?.focus ?? [], owe = this.stage?.piles.filter(isMango).length ?? 0;
    if (!focus.length && this.plan) { this.look(); if (columnsFor(owe, this.room, this.plan.columns) !== this.plan.columns) this.build(this.stage.piles, false); }
    const all = [...this.places.values()];
    let chosen = all.filter(p => focus.some(f => f === p.pile.key || f === `name-${p.pile.name.replaceAll(' ', '-')}`));
    // A shop without a place of its own is one of those in the hall.
    if (!chosen.length && focus.some(f => f.startsWith('m-'))) chosen = all.filter(p => p.pile.key === 'others');
    const close = chosen.length > 0;
    // Too narrow for names: the amounts stay, and spread away from the line.
    this.tight = !close && region.w < 480;
    const seen = close ? chosen : all, many = !close && !!this.plan?.many;
    this.host.dataset.close = String(close);
    this.host.classList.toggle('tight', this.tight);
    this.host.classList.toggle('many', many);
    for (const p of all) { p.label.classList.toggle('away', close && !chosen.includes(p)); p.sign = { w: p.label.offsetWidth, h: p.label.offsetHeight }; }
    // Everything that must be in the picture: the corners of the plots, the tops of the buildings, and the signs with their own size.
    const points: Corner[] = seen.flatMap(p => {
      const { lot } = p, coins = Math.min(HIGH, Math.ceil(Math.abs(p.pile.minor) / this.unit)) * COIN.h, sign = lot.tray < 0 ? -1 : 1, a = lot.w / 2, b = lot.deep / 2;
      return [
        ...[-a, a].flatMap(x => [-b, b].map((z): Corner => [lot.tile + x, 0, lot.z + 0.35 + z, 0, 0, 0])),
        [lot.x - 1.4, p.top, lot.z - 0.3, 0, 0, 4], [lot.x + 1.4, p.top, lot.z - 0.3, 0, 0, 4],
        [...(p.pile.minor ? [lot.tray + sign * 0.5, coins + 0.6, lot.z + 0.75] : [lot.x, p.top + 0.3, lot.z]) as [number, number, number], p.sign.w * this.hang(sign) + 3, p.sign.w * (1 - this.hang(sign)) + 3, p.sign.h + 10],
      ];
    });
    if (!close) for (const l of this.plan?.free ?? []) for (const x of [-1, 1]) for (const z of [-1, 1]) points.push([l.tile + x * l.w / 2, 0, l.z + 0.35 + z * l.deep / 2, 0, 0, 0]);
    // High enough to look over the roof of whoever stands in front.
    const over = Math.max(0, ...seen.flatMap(p => all.filter(q => Math.abs(q.at.x - p.at.x) < 3 && q.at.z > p.at.z + 1 && q.at.z < p.at.z + 8).map(q => Math.atan(q.top / (q.at.z - p.at.z - 1)))));
    const el = clamp(over, close ? 0.6 : many ? 0.92 : 0.76, 1.02), az = close ? (seen.reduce((n, p) => n + p.at.x, 0) < 0 ? -0.5 : 0.46) : many ? 0.17 : 0.32;
    this.want = { ...frame(points, az, el, region, box.height, close ? 10 : 0), az, el, cx: box.width / 2 - (region.x + region.w / 2), cy: box.height / 2 - (region.y + region.h / 2) };
    // Few enough places to look at, and each has a lamp of its own. Otherwise the windows and the light on the ground are enough.
    const lit = seen.length <= this.glows.length ? seen : [];
    this.lit = lit.length > 0;
    this.glows.forEach((l, i) => { const p = lit[i]; l.userData.place = p; if (p) { l.color.set(p.pile.kind === 'provider' ? '#8fd8ff' : '#ffb565'); l.position.set(p.at.x + Math.sin(p.lot.turn) * 2.2, 2.1, p.at.z + 2.2); } });
    this.wake(1600);
  };

  private listen() {
    const on = <K extends keyof WindowEventMap>(name: K, f: (e: WindowEventMap[K]) => void, target: EventTarget = window) => { target.addEventListener(name, f as EventListener, { passive: true }); this.stop.push(() => target.removeEventListener(name, f as EventListener)); };
    const size = new ResizeObserver(() => { this.renderer.setPixelRatio(this.light ? 0.6 : this.slow ? 1 : Math.min(devicePixelRatio, 1.75)); this.renderer.setSize(this.host.clientWidth, this.host.clientHeight, false); this.aim(); if (!this.awake) this.draw(performance.now()); });
    size.observe(this.host); this.stop.push(() => size.disconnect());
    let from: { x: number; y: number; az: number; el: number; moved: boolean } | undefined;
    on('pointerdown', e => { from = { x: e.clientX, y: e.clientY, ...this.turn, moved: false }; this.canvas.setPointerCapture(e.pointerId); }, this.canvas);
    on('pointerup', e => { const click = from && !from.moved; from = undefined; this.host.classList.remove('held'); if (click) { const to = this.places.get(this.pick(e))?.pile.to; if (to) this.open(to); } }, this.canvas);
    on('pointercancel', () => { from = undefined; this.host.classList.remove('held'); }, this.canvas);
    on('pointermove', e => {
      if (from) {
        const dx = e.clientX - from.x, dy = e.clientY - from.y;
        if (Math.hypot(dx, dy) > 5) { from.moved = true; this.host.classList.add('held'); }
        if (from.moved) this.turn = { az: clamp(from.az - dx * 0.0055, -1.25, 1.25), el: clamp(from.el + (e.pointerType === 'touch' ? 0 : dy * 0.004), -0.35, 0.45) };
        this.wake(900);
      } else if (e.pointerType !== 'touch') this.hover(this.pick(e));
    }, this.canvas);
    on('pointerleave', () => this.hover(''), this.canvas);
    // A little depth: the town turns towards the pointer by a hand's breadth.
    on('pointermove', e => { if (!this.calm && e.pointerType !== 'touch') { this.lean = { x: e.clientX / innerWidth - 0.5, y: e.clientY / innerHeight - 0.5 }; this.wake(700); } });
    on('scroll', () => this.wake(120));
    on('popstate', () => requestAnimationFrame(() => { this.turn = { az: 0, el: 0 }; this.aim(); }));
  }
  private pick(e: PointerEvent) {
    const box = this.canvas.getBoundingClientRect();
    this.ray.setFromCamera(new Vector2(((e.clientX - box.x) / box.width) * 2 - 1, 1 - ((e.clientY - box.y) / box.height) * 2), this.camera);
    let hit: Object3D | null = this.ray.intersectObjects([...this.places.values()].map(p => p.group), true)[0]?.object ?? null;
    while (hit && !hit.userData.key) hit = hit.parent;
    return (hit?.userData.key as string | undefined) ?? '';
  }
  private hover(key: string) {
    if (key === this.hovered) return;
    this.hovered = key;
    for (const [k, p] of this.places) p.label.classList.toggle('near', k === key);
    this.host.classList.toggle('points', !!this.places.get(key)?.pile.to);
    this.wake(400);
  }

  // ---- Drawing, and only when something moves ----
  wake(ms: number) {
    // Where a frame is expensive, one says it all.
    this.awake = Math.max(this.awake, performance.now() + (this.slow ? 0 : ms));
    if (this.frame || this.pause) return;
    const begin = () => { this.pause = 0; this.last = performance.now(); this.before = 0; this.frame = requestAnimationFrame(this.tick); };
    // Several changes in a row become one picture, and the page has the time in between.
    const wait = this.rest - performance.now();
    if (this.slow && wait > 0) this.pause = window.setTimeout(begin, wait); else begin();
  }
  private tick = (now: number) => {
    this.frame = 0;
    if (document.hidden) return;
    this.pace(now);
    this.draw(now);
    this.rest = performance.now() + 500;
    if (now < this.awake) this.frame = requestAnimationFrame(this.tick); else this.awake = 0;
  };

  /** Coins that take ten seconds to arrive show the wrong amount for ten seconds, and keep the computer from its work. */
  private pace(now: number) {
    const gap = now - this.before, rested = this.before === 0;
    this.before = now;
    // The first frames prepare everything and are slow everywhere.
    if (this.slow || rested || ++this.frames < 4) return;
    this.late = gap > 110 ? this.late + 1 : 0;
    if (this.late < 3) return;
    this.slow = true; this.flights = []; this.awake = 0;
    this.renderer.setPixelRatio(1); this.renderer.setSize(this.host.clientWidth, this.host.clientHeight, false);
  }

  private draw(now: number) {
    if (!this.stage || !this.canvas.width || this.bare) return;
    // On a busy computer a frame can carry a time from before wake() was called. Time that runs backwards would throw every amount and the camera to the wrong side.
    const dt = this.calm ? 10 : clamp((now - this.last) / 1000, 0, 0.1), jump = this.calm || !this.placed;
    this.last = now;
    const to = (a: number, b: number, speed: number) => (jump ? b : damp(a, b, speed, dt));
    // The first look comes from further away and settles.
    if (!this.placed) { this.view = { ...this.want }; this.placed = true; if (!this.calm) { this.view.d *= 1.35; this.view.az -= 0.55; } }
    else for (const k of Object.keys(this.view) as (keyof typeof this.view)[]) this.view[k] = to(this.view[k], this.want[k], 3.2);
    const v = this.view, az = v.az + this.turn.az + this.lean.x * 0.1, el = clamp(v.el + this.turn.el + this.lean.y * 0.05, 0.34, 1.3);
    const w = this.host.clientWidth, h = this.host.clientHeight;
    this.camera.aspect = w / h;
    this.camera.position.set(v.x + Math.sin(az) * Math.cos(el) * v.d, v.y + Math.sin(el) * v.d, v.z + Math.cos(az) * Math.cos(el) * v.d);
    this.camera.lookAt(v.x, v.y, v.z);
    this.camera.near = Math.max(1, v.d - 40); this.camera.far = v.d + 60;
    this.camera.setViewOffset(w, h, v.cx, v.cy, w, h);

    this.night = to(this.night, this.wantNight, 3); this.dim = to(this.dim, this.wantDim, 4); this.tilt = to(this.tilt, this.wantTilt, 2.5);
    this.land.rotation.z = this.tilt;
    const n = this.night;
    this.scene.environmentIntensity = lerp(0.62, 0.16, n) * this.dim;
    this.sun.color.copy(mix('#fff4e2', '#a9c4ff', n)); this.sun.intensity = lerp(2.5, 0.5, n) * this.dim;
    this.sky.color.copy(mix('#ffffff', '#7d95d6', n)); this.sky.groundColor.copy(mix('#e6dccb', '#20222e', n)); this.sky.intensity = lerp(1.15, this.lit ? 0.6 : 0.95, n) * this.dim * (this.light ? 1.9 : 1); // stands in for the reflections it does without
    this.fog.color.copy(mix('#f3f6fb', '#0b0d13', n)); this.fog.near = v.d + 14; this.fog.far = v.d + 95;
    for (const t of this.tints) t.material.color.copy(mix(t.day, t.night, n));
    lightUp(n * this.dim);
    this.renderer.toneMappingExposure = lerp(1.0, 1.2, n);
    for (const m of this.halos) m.opacity = 0.5 * n * this.dim;
    this.pools.opacity = (this.lit ? 0.14 : 0.42) * n * this.dim;
    for (const l of this.glows) { const p = l.userData.place as Place | undefined; l.intensity = p ? (id(p.pile) === this.hovered ? 42 : 22) * n * this.dim : 0; }
    this.scene.updateMatrixWorld();

    let busy = this.flights.length > 0;
    for (const p of this.places.values()) {
      const waiting = this.flights.some(f => f.to === p.tray);
      if (this.calm) p.shown = p.pile.minor;
      else if (!waiting || p.pile.minor < p.shown) p.shown = Math.abs(p.pile.minor - p.shown) < this.unit * 0.02 ? p.pile.minor : damp(p.shown, p.pile.minor, 4.5, dt);
      if (p.shown !== p.pile.minor) busy = true;
      const grow = id(p.pile) === this.hovered ? 1.07 : 1;
      if (Math.abs(p.grow - grow) > 0.002) { p.grow = this.calm ? grow : damp(p.grow, grow, 12, dt); p.group.scale.setScalar(p.grow); busy = true; }
    }
    this.lay(now);
    this.renderer.render(this.scene, this.camera);
    this.name(w, h);
    if (busy) this.awake = Math.max(this.awake, now + 300);
  }

  /** Puts every coin where it lies or flies. */
  private lay(now: number) {
    const m = new Matrix4(), q = new Quaternion(), size = new Vector3(1, 1, 1), at = new Vector3(), count = { hold: 0, owe: 0 };
    const put = (side: 'hold' | 'owe', x: number, y: number, z: number, thick = 1) => { if (count[side] < MAX_COINS) this.coins[side].setMatrixAt(count[side]++, m.compose(at.set(x, y, z), q, size.set(1, thick, 1))); };
    for (const p of this.places.values()) {
      // A merchant who owes us stands with blue coins: they are ours.
      const mango = isMango(p.pile) === p.shown >= 0;
      const n = Math.abs(p.shown) / this.unit;
      for (let i = 0; i < n && i < 7 * HIGH; i++) {
        const [sx, sz] = spots[Math.floor(i / HIGH)]!, thick = Math.min(1, Math.max(0.12, n - i));
        // Nobody stacks coins perfectly straight.
        put(mango ? 'owe' : 'hold', p.tray.x + sx + Math.sin(i * 12.9) * 0.025, p.tray.y + (i % HIGH) * COIN.h, p.tray.z + sz + Math.cos(i * 7.7) * 0.025, thick);
      }
    }
    this.flights = this.flights.filter(f => now < f.start + f.length);
    for (const f of this.flights) {
      const t = (now - f.start) / f.length;
      if (t < 0) continue;
      const e = t * t * (3 - 2 * t);
      q.setFromAxisAngle(turnAxis, t * Math.PI * 4);
      put(f.mango ? 'owe' : 'hold', lerp(f.from.x, f.to.x, e), lerp(f.from.y, f.to.y, e) + Math.sin(e * Math.PI) * f.lift + 0.3, lerp(f.from.z, f.to.z, e));
      q.identity();
    }
    for (const side of ['hold', 'owe'] as const) { this.coins[side].count = count[side]; this.coins[side].instanceMatrix.needsUpdate = true; }
    this.renderer.shadowMap.needsUpdate = true;
    // What was drawn, in words. A picture of money on the wrong side is a wrong statement, so the browser tests read this.
    const drawn = `${count.hold} held, ${count.owe} owed`;
    if (this.host.dataset.coins !== drawn) this.host.dataset.coins = drawn;
  }

  /** Which part of a sign hangs left of the point it belongs to. On a phone the signs spread away from the line. */
  private hang(side: number) { return this.tight ? (side < 0 ? 0.8 : this.plan?.many ? 0.45 : 0.2) : 0.5; }
  private name(w: number, h: number) {
    const p = new Vector3(), signs: { label: HTMLElement; x: number; y: number; w: number; h: number }[] = [];
    for (const place of this.places.values()) {
      // The sign says how much, so it stands over the coins and leaves the building free.
      const high = Math.min(HIGH, Math.ceil(Math.abs(place.shown) / this.unit)) * COIN.h, side = place.tray.x < 0 ? -1 : 1;
      p.set(high ? place.tray.x + side * 0.5 : place.at.x, high ? place.tray.y + high + 0.45 : place.top + 0.3, high ? place.tray.z : place.at.z).applyMatrix4(this.land.matrixWorld).project(this.camera);
      signs.push({ label: place.label, x: (p.x + 1) / 2 * w - place.sign.w * this.hang(side), y: (1 - p.y) / 2 * h - 6 - place.sign.h, ...place.sign });
    }
    // Signs that meet make room for each other, along the shorter way.
    const seen = signs.filter(s => s.w && !s.label.classList.contains('away'));
    for (let round = 0; round < 4; round++) for (const [i, a] of seen.entries()) for (const b of seen.slice(i + 1)) {
      const dx = (a.w + b.w) / 2 + 4 - Math.abs(a.x + a.w / 2 - b.x - b.w / 2), dy = (a.h + b.h) / 2 + 4 - Math.abs(a.y + a.h / 2 - b.y - b.h / 2);
      if (dx <= 0 || dy <= 0) continue;
      if (dx < dy) { const s = a.x + a.w / 2 < b.x + b.w / 2 ? -dx / 2 : dx / 2; a.x += s; b.x -= s; } else { const s = a.y + a.h / 2 < b.y + b.h / 2 ? -dy / 2 : dy / 2; a.y += s; b.y -= s; }
    }
    for (const s of signs) s.label.style.transform = `translate(${s.x.toFixed(1)}px, ${s.y.toFixed(1)}px)`;
  }

  dispose() {
    cancelAnimationFrame(this.frame); clearTimeout(this.pause); this.frame = -1;
    this.stop.forEach(f => f()); this.watcher.disconnect();
    this.scene.traverse(o => { if (o instanceof Mesh || o instanceof Points) o.geometry.dispose(); });
    this.places.forEach(p => p.label.remove());
    this.scene.environment?.dispose();
    this.renderer.dispose();
  }
}

/** A flat stone with round corners, lying on the ground. */
function tile(w: number, d: number, r = 0.9, h = 0.1, bevel = 0.04) {
  const s = new Shape(), a = w / 2 - bevel, b = d / 2 - bevel;
  s.moveTo(-a + r, -b).lineTo(a - r, -b).quadraticCurveTo(a, -b, a, -b + r).lineTo(a, b - r).quadraticCurveTo(a, b, a - r, b).lineTo(-a + r, b).quadraticCurveTo(-a, b, -a, b - r).lineTo(-a, -b + r).quadraticCurveTo(-a, -b, -a + r, -b);
  return new ExtrudeGeometry(s, { depth: h, bevelEnabled: true, bevelSize: bevel, bevelThickness: bevel, bevelSegments: 3, curveSegments: 12 }).rotateX(-Math.PI / 2);
}
const turnAxis = new Vector3(1, 0, 0.35).normalize();
const a = new Color(), b = new Color();
const mix = (day: string, night: string, n: number) => a.set(day).lerp(b.set(night), n);
const bulbs = new LatheGeometry([[0, -0.07], [0.05, -0.05], [0.07, 0], [0.05, 0.05], [0, 0.07]].map(([x, y]) => new Vector2(x, y)), 10);
const poleShape = (h: number) => new LatheGeometry([[0.09, 0], [0.05, 0.2], [0.04, h], [0, h]].map(([x, y]) => new Vector2(x, y)), 10);
let spot: ReturnType<typeof drawn> | undefined;
const soft = () => (spot ??= drawn(64, 64, g => { const r = g.createRadialGradient(32, 32, 0, 32, 32, 32); r.addColorStop(0, 'rgba(255,255,255,.9)'); r.addColorStop(0.25, 'rgba(255,255,255,.35)'); r.addColorStop(1, 'rgba(255,255,255,0)'); g.fillStyle = r; g.fillRect(0, 0, 64, 64); }));
const poolShape = new PlaneGeometry(6.4, 4.4).rotateX(-Math.PI / 2);
const empty = (g: Group) => g.traverse(o => { if (o instanceof Mesh) o.geometry.dispose(); });
/** A piece of land with round corners. */
function patch(w: number, d: number, r = 0.8) {
  const s = new Shape(), a = w / 2, b = d / 2;
  s.moveTo(-a + r, -b).lineTo(a - r, -b).quadraticCurveTo(a, -b, a, -b + r).lineTo(a, b - r).quadraticCurveTo(a, b, a - r, b).lineTo(-a + r, b).quadraticCurveTo(-a, b, -a, b - r).lineTo(-a, -b + r).quadraticCurveTo(-a, -b, -a + r, -b);
  return new ShapeGeometry(s, 5).rotateX(-Math.PI / 2);
}
/** A lane that lies on the ground along these points. */
function strip(points: Vector3[], width: number) {
  const g = new PlaneGeometry(1, 1, 1, points.length - 1), at = g.getAttribute('position'), up = g.getAttribute('normal');
  points.forEach((p, i) => {
    const along = new Vector3().subVectors(points[Math.min(i + 1, points.length - 1)]!, points[Math.max(i - 1, 0)]!).setY(0).normalize();
    for (const s of [0, 1]) { const n = i * 2 + s, o = (s - 0.5) * width; at.setXYZ(n, p.x - along.z * o, p.y, p.z + along.x * o); up.setXYZ(n, 0, 1, 0); }
  });
  return g;
}

type Corner = [x: number, y: number, z: number, before: number, after: number, above: number];
/** Where the camera has to look, and from how far away, so that all these points and the room their signs need (in pixels) lie inside the free part of the page. */
function frame(points: Corner[], az: number, el: number, region: { w: number; h: number }, height: number, least: number) {
  const right = new Vector3(Math.cos(az), 0, -Math.sin(az)), back = new Vector3(Math.sin(az) * Math.cos(el), Math.sin(el), Math.cos(az) * Math.cos(el)), up = new Vector3().crossVectors(back, right), p = new Vector3();
  const lens = height / (2 * Math.tan(FOV * Math.PI / 360)), y = 0.6;
  let x = 0, z = 0, d = 60;
  for (let i = 0; i < 12; i++) {
    let l = Infinity, r = -Infinity, t = -Infinity, b = Infinity;
    for (const [px, py, pz, before, after, above] of points) {
      p.set(px - x, py - y, pz - z);
      const k = lens / Math.max(1, d - p.dot(back)), h = p.dot(right) * k, v = p.dot(up) * k;
      l = Math.min(l, h - before); r = Math.max(r, h + after); b = Math.min(b, v); t = Math.max(t, v + above);
    }
    const dx = (l + r) / 2 * d / lens, dy = (t + b) / 2 * d / lens / Math.sin(el);
    x += Math.cos(az) * dx - Math.sin(az) * dy; z += -Math.sin(az) * dx - Math.cos(az) * dy;
    d = clamp(d * clamp(Math.max((r - l) / region.w, (t - b) / region.h), 0.5, 2), 12, 400);
  }
  return { x, y, z, d: Math.max(d, least * lens / region.w) };
}
