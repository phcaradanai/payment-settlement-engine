import { type BufferGeometry, CanvasTexture, Color, CylinderGeometry, Euler, Group, Matrix4, Mesh, MeshStandardMaterial, Quaternion, SRGBColorSpace, SphereGeometry, Vector3, type Material } from 'three';
import { RoundedBoxGeometry } from 'three/addons/geometries/RoundedBoxGeometry.js';
import { mergeGeometries } from 'three/addons/utils/BufferGeometryUtils.js';

/** Painted wood, stone and metal. One material per colour, shared by the whole town. */
const paints = new Map<string, MeshStandardMaterial>();
export function paint(color: string, roughness = 0.72, metalness = 0) {
  const key = `${color}/${roughness}/${metalness}`;
  let m = paints.get(key);
  if (!m) paints.set(key, (m = new MeshStandardMaterial({ color, roughness, metalness })));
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

/** Collects simple shapes and joins those of one colour, so that a building costs a handful of draw calls instead of a hundred. */
export class Kit {
  private parts = new Map<Material, BufferGeometry[]>();
  add(geometry: BufferGeometry, material: Material, x = 0, y = 0, z = 0, turn: [number, number, number] = [0, 0, 0], scale: [number, number, number] = [1, 1, 1]) {
    const g = geometry.index ? geometry.toNonIndexed() : geometry.clone();
    // A gable has edges. Without this its light would run around them as on a pipe.
    if (geometry instanceof CylinderGeometry && geometry.parameters.radialSegments === 3) g.computeVertexNormals();
    g.applyMatrix4(new Matrix4().compose(new Vector3(x, y, z), new Quaternion().setFromEuler(new Euler(...turn)), new Vector3(...scale)));
    const list = this.parts.get(material);
    if (list) list.push(g); else this.parts.set(material, [g]);
    return this;
  }
  /** `y` is where the box stands, not its middle. */
  box(material: Material, w: number, h: number, d: number, x: number, y: number, z: number, turn?: [number, number, number], radius = 0.06) {
    return this.add(new RoundedBoxGeometry(w, h, d, 3, Math.min(radius, w / 2.01, h / 2.01, d / 2.01)), material, x, y + h / 2, z, turn);
  }
  rod(material: Material, r: number, h: number, x: number, y: number, z: number, top = r, sides = 20) {
    return this.add(new CylinderGeometry(top, r, h, sides), material, x, y + h / 2, z);
  }
  ball(material: Material, r: number, x: number, y: number, z: number, scale: [number, number, number] = [1, 1, 1], turn?: [number, number, number]) {
    return this.add(new SphereGeometry(r, 18, 14), material, x, y, z, turn, scale);
  }
  build() {
    const group = new Group();
    for (const [material, list] of this.parts) {
      const mesh = new Mesh(mergeGeometries(list), material);
      mesh.castShadow = mesh.receiveShadow = true;
      list.forEach(g => g.dispose());
      group.add(mesh);
    }
    return group;
  }
}
