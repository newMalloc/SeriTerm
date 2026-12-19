import * as T from 'three';

const scene = new T.Scene();
const body = new T.Group();
scene.add(body);
const studio = new T.Scene();
studio.background = new T.Color(0x141a2c);
const camera = new T.PerspectiveCamera(31, 16 / 9, 0.1, 60);
const renderer = new T.WebGLRenderer({ alpha: true, antialias: true, preserveDrawingBuffer: true });
renderer.setSize(1920, 1080);
renderer.toneMapping = T.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.25;

// Reflect long studio softboxes in the metal, including the recessed contact surfaces.
function softbox(x, y, z, w, h, color, power) {
  const panel = new T.Mesh(new T.PlaneGeometry(w, h), new T.MeshBasicMaterial({
    color: new T.Color(color).multiplyScalar(power), side: T.DoubleSide
  }));
  panel.position.set(x, y, z);
  panel.lookAt(0, 0, 0);
  studio.add(panel);
}

softbox(0, 5, 2, 10, 2.4, 0xe4f2ff, 5);
softbox(-4, 1, 2, 1.4, 7, 0x68ffe7, 5);
softbox(4, 0, -2, 2, 7, 0x8571ff, 9);
softbox(-1, -4, -2, 10, 1.1, 0x159aff, 5);
softbox(3, -2, 4, 3, 1.5, 0xfff8ec, 3);
softbox(0, 2, -4, 10, 1, 0x29ffed, 10);
softbox(-3, 2, 5, 4, 1.8, 0xc3d4ff, 1.6);
const pmrem = new T.PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(studio).texture;
pmrem.dispose();

// Materials share the same lighting rig so highlights track the camera.
function metal(color, roughness, metalness = 0.95) {
  return new T.MeshStandardMaterial({ color, roughness, metalness });
}
const nickel = metal(0xc3ceda, 0.23);
const chrome = metal(0xe0eeff, 0.12);
chrome.side = T.DoubleSide;
const gold = metal(0xffac3d, 0.20);
const alloy = metal(0x455362, 0.30);
const graphite = metal(0x232c3b, 0.26, 0.75);
const rubber = metal(0x0e1320, 0.51, 0.15);
const insulator = metal(0x070c14, 0.40, 0.30);
const led = new T.MeshBasicMaterial({ color: 0x6dffdf, toneMapped: false });

// Local +Z points towards the pins. All dimensions are relative to the connector face.
function part(geo, mat, x, y, z) {
  const obj = new T.Mesh(geo, mat);
  obj.position.set(x, y, z);
  body.add(obj);
  return obj;
}

// Rounded trapezoids form the keyed shell. Use the same profile for its inner cutout.
function profile(w, h, r, slope = 0) {
  const path = new T.Shape();
  const x = w / 2, y = h / 2, b = x - slope;
  path.moveTo(-x + r, y);
  path.lineTo(x - r, y);
  path.quadraticCurveTo(x, y, x - r * slope / h, y - r);
  path.lineTo(b + r * slope / h, -y + r);
  path.quadraticCurveTo(b, -y, b - r, -y);
  path.lineTo(-b + r, -y);
  path.quadraticCurveTo(-b, -y, -b - r * slope / h, -y + r);
  path.lineTo(-x + r * slope / h, y - r);
  path.quadraticCurveTo(-x, y, -x + r, y);
  return path;
}

// Bevel widths are kept independent of depth for thin stamped parts.
function shell(shape, z, depth, bevel, mat) {
  return part(new T.ExtrudeGeometry(shape, {
    depth, bevelThickness: bevel, bevelSize: bevel, bevelSegments: 6, curveSegments: 16
  }), mat, 0, 0, z);
}

// Machine a part along the plug axis, optionally with a hexagonal cross-section.
function lathe(x, y, z, radius, length, mat, sides = 48) {
  const obj = part(new T.CylinderGeometry(radius, radius, length, sides), mat, x, y, z);
  obj.rotation.x = Math.PI / 2;
  return obj;
}

// The split housing and illuminated gasket extend into a ribbed cable boot.
shell(profile(4.86, 1.99, .27), -2.56, 2.24, .17, graphite);
shell(profile(4.98, 2.11, .31), -.64, .09, .033, rubber);
shell(profile(5.17, 2.30, .34), -.60, .035, .024, led);
shell(profile(4.96, 2.09, .31), -.49, .23, .066, alloy);
shell(profile(4.83, 1.96, .27), -.21, .09, .04, rubber);
shell(profile(4.77, 1.9, .24), -.10, .075, .024, nickel);
shell(profile(4.68, 1.81, .20), -.02, .026, .012, alloy);
shell(profile(3.32, 1.47, .27, .24), 0, .09, .04, nickel);
const wall = profile(3.19, 1.34, .28, .22);
wall.holes.push(profile(3.02, 1.17, .22, .20));
shell(wall, .11, .66, .031, chrome);
shell(profile(2.98, 1.13, .20, .20), .11, .13, .025, insulator);
lathe(0, 0, -2.88, .72, .43, alloy);
lathe(0, 0, -3.14, .61, .19, led);
lathe(0, 0, -3.69, .50, 1.18, rubber);
for (let i = 0; i < 6; i++) {
  lathe(0, 0, -3.22 - i * .19, .65 - i * .024, .13, graphite);
}
lathe(0, 0, -12, .40, 16, rubber);
for (const s of [-1, 1]) {
  const x = 1.994 * s;
  lathe(x, 0, .036, .31, .08, chrome);
  lathe(x, 0, .124, .255, .12, nickel, 6);
  lathe(x, 0, .205, .136, .09, graphite);
  for (let i = 0; i < 11; i++) lathe(x, 0, .27 + i * .04, .142, .026, nickel);
  lathe(x, 0, .691, .115, .022, alloy);
  lathe(x, 0, -3.10, .30, .96, alloy);
  for (let i = 0; i < 32; i++) {
    const a = i * Math.PI / 16;
    lathe(x + .30 * Math.cos(a), .30 * Math.sin(a), -3.10, .025, .85, graphite, 8);
  }
  for (let i = 0; i < 8; i++) {
    const groove = shell(profile(.056, 1.14, .028), -2.32 + .16 * i, .048, .012, rubber);
    groove.position.x = s * 2.586;
  }
}
for (const n of [5, 4]) {
  for (let i = 0; i < n; i++) {
    const x = (i - (n - 1) / 2) * .523, y = n === 5 ? .239 : -.239;
    lathe(x, y, .28, .143, .044, rubber);
    lathe(x, y, .308, .104, .052, gold);
    lathe(x, y, .50, .063, .42, gold);
    part(new T.SphereGeometry(.063, 24, 16), gold, x, y, .71);
  }
}

// An inlaid waveform spans the top of the enclosure.
const trace = [[-1.6,0],[-.91,0],[-.68,.21],[-.35,-.55],[.04,.57],[.36,-.20],[.52,0],[1.55,0]];
const wave = new T.CurvePath();
for (let i = 1; i < trace.length; i++) {
  wave.add(new T.LineCurve3(...trace.slice(i - 1, i + 1).map(([x,z]) => new T.Vector3(x,1.166,z))));
}
part(new T.TubeGeometry(wave, 140, .021, 12), led, 0, 0, -1.58);

// Frame offsets keep the lens centered on the plug during the macro push.
export function renderPlug(x, y, distance, pitch, yaw, roll) {
  camera.position.z = distance;
  camera.setViewOffset(1920, 1080, 960 - x, 540 - y, 1920, 1080);
  body.rotation.set(pitch, yaw, roll, 'ZYX');
  renderer.render(scene, camera);
  return renderer.domElement;
}
