import {
  ACESFilmicToneMapping, AdditiveBlending, CatmullRomCurve3, Color, DirectionalLight, DoubleSide, ExtrudeGeometry, Fog, Group, HemisphereLight, InstancedMesh, LatheGeometry, MathUtils, Matrix4, Mesh, MeshBasicMaterial,
  MeshStandardMaterial, type Object3D, PCFShadowMap, PMREMGenerator, PerspectiveCamera, PointLight, Quaternion, Raycaster, Scene, Shape, Sprite, SpriteMaterial, Vector2, Vector3, WebGLRenderer, BufferGeometry, Float32BufferAttribute,
} from 'three';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import type { Pile, Stage } from '../stage';
import { building, heights, lampPost, tree } from './buildings';
import { drawn, lamp, lightUp, paint } from './kit';

const FOV = 24, MAX_COINS = 1400, COIN = { r: 0.36, h: 0.15 };
const still = matchMedia('(prefers-reduced-motion: reduce)');
const { damp, clamp, lerp } = MathUtils;

/** What we hold stands left of the centre line, what we owe stands right of it. The coins lie between a building and the line, so the line has the whole balance on its two sides. */
const lot = (row: number, rows: number, mango: boolean): [x: number, z: number, turn: number] => { const step = Math.min(mango ? 4.5 : 6.6, 13.5 / Math.max(1, rows - 1)); return [mango ? 5.3 : -5.4, (row - (rows - 1) / 2) * step - 0.3, mango ? -0.16 : 0.16]; };
const order: Pile['kind'][] = ['provider', 'bank', 'merchant', 'fees'];
const isMango = (p: Pile) => p.kind === 'fees' || p.kind === 'merchant';

interface Place { pile: Pile; group: Group; tray: Vector3; at: Vector3; shown: number; glow: PointLight; label: HTMLElement }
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
  private island = new Group();
  private places = new Map<string, Place>();
  private coins: Record<'hold' | 'owe', InstancedMesh>;
  private flights: Flight[] = [];
  private unit = 1;
  private fog = new Fog('#0b2c3a', 60, 130);
  private sun = new DirectionalLight('#fff', 1);
  private sky = new HemisphereLight('#fff', '#fff', 1);
  private halos: Sprite[] = [];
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
  private slow = false; private late = 0; private frames = 0; private before = 0;
  /** Show how things are and skip how they got there. */
  private get calm() { return still.matches || this.slow; }
  private ray = new Raycaster();
  private hovered = '';
  private stop: (() => void)[] = [];
  private watched: Element | null = null;
  private watcher = new ResizeObserver(() => this.aim());

  constructor(private host: HTMLElement, private canvas: HTMLCanvasElement, context: WebGL2RenderingContext, private open: (to: string) => void) {
    this.renderer = new WebGLRenderer({ canvas, context, alpha: true });
    this.renderer.setClearAlpha(0);
    this.renderer.toneMapping = ACESFilmicToneMapping;
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = PCFShadowMap;
    this.renderer.shadowMap.autoUpdate = false;
    const pmrem = new PMREMGenerator(this.renderer), room = new RoomEnvironment();
    this.scene.environment = pmrem.fromScene(room, 0.04).texture;
    room.dispose(); pmrem.dispose();
    this.scene.fog = this.fog;
    this.sun.position.set(-9, 17, 9);
    this.sun.castShadow = true;
    this.sun.shadow.mapSize.set(2048, 2048);
    this.sun.shadow.normalBias = 0.04; this.sun.shadow.radius = 3;
    Object.assign(this.sun.shadow.camera, { left: -14, right: 14, top: 13, bottom: -13, near: 1, far: 48 });
    this.scene.add(this.island, this.sun, this.sky);
    this.ground();
    const edge = 0.035, coin = new LatheGeometry([[0, 0], [COIN.r * 0.72, 0], [COIN.r * 0.76, edge * 0.7], [COIN.r - edge, 0], [COIN.r, edge], [COIN.r, COIN.h - edge], [COIN.r - edge, COIN.h], [COIN.r * 0.76, COIN.h - edge * 0.7], [COIN.r * 0.72, COIN.h - edge * 0.4], [0, COIN.h - edge * 0.4]].map(([x, y]) => new Vector2(x, y)), 28);
    const make = (color: string, glow: string) => {
      const m = new InstancedMesh(coin, new MeshStandardMaterial({ color, roughness: 0.32, metalness: 0.55, emissive: glow, emissiveIntensity: 0.32 }), MAX_COINS); m.castShadow = m.receiveShadow = true; m.count = 0; m.frustumCulled = false; this.island.add(m); return m; };
    this.coins = { hold: make('#4fb4ff', '#0d5fa8'), owe: make('#ffbe3d', '#a35d00') };
    this.listen();
  }

  // ---- The ground everything stands on ----
  private ground() {
    const slab = (w: number, d: number, r: number, h: number, color: string, y: number, x = 0, z = 0, bevel = 0.12) => {
      const s = new Shape(), a = w / 2, b = d / 2;
      s.moveTo(-a + r, -b).lineTo(a - r, -b).quadraticCurveTo(a, -b, a, -b + r).lineTo(a, b - r).quadraticCurveTo(a, b, a - r, b).lineTo(-a + r, b).quadraticCurveTo(-a, b, -a, b - r).lineTo(-a, -b + r).quadraticCurveTo(-a, -b, -a + r, -b);
      const g = new ExtrudeGeometry(s, { depth: h, bevelEnabled: true, bevelSize: bevel, bevelThickness: bevel, bevelSegments: 4, curveSegments: 14 });
      const m = new Mesh(g, paint(color, 0.9));
      m.rotation.x = -Math.PI / 2; m.position.set(x, y - h - bevel, z); m.receiveShadow = m.castShadow = true;
      this.island.add(m);
    };
    slab(18.6, 20.4, 3.2, 0.7, '#2f7f86', 0);
    slab(17.4, 19.2, 2.8, 0.9, '#1c5562', -0.85);
    slab(14.8, 16.6, 2.6, 0.7, '#123f4d', -1.95);
    // Two squares, one for each side of the books, and the line between them.
    slab(7.7, 17.6, 1.7, 0.06, '#5b96b0', 0.1, -4.35, 0, 0.05);
    slab(7.7, 17.6, 1.7, 0.06, '#c2b081', 0.1, 4.35, 0, 0.05);
    const line = new Mesh(new ExtrudeGeometry(new Shape().moveTo(-0.09, -9.3).lineTo(0.09, -9.3).lineTo(0.09, 9.3).lineTo(-0.09, 9.3), { depth: 0.08, bevelEnabled: false }), lamp('#fff3d6', 1.7));
    line.rotation.x = -Math.PI / 2; line.position.y = 0.04;
    this.island.add(line);
    for (const [x, z, s] of [[-7.6, -7.9, 1.15], [-7.3, 7.6, 1.05], [-3.6, 8.2, 0.8], [7.9, -8.3, 1.0], [-8.0, -0.9, 0.9], [7.6, 8.5, 0.85], [-3.4, -8.3, 0.85]] as const) { const t = tree(s); t.position.set(x, 0.1, z); this.island.add(t); }
    for (const [x, z] of [[-3.7, 6.2], [-7.6, 4.9], [-3.2, -1.1], [-7.5, -5.4], [3.0, 8.6]] as const) { const p = lampPost(); p.position.set(x, 0.1, z); this.island.add(p); this.halo(p, 0, 1.95, 0, 3, '#ffd58a'); }
    // Strings of lights over the market side.
    for (const [a, b] of [[new Vector3(0.6, 4.3, -8.6), new Vector3(8.1, 4.8, -7.4)], [new Vector3(8.1, 4.8, -7.4), new Vector3(8.3, 4.6, 0.4)], [new Vector3(8.3, 4.6, 0.4), new Vector3(8.0, 4.4, 7.6)]] as const) {
      const curve = new CatmullRomCurve3([a, a.clone().lerp(b, 0.5).setY(3.3), b]);
      for (let i = 1; i < 15; i++) { const p = curve.getPoint(i / 15), bulb = new Mesh(bulbs, lamp('#ffe3ad', 3)); bulb.position.copy(p); this.island.add(bulb); if (i % 2) this.halo(this.island, p.x, p.y, p.z, 0.9, '#ffd58a'); }
      const wire = new Mesh(ribbon(curve.getPoints(24), 0.03), new MeshBasicMaterial({ color: '#1b4654', side: DoubleSide })); this.island.add(wire);
    }
    for (const [x, z, h] of [[0.6, -8.6, 4.3], [8.1, -7.4, 4.8], [8.3, 0.4, 4.6], [8.0, 7.6, 4.4]] as const) { const pole = new Mesh(poleShape(h), paint('#12313d', 0.5)); pole.position.set(x, 0.1, z); pole.castShadow = true; this.island.add(pole); }
  }
  private halo(parent: Object3D, x: number, y: number, z: number, size: number, color: string) {
    const s = new Sprite(new SpriteMaterial({ map: soft(), color, blending: AdditiveBlending, depthWrite: false, transparent: true, opacity: 0.4, fog: false }));
    s.position.set(x, y, z); s.scale.setScalar(size); parent.add(s); this.halos.push(s);
  }

  // ---- What the console says ----
  update(stage: Stage) {
    const first = !this.stage, same = this.stage?.about === stage.about, pointed = this.stage?.point ?? '';
    this.stage = stage;
    this.wantNight = stage.night ? 1 : 0;
    this.wantTilt = stage.books === 'left' ? 0.12 : stage.books === 'right' ? -0.12 : 0;
    this.wantDim = stage.books === 'unknown' ? 0.35 : 1;
    if (first) { this.night = this.wantNight; }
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
    for (const [key, p] of this.places) if (!keep.has(key)) { this.island.remove(p.group); p.group.traverse(o => o instanceof Mesh && o.geometry.dispose()); p.label.remove(); this.places.delete(key); changed = true; }
    const before = new Map([...this.places].map(([k, p]) => [k, p.pile.minor]));
    const rows = { true: piles.filter(isMango), false: piles.filter(p => !isMango(p)) };
    for (const p of piles) {
      const mango = isMango(p), row = rows[`${mango}`], spot = lot(row.indexOf(p), row.length, mango), key = id(p);
      let place = this.places.get(key);
      if (!place) {
        const group = building(p), glow = new PointLight(p.kind === 'provider' ? '#8fd8ff' : '#ffb565', 0, 7, 1.7), label = document.createElement('div');
        glow.position.set(0, 2.0, 2.2); group.add(glow);
        group.userData.key = key;
        label.className = 'place'; label.append(document.createElement('strong'), document.createElement('span'));
        label.onclick = () => { const to = this.places.get(key)?.pile.to; if (to) this.open(to); };
        label.onpointerenter = () => this.hover(key); label.onpointerleave = () => this.hover('');
        this.host.append(label);
        this.island.add(group);
        place = { pile: p, group, tray: new Vector3(), at: new Vector3(), shown: 0, glow, label };
        this.places.set(key, place);
        changed = true;
      }
      place.pile = p;
      place.group.position.set(spot[0], 0.16, spot[1]); place.group.rotation.y = spot[2];
      place.at.set(spot[0], 0, spot[1]);
      place.tray.set(mango ? 1.75 : -1.75, 0.17, spot[1] + 0.75);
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
      const send = (from: Vector3, to: Vector3, minor: number) => { for (let i = 0, n = clamp(Math.round(minor / this.unit), 1, 14); i < n; i++) this.flights.push({ from, to, start: now + i * 85, length: 950, mango, lift: 1.4 + from.distanceTo(to) * 0.24 }); };
      const middle = (p: Place) => new Vector3(0, 0.2, p.tray.z);
      for (const c of come) for (const g of gone) { const n = Math.min(c.left, g.left); if (n > 0) { send(g.place.tray, c.place.tray, n); c.left -= n; g.left -= n; } }
      for (const c of come) if (c.left > 0) send(middle(c.place), c.place.tray, c.left);
      for (const g of gone) if (g.left > 0) send(g.place.tray, middle(g.place), g.left);
    }
    this.wake(3500);
  }

  // ---- Where to look from ----
  aim = () => {
    const box = this.canvas.getBoundingClientRect();
    const view = document.querySelector('[data-view]'), spot = view?.getBoundingClientRect();
    if (view !== this.watched) { this.watcher.disconnect(); if (view) this.watcher.observe(view); this.watched = view; }
    this.bare = !spot || spot.width === 0;
    this.host.classList.toggle('bare', this.bare);
    if (this.bare) return;
    // The band scrolls away with the page while the town stays, so its place is the one it has before scrolling. Next to the ledger it stays too.
    const sticky = !!document.querySelector('.board') && matchMedia('(min-width: 75.01rem)').matches;
    const region = { x: spot!.x, y: spot!.y + (sticky ? 0 : scrollY), w: spot!.width, h: spot!.height };
    const all = [...this.places.values()];
    const chosen = all.filter(p => this.stage?.focus.some(f => f === p.pile.key || f === `name-${p.pile.name.replaceAll(' ', '-')}`));
    const close = chosen.length > 0;
    const low = region.h / region.w < 0.62 || region.h < 220;
    const el = low ? (close ? 0.36 : 0.6) : close ? 0.62 : 0.94;
    let x = 0, z = 0, y = 0.8, wide = 22.8, tall = 23.5 * Math.sin(el) + 5 * Math.cos(el);
    // A band is too low for the whole town. It shows a slice of it, without signs.
    const slice = !close && low && region.h < 300;
    if (slice) { tall = 7.6; z = 1.5; }
    else if (low) tall *= 0.86;
    if (close) {
      const xs = chosen.map(p => p.at.x * 0.72), zs = chosen.map(p => p.at.z + 0.4), span = Math.max(Math.max(...xs) - Math.min(...xs), Math.max(...zs) - Math.min(...zs));
      x = (Math.min(...xs) + Math.max(...xs)) / 2; z = (Math.min(...zs) + Math.max(...zs)) / 2; y = low ? 2.1 : 1.7;
      wide = (low ? 7.4 : 11.5) + span; tall = (low ? 6.5 : 11) + span * 0.4;
    }
    const perUnit = Math.min(region.w / wide, region.h / tall);
    this.want = { x, y, z, az: close ? (x < 0 ? -0.55 : 0.5) : slice ? -0.5 : 0.32, el, d: box.height / (2 * perUnit * Math.tan(FOV * Math.PI / 360)), cx: box.width / 2 - (region.x + region.w / 2), cy: box.height / 2 - (region.y + region.h / 2) };
    this.host.dataset.close = String(close);
    for (const p of all) p.label.classList.toggle('away', slice || (close && !chosen.includes(p)));
    this.wake(1600);
  };

  private listen() {
    const on = <K extends keyof WindowEventMap>(name: K, f: (e: WindowEventMap[K]) => void, target: EventTarget = window) => { target.addEventListener(name, f as EventListener, { passive: true }); this.stop.push(() => target.removeEventListener(name, f as EventListener)); };
    const size = new ResizeObserver(() => { this.renderer.setPixelRatio(this.slow ? 1 : Math.min(devicePixelRatio, 1.75)); this.renderer.setSize(this.host.clientWidth, this.host.clientHeight, false); this.aim(); if (!this.awake) this.draw(performance.now()); });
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
    if (!this.frame) { this.last = performance.now(); this.before = 0; this.frame = requestAnimationFrame(this.tick); }
  }
  private tick = (now: number) => {
    this.frame = 0;
    if (document.hidden) return;
    this.pace(now);
    this.draw(now);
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
    const v = this.view, az = v.az + this.turn.az + this.lean.x * 0.1, el = clamp(v.el + this.turn.el + this.lean.y * 0.05, 0.12, 1.3);
    const w = this.host.clientWidth, h = this.host.clientHeight;
    this.camera.aspect = w / h;
    this.camera.position.set(v.x + Math.sin(az) * Math.cos(el) * v.d, v.y + Math.sin(el) * v.d, v.z + Math.cos(az) * Math.cos(el) * v.d);
    this.camera.lookAt(v.x, v.y, v.z);
    this.camera.near = Math.max(1, v.d - 40); this.camera.far = v.d + 60;
    this.camera.setViewOffset(w, h, v.cx, v.cy, w, h);

    this.night = to(this.night, this.wantNight, 3); this.dim = to(this.dim, this.wantDim, 4); this.tilt = to(this.tilt, this.wantTilt, 2.5);
    this.island.rotation.z = this.tilt;
    const n = this.night;
    this.scene.environmentIntensity = lerp(0.55, 0.13, n) * this.dim;
    this.sun.color.copy(mix('#fff1d6', '#9fd0ff', n)); this.sun.intensity = lerp(2.7, 0.55, n) * this.dim;
    this.sky.color.copy(mix('#dff4ff', '#4d9ab8', n)); this.sky.groundColor.copy(mix('#bfd8c8', '#123b4b', n)); this.sky.intensity = lerp(1.3, 0.62, n) * this.dim;
    this.fog.color.copy(mix('#cfe9ec', '#0b2c3a', n)); this.fog.near = v.d + 6; this.fog.far = v.d + 90;
    lightUp(n * this.dim);
    this.renderer.toneMappingExposure = lerp(1.0, 1.15, n);
    for (const s of this.halos) (s.material as SpriteMaterial).opacity = 0.5 * n * this.dim;
    this.scene.updateMatrixWorld();

    let busy = this.flights.length > 0;
    for (const p of this.places.values()) {
      const waiting = this.flights.some(f => f.to === p.tray);
      if (this.calm) p.shown = p.pile.minor;
      else if (!waiting || p.pile.minor < p.shown) p.shown = Math.abs(p.pile.minor - p.shown) < this.unit * 0.02 ? p.pile.minor : damp(p.shown, p.pile.minor, 4.5, dt);
      if (p.shown !== p.pile.minor) busy = true;
      p.glow.intensity = (id(p.pile) === this.hovered ? 62 : 34) * n * this.dim;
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

  private name(w: number, h: number) {
    const p = new Vector3();
    for (const place of this.places.values()) {
      p.set(place.at.x, heights[place.pile.kind] + 0.15, place.at.z).applyMatrix4(this.island.matrixWorld).project(this.camera);
      // On a narrow screen the signs of the two sides keep away from the line between them.
      const by = w > 700 ? -50 : isMango(place.pile) ? -36 : -64;
      place.label.style.transform = `translate(${by}%, -100%) translate(${((p.x + 1) / 2 * w).toFixed(1)}px, ${((1 - p.y) / 2 * h).toFixed(1)}px)`;
    }
  }

  dispose() {
    cancelAnimationFrame(this.frame); this.frame = -1;
    this.stop.forEach(f => f()); this.watcher.disconnect();
    this.scene.traverse(o => { if (o instanceof Mesh) o.geometry.dispose(); });
    this.places.forEach(p => p.label.remove());
    this.scene.environment?.dispose();
    this.renderer.dispose();
  }
}

const turnAxis = new Vector3(1, 0, 0.35).normalize();
const a = new Color(), b = new Color();
const mix = (day: string, night: string, n: number) => a.set(day).lerp(b.set(night), n);
const bulbs = new LatheGeometry([[0, -0.07], [0.05, -0.05], [0.07, 0], [0.05, 0.05], [0, 0.07]].map(([x, y]) => new Vector2(x, y)), 10);
const poleShape = (h: number) => new LatheGeometry([[0.09, 0], [0.05, 0.2], [0.04, h], [0, h]].map(([x, y]) => new Vector2(x, y)), 10);
let spot: ReturnType<typeof drawn> | undefined;
const soft = () => (spot ??= drawn(64, 64, g => { const r = g.createRadialGradient(32, 32, 0, 32, 32, 32); r.addColorStop(0, 'rgba(255,255,255,.9)'); r.addColorStop(0.25, 'rgba(255,255,255,.35)'); r.addColorStop(1, 'rgba(255,255,255,0)'); g.fillStyle = r; g.fillRect(0, 0, 64, 64); }));
function ribbon(points: Vector3[], width: number) {
  const at: number[] = [];
  for (let i = 0; i < points.length - 1; i++) { const p = points[i]!, n = points[i + 1]!; at.push(p.x, p.y, p.z, n.x, n.y, n.z, n.x, n.y + width, n.z, p.x, p.y, p.z, n.x, n.y + width, n.z, p.x, p.y + width, p.z); }
  return new BufferGeometry().setAttribute('position', new Float32BufferAttribute(at, 3));
}
