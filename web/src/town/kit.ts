import { BufferAttribute, type BufferGeometry, CanvasTexture, Color, CylinderGeometry, Euler, Group, IcosahedronGeometry, Matrix4, Mesh, MeshStandardMaterial, Quaternion, SRGBColorSpace, SphereGeometry, Vector3, type Material } from 'three';
import { RoundedBoxGeometry } from 'three/addons/geometries/RoundedBoxGeometry.js';
import { mergeGeometries } from 'three/addons/utils/BufferGeometryUtils.js';

/** Painted wood, stone and metal. One material per colour, shared by the whole town. */
const paints = new Map<string, MeshStandardMaterial>(), painted = new Set<Material>();
export function paint(color: string, roughness = 0.72, metalness = 0) {
  const key = `${color}/${roughness}/${metalness}`;
  let m = paints.get(key);
  if (!m) { paints.set(key, (m = new MeshStandardMaterial({ color, roughness, metalness }))); painted.add(m); }
  return m;
}
/** Windows, lamps and screens. `night` is how bright they are after dark; by day they are almost off. */
const lights: { material: MeshStandardMaterial; night: number }[] = [];
const lamps = new Map<string, MeshStandardMaterial>();
export function lamp(color: string, night = 1.6, map?: CanvasTexture) {
  const key = `${color}/${night}`;
  let m = map ? undefined : lamps.get(key);
  if (!m) {
    m = new MeshStandardMaterial({ color: map ? '#000' : new Color(color).multiplyScalar(0.55), emissive: map ? '#fff' : color, roughness: 0.5, ...(map && { emissiveMap: map }) });
    lights.push({ material: m, night });
    if (!map) lamps.set(key, m);
  }
  return m;
}
export const lightUp = (night: number) => lights.forEach(l => { l.material.emissiveIntensity = l.night * (0.22 + 0.78 * night); });

export function drawn(width: number, height: number, draw: (g: CanvasRenderingContext2D) => void) {
  const canvas = document.createElement('canvas');
  canvas.width = width; canvas.height = height;
  draw(canvas.getContext('2d')!);
  const texture = new CanvasTexture(canvas);
  texture.colorSpace = SRGBColorSpace;
  texture.anisotropy = 4;
  return texture;
}

/** Painted things differ only in colour, so all of a building that shines alike is one mesh with the colour in its corners. */
const coats = new Map<string, MeshStandardMaterial>();
function coat(p: MeshStandardMaterial) {
  const [roughness, metalness] = p.metalness > 0.2 ? [0.32, 0.55] : p.roughness < 0.56 ? [0.45, 0] : [0.78, 0], key = `${roughness}/${metalness}`;
  let m = coats.get(key);
  if (!m) coats.set(key, (m = new MeshStandardMaterial({ roughness, metalness, vertexColors: true })));
  return m;
}

type Three = [number, number, number];
const round = [new IcosahedronGeometry(1, 1), new IcosahedronGeometry(1, 2)] as const;
/** Collects simple shapes and joins them, so that a building costs a handful of draw calls instead of a hundred. */
export class Kit {
  private parts = new Map<Material, BufferGeometry[]>();
  private frame = new Matrix4();
  add(geometry: BufferGeometry, material: Material, x = 0, y = 0, z = 0, turn: Three = [0, 0, 0], scale: Three = [1, 1, 1]) {
    const g = geometry.index ? geometry.toNonIndexed() : geometry.clone();
    // A gable has edges. Without this its light would run around them as on a pipe.
    if (geometry instanceof CylinderGeometry && geometry.parameters.radialSegments < 5) g.computeVertexNormals();
    g.applyMatrix4(new Matrix4().compose(new Vector3(x, y, z), new Quaternion().setFromEuler(new Euler(...turn)), new Vector3(...scale)).premultiply(this.frame));
    let into = material;
    if (painted.has(material)) {
      const { r, g: green, b } = (material as MeshStandardMaterial).color, n = g.getAttribute('position').count, colors = new Float32Array(n * 3);
      for (let i = 0; i < n; i++) colors.set([r, green, b], i * 3);
      g.setAttribute('color', new BufferAttribute(colors, 3));
      into = coat(material as MeshStandardMaterial);
    }
    const list = this.parts.get(into);
    if (list) list.push(g); else this.parts.set(into, [g]);
    return this;
  }
  /** Everything `draw` adds is moved, turned and scaled as one. */
  group(x: number, y: number, z: number, scale: number, turn: Three, draw: () => void) {
    const outer = this.frame;
    this.frame = outer.clone().multiply(new Matrix4().compose(new Vector3(x, y, z), new Quaternion().setFromEuler(new Euler(...turn)), new Vector3(scale, scale, scale)));
    draw();
    this.frame = outer;
    return this;
  }
  /** `y` is where the box stands, not its middle. */
  box(material: Material, w: number, h: number, d: number, x: number, y: number, z: number, turn?: Three, radius = 0.06) {
    const thin = Math.min(w, h, d);
    return this.add(new RoundedBoxGeometry(w, h, d, thin < 0.3 ? 1 : 2, Math.min(radius, thin / 2.01)), material, x, y + h / 2, z, turn);
  }
  rod(material: Material, r: number, h: number, x: number, y: number, z: number, top = r, sides = r > 0.3 ? 24 : 12) {
    return this.add(new CylinderGeometry(top, r, h, sides), material, x, y + h / 2, z);
  }
  ball(material: Material, r: number, x: number, y: number, z: number, scale: Three = [1, 1, 1], turn?: Three) {
    return this.add(r < 0.25 ? new SphereGeometry(r, 10, 8) : new SphereGeometry(r, 20, 14), material, x, y, z, turn, scale);
  }
  /** Leaves and fruit: a ball with few corners, because there are many of them. */
  puff(material: Material, r: number, x: number, y: number, z: number, scale: Three = [1, 1, 1], turn?: Three) {
    return this.add(round[r > 0.38 ? 1 : 0], material, x, y, z, turn, [scale[0] * r, scale[1] * r, scale[2] * r]);
  }
  build(shadows = true) {
    const group = new Group();
    for (const [material, list] of this.parts) {
      const mesh = new Mesh(mergeGeometries(list), material);
      mesh.receiveShadow = true;
      mesh.castShadow = shadows;
      list.forEach(g => g.dispose());
      group.add(mesh);
    }
    return group;
  }
}
