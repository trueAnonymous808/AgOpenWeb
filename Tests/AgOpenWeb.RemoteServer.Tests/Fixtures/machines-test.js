// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Runs js/machines.js (its path is the argument) under node on a canvas that only remembers what was painted, and writes
// what it found as JSON: MachinesPageTests.
const fs = require('fs'), id = () => [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
const mul = (...m) => m.reduce((a, b) => a.map((_, i) => [0,1,2,3].reduce((s, k) => s + a[(i >> 2) * 4 + k] * b[k * 4 + i % 4], 0)));
let CK = { M44: { multiply: mul, translated: t => { const m = id(); m[3] = t[0]; m[7] = t[1]; m[11] = t[2]; return m; } }, Color: (...c) => c, BlendMode: {}, VertexMode: {},
  Paint: class { setAntiAlias() {} setAlphaf() {} setColor() {} setShader() {} }, Shader: { MakeLinearGradient: () => ({ delete() {} }) }, TileMode: {}, LTRBRect: (...r) => r,
  Path: { MakeFromCmds: c => (shadows.push(c), { delete() {} }) }, MakeVertices: (_, xy, t, rgb) => { if (broken) throw new Error('broken'); mesh = [xy, rgb]; return { delete() {} }; } };
let vw = 1280, vh = 800, pxPerM = 20, camE = 5, camN = 7, pitch = 1.1, mapIsDay = true, perspM = null, perspMInv = null, mesh, shadows = [], calls = [], broken = false;
let profiles = null; const tr = t => t, I18n = { text: t => t, language: 'en' }, document = { querySelectorAll: () => [] }, transport = { send() {} }, IntersectionObserver = class { observe() {} }, addEventListener = () => {}, cfgGet = () => '';
let config, tick, scene, pose, toolAt, SKP = { sectionFill: Array(6).fill({ getColor: () => new Float32Array([0, 1, 0, 1]) }) };
let buildScreenMatrix = () => {
  const d = vh / (2 * Math.tan(0.35) * pxPerM), f = 1 / Math.tan(0.35), c = Math.cos(-pitch), s = Math.sin(-pitch);
  return mul([vw / 2,0,0,vw / 2, 0,-vh / 2,0,vh / 2, 0,0,1,0, 0,0,0,1], [f * vh / vw,0,0,0, 0,f,0,0, 0,0,-1,-1, 0,0,-1,0], [1,0,0,0, 0,1,0,0, 0,0,1,-d, 0,0,0,1], [1,0,0,0, 0,c,-s,0, 0,s,c,0, 0,0,0,1]); };
const [, invert] = fs.readFileSync(process.argv[2], 'utf8') && [0, m => { const a = [0,1,2,3].map(r => [...m.slice(r * 4, r * 4 + 4), ...[0,1,2,3].map(c => +(c === r))]);
  for (let c = 0; c < 4; c++) { let p = c; for (let r = c; r < 4; r++) if (Math.abs(a[r][c]) > Math.abs(a[p][c])) p = r; [a[c], a[p]] = [a[p], a[c]]; const v = a[c][c]; a[c] = a[c].map(x => x / v);
    for (let r = 0; r < 4; r++) if (r !== c) { const f = a[r][c]; a[r] = a[r].map((x, i) => x - f * a[c][i]); } } return a.flatMap(r => r.slice(4)); }];
let pw = (e, n) => perspM[12] * (e - camE) + perspM[13] * (n - camN) + perspM[15];
let w2s = (e, n) => { const x = e - camE, y = n - camN, w = pw(e, n); return [(perspM[0] * x + perspM[1] * y + perspM[3]) / w, (perspM[4] * x + perspM[5] * y + perspM[7]) / w]; };
let s2w = () => ({ e: 5, n: 7 }), renderPose = () => pose, renderTool = () => toolAt;
const solid = { solid: 1, tool: 1 }, ScreenView = { opacity: part => solid[part], drawn: (part, canvas, draw) => { if (solid[part] < 1) calls.push(part); draw(); } }; // (js/screen-view.js: as solid as it is)
let [drawGroundTextureSk, drawTramLinesSk, drawHitchSk, toolFootprintSk, vehicleSk, svennArrowSk] = ['ground', 'tram', 'hitch', 'foot', 'vehicle', 'arrow'].map(n => () => { calls.push(n); });
const canvas = { getSaveCount: () => 1, restoreToCount() {}, drawPath() {}, drawRect() { calls.push('sky'); }, drawVertices() { calls.push('solid'); } };
eval(fs.readFileSync(process.argv[2], 'utf8').replace(/  return \{ choose, get implement\(\) \{ return looks\[1\]; \} \};\s*\}\)\(\);\s*$/, 'globalThis.made = { item, tree, ordered, tractor, harvester, articulated, selfSprayer, bar, wheel, tool, clear, MAKES, KINDS, looks: (v, t, type, front, own = []) => { profiles = { activeVehicle: v, activeTool: t }; config = { vehicle: { type, look: own[0] }, tool: { type: front ? 0 : 1, look: own[1] } }; choose(); return looks.join(); } }; })();'));
const draw = () => { calls = []; mesh = null; shadows = []; perspM = buildScreenMatrix(); perspMInv = invert(perspM); drawTramLinesSk(canvas); drawHitchSk(canvas); toolFootprintSk(canvas); vehicleSk(canvas, pose); svennArrowSk(canvas, pose); return calls.join(); };
const set = (type, mount, h) => { pose = { e: 5, n: 7, heading: h }; config = { vehicle: { type, trackWidth: 1.9, wheelbase: 2.7 }, tool: { type: mount } };
  const d = mount ? -5 : 5; toolAt = { e: 5 + Math.sin(h) * d, n: 7 + Math.cos(h) * d, heading: h }; tick = { vehicleSteerAngle: 12, hitchE: 5 - Math.sin(h), hitchN: 7 - Math.cos(h), sections: [1, 2, 0, 5] };
  scene = { toolSections: [0, 1, 2, 3].map(i => ({ left: i - 2, right: i - 1 })) }; };
const bad = [], ways = new Set(); let least = 1e9;
console.warn = (...a) => bad.push(a.join(' '));
for (let type = 0; type < 3; type++) for (let mount = 0; mount < 4; mount++) for (let h = 0; h < 6.3; h += 0.3) {
  set(type, mount, h); ways.add(draw());
  if (!mesh || !mesh[0].every(Number.isFinite) || mesh[0].length !== mesh[1].length * 2) { bad.push([type, mount, h].join()); continue; }
  least = Math.min(least, mesh[1].length / 3);
  // It stands where the flat picture lies: the middle of the machine is inside what is painted.
  const [x, y] = w2s(5, 7), xs = mesh[0].filter((_, i) => i % 2 === 0), ys = mesh[0].filter((_, i) => i % 2);
  if (!(Math.min(...xs) < x && Math.max(...xs) > x && Math.min(...ys) < y && Math.max(...ys) > y - 1)) bad.push('place ' + [type, mount, h]);
}
// Every side of a piece looks away from its middle: otherwise the far sides are painted in place of the near ones.
const inside = pieces => pieces.flatMap(p => p.parts || p).reduce((n, p) => n + p.faces.filter(f => { const [a, b] = f.at, d = f.at[f.at.length - 1], u = b.map((v, i) => v - a[i]), v = d.map((w, i) => w - a[i]), all = p.faces.flatMap(f => f.at);
  return [0, 1, 2].reduce((s, i) => s + (u[(i + 1) % 3] * v[(i + 2) % 3] - u[(i + 2) % 3] * v[(i + 1) % 3]) * (a[i] - all.reduce((t, q) => t + q[i], 0) / all.length), 0) <= 0; }).length, 0);
const BODIES = { tractor: [0], harvester: [1], articulated: [2], selfSprayer: [0, 'selfsprayer'] };      // the type of the vehicle, and its look
for (const name of Object.keys(BODIES)) for (const g of made[name](1.9, 2.7, 0.4, 0.3)) if (inside(g.pieces)) bad.push('inside out: ' + name);
for (const make of Object.keys(made.MAKES)) for (const name of Object.keys(BODIES)) for (const g of made[name](1.9, 2.7, 0, 0, made.MAKES[make])) if (inside(g.pieces)) bad.push('inside out: ' + make + ' ' + name);
// Pieces of more than six sides (with feet, or three beams) are no single block.
for (const kind of [...made.KINDS, 'boom']) for (let mount = 0; mount < 4; mount++) for (const [n, w] of [[1, 2.5], [6, 6], [64, 48]]) {
  const spans = Array.from({ length: n }, (_, i) => ({ left: -w / 2 + i * w / n, right: -w / 2 + (i + 1) * w / n })), green = Array(n).fill([0, 255, 0]); green[-1] = [9, 9, 9];
  const pieces = made.tool(mount, spans, green, [0, mount ? 5 : -2], [[-0.4, mount ? 5 : -2, 0.8], [0.4, mount ? 5 : -2, 0.8]], 0.3, kind), flat = pieces.flatMap(p => p.faces.flatMap(f => f.at.flat()));
  if (!flat.every(Number.isFinite) || inside(pieces.flatMap(p => p.parts || p).filter(p => !(p.bright && p.faces.length > 6)))) bad.push('tool: ' + [kind, mount, n]);
  if (pieces.length > 290) bad.push('too many pieces: ' + [kind, mount, n, pieces.length]);
  if (!pieces.some(p => p.bright && p.faces.some(f => f.colour === green[0]))) bad.push('no colour: ' + [kind, mount, n]);
}
for (const side of [1, -1]) if (inside(made.tool(1, [{ left: -1.2, right: 1.2 }], Object.assign([[0, 255, 0]], { [-1]: [9, 9, 9] }), [0, 5], [[-0.4, 5, 0.8], [0.4, 5, 0.8]], 0, 'plough', side))) bad.push('inside out: plough ' + side);
if (inside([made.bar([0, 0, 1], [1, 3, 1], 0.2, [0, 0, 0]), made.bar([0, 0, 1], [-2, -3, 1], 0.2, [0, 0, 0])])) bad.push('inside out: bar');
// No implement stands inside the machine, however short its length was given (that of the hitch alone, say), and one that is far enough away
// stays where it is; the feeder house of a combine goes up to its header.
const boxes = pieces => pieces.flatMap(p => p.parts || p).map(p => p.box), lap = (a, b) => [0, 2, 4].every(i => Math.min(a[i + 1], b[i + 1]) - Math.max(a[i], b[i]) > 0.02), bodies = {};
for (const [name, [type, look]] of Object.entries(BODIES)) for (const [tw, wb] of [[1.5, 2.2], [2.1, 3.2]]) for (const mount of [0, 1]) for (const kind of [...made.KINDS, 'boom']) for (const at of [1, 1.8, 9]) {
  const spans = [0, 1, 2, 3].map(i => ({ left: i - 2, right: i - 1 })), grey = { [-1]: [9, 9, 9] }, way = mount ? -1 : 1, y = way * (at + (mount ? 0 : wb * (type === 0))), more = made.clear(mount, type, look, tw, wb, spans, kind, 1, y);
  const held = boxes(made.tool(mount, spans, grey, [0, 0], [], 0, kind)).map(b => [b[0], b[1], b[2] + y + way * more, b[3] + y + way * more, b[4], b[5]]), body = bodies[name + wb] ||= boxes(made[name](tw, wb, 0, 0).flatMap(g => g.pieces));
  if (held.some(h => body.some(b => lap(h, b)))) bad.push('inside the machine: ' + [name, wb, mount, kind, at]);
  if (at === 9 && Math.abs(more) > (mount === 0 && ['header', 'corn'].includes(kind) ? 1 : 0)) bad.push('moved for nothing: ' + [name, mount, kind, more]);
}
for (const reach of [1.4, 2.5, 4]) if (!boxes(made.harvester(2.6, 3.7, 0, 0, made.MAKES.aog, reach).flatMap(g => g.pieces)).some(b => b[1] - b[0] > 0.8 && Math.abs(b[3] - reach) < 0.02 && b[2] < 1)) bad.push('the header hangs in the air: ' + reach);
// A pulled one stands on wheels of its own from the length on that a new one starts with (2.5 m); where a cart goes before it, the hopper is the cart's.
for (const kind of made.KINDS.filter(k => !['plough', 'rake', 'header', 'corn'].includes(k))) {
  const pulled = mount => boxes(made.tool(mount, [{ left: -2, right: 2 }], { [-1]: [9, 9, 9] }, [0, 2.5], [], 0, kind)), wheels = pulled(3).filter(b => b[4] < 0.05 && b[5] > 0.8 && b[1] - b[0] > 0.2 && b[1] - b[0] < 0.6);
  if (wheels.length < 2) bad.push('no wheels: ' + kind);
  if (['general', 'seeder', 'striptill', 'potato'].includes(kind) && !(Math.max(...pulled(2).map(b => b[2] > 0.3 ? b[5] : 0)) < 1.3)) bad.push('a second hopper: ' + kind);
}
// From wherever one looks, what is nearer is painted over what is farther: along sight lines from all round, the last side
// painted is the nearest one.
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const hit = (f, from, way) => {
  const n = [f.x, f.y, f.z], down = dot(n, way);
  if (down > -1e-3) return 0;                                                        // it looks away, or only its edge is seen
  const t = (f.k - dot(n, from)) / down, p = from.map((v, i) => v + way[i] * t);
  for (let i = 0; i < f.at.length; i++) {
    const a = f.at[i], b = f.at[(i + 1) % f.at.length], u = [0, 1, 2].map(k => b[k] - a[k]), v = p.map((c, k) => c - a[k]);
    if (dot(n, [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]]) < 0.004 * Math.hypot(...u)) return 0;
  }
  return t;
};
let sights = 0, wrong = 0; const wrongOf = {};
for (const name of Object.keys(BODIES)) for (const mount of [0, 1, 3]) for (const kind of name === 'selfSprayer' ? ['boom', 'sprayer', 'spreader', 'general'] : made.KINDS) {
  const end = mount ? -2 : 4.6, y = mount === 3 ? -7 : mount ? -2.4 : 5.4, green = Object.assign(Array(4).fill([0, 255, 0]), { [-1]: [9, 9, 9] });
  const held = made.tool(mount, [0, 1, 2, 3].map(i => ({ left: i - 2, right: i - 1 })), green, [0, end - y], [[-0.4, end - y, 0.8], [0.4, end - y, 0.8]], 0.3, kind);
  const all = [...made[name](1.9, 2.7, 0, 0.3).flatMap(g => g.pieces.map(p => made.item(p))), ...held.map(p => made.item(p, q => [q[0], q[1] + y, q[2]]))], tree = made.tree(all);
  for (let turn = 0.13; turn < 6.28; turn += 1.3) for (const high of [7, 20]) {
    const from = [Math.sin(turn) * 22, Math.cos(turn) * 22, high], painted = made.ordered(tree, from).flat().map(f => ({ ...f, at: f.at.map(p => p.slice(3)), k: dot([f.x, f.y, f.z], f.at[0].slice(3)) }));
    for (let i = 0; i < 24; i++) {
      const to = [Math.sin(i * 2.4) * (i % 5) * 0.45, y / 2 + (i / 23 - 0.5) * (Math.abs(y) + 6), 0.4 + (i % 7) * 0.32], long = Math.hypot(...to.map((v, k) => v - from[k])), way = to.map((v, k) => (v - from[k]) / long);
      let last = 0, near = 1e9;
      for (const f of painted) { const t = hit(f, from, way); if (t) { last = t; near = Math.min(near, t); } }
      if (last) { sights++; if (last > near + 0.02) { wrong++; const at = [name, mount, kind].join(' '); wrongOf[at] = (wrongOf[at] || 0) + 1; } }
    }
  }
}
if (sights < 10000 || wrong > sights * 0.002) bad.push(`painted over: ${wrong} of ${sights} ` + JSON.stringify(wrongOf).slice(0, 600));
// Going forward, the top of a wheel goes forward.
const top = way => made.wheel(0, 0, 1, 0.5, 0, way).faces[0].at[0][1];
if (!(top(0.1) > top(0))) bad.push('rolls backwards');
const names = [['Fendt 724', 'Kverneland plough'], ['John_Deere 6R', 'permetező 24m'], ['Kék New Holland', 'Vetogep 3m'], ['Piros', 'Szélesség 6'], ['Case IH Puma', 'Tárcsa'], ['Steyr', 'Gruber 3m'], ['Steyr', 'Műtrágyaszóró'], ['Steyr', 'Kukorica csőtörő adapter'], ['Steyr', 'Forgóborona 3m'], ['Steyr', 'Mélylazító'], ['Steyr', 'Kukorica vető'], ['Steyr', 'Szárzúzó']].map(n => made.looks(...n, 0, false));
names.push(made.looks('Claas Lexion', '6m', 1, true));
// A sprayer that drives by itself carries its boom; a combine is none, whatever its name.
names.push(made.looks('Hidas permetező', '24m', 0, false), made.looks('John Deere self-propelled sprayer', '36m', 0, false), made.looks('Claas hidas', '6m', 1, true));
// What is chosen goes before the name; one that is not known does not.
names.push(made.looks('Fendt 724', 'plough', 0, false, ['valtra', 'mower']), made.looks('Fendt 724', 'plough', 0, false, ['constructor', 'x']));
const out = { bad, names, makes: Object.keys(made.MAKES), kinds: made.KINDS, ways: [...ways], many: least > 100 };
pitch = 0; out.flat = draw(); pitch = 1.1;
// The implement can be seen through while the tractor is solid, solid or flat; both alike are one drawing.
set(0, 3, 1); solid.tool = 0.4; out.seen = draw(); solid.solid = 0.4; out.alike = draw(); solid.solid = 1;
config = { vehicle: { trackWidth: 0, wheelbase: 0 } }; out.seenFlat = draw(); solid.tool = 1; out.unknown = draw();
set(0, 3, 1); broken = true; draw(); broken = false; out.after = draw();
console.log(JSON.stringify(out));
