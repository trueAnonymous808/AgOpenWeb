// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// The tilted (3D) view with body: the machines stand on the field as solids with wheels, cab, implement and shadow
// instead of lying on it as flat pictures, they stand lower on the screen so that more is seen of what comes, and the
// field ends in a sky. Seen from straight above everything stays flat.
//
// The map is drawn by Skia, which knows no depth, so the order does it: a machine is made of convex pieces, and planes part
// them again and again until each is alone (`tree`). Of what a plane parts, that on the eye's side is painted later, so the
// order is right from every side; within a piece only the sides that face the eye are painted.
//
// It takes the place of the flat drawing's functions (js/projection.js, js/map-draw.js, js/map-layers.js); on any error the
// flat drawing goes on. The make and the kind of implement are the profiles' (vehicle.look, tool.look), or read from their
// names. The makes are shapes and colours only: nobody's sign.
let implementKind = () => 'general';   // what the implement does (js/ground-look.js)
const Machines = (() => {
  const FROM = 0.15, LOWER = 0.09, STEEPER = 70 / 65;       // radians of tilt; part of the height; 65° looks as 70°
  const LIGHT = [-0.42, -0.36, 0.83], SHADE = [0.5, 0.43];  // where the light comes from; where a shadow falls, for each metre of height
  const GREEN = [58, 146, 52], DARK = [44, 47, 51], TYRE = [34, 35, 37], LUG = [58, 59, 61], RIM = [214, 208, 190], ROOF = [226, 229, 226];
  const GLASS = [112, 156, 182], STEEL = [120, 126, 132], LAMP = [255, 244, 200], RED = [214, 40, 30], AMBER = [255, 150, 20], HOPPER = [58, 104, 164];
  // The usual colours and lines of each make; drawn here from simple shapes, without anybody's sign. nose: how
  // far the bonnet falls to the front; front: the front wheel against the rear one; low: the bonnet's height.
  const make = (body, rim, roof, more = {}) => ({ body, rim, roof, nose: 0.1, low: 1, front: 0.71, stripe: null, combine: body, ...more });
  const WHITE = [232, 233, 230], BLACK = [40, 42, 46], SILVER = [176, 180, 184], YELLOW = [255, 214, 0];
  const MAKES = {
    aog: make(GREEN, RIM, ROOF),
    case: make([186, 26, 34], SILVER, [186, 26, 34], { stripe: BLACK, nose: 0.05, low: 1.04 }),
    challenger: make([240, 178, 0], SILVER, [240, 178, 0], { stripe: BLACK, nose: 0.2 }),
    claas: make([184, 200, 30], WHITE, WHITE, { stripe: [205, 36, 40], nose: 0.24 }),
    deutz: make([104, 176, 44], SILVER, BLACK, { nose: 0.3, low: 0.96 }),
    fendt: make([70, 112, 58], [184, 32, 36], [128, 136, 130], { stripe: BLACK, nose: 0.26, low: 1.03 }),
    holder: make([232, 108, 26], WHITE, WHITE, { nose: 0.12, front: 0.95 }),
    jcb: make([250, 178, 22], WHITE, BLACK, { stripe: BLACK, nose: 0.34, front: 0.93 }),
    johndeere: make([48, 118, 40], YELLOW, [48, 118, 40], { stripe: YELLOW, nose: 0.18 }),
    kubota: make([238, 92, 30], SILVER, BLACK, { stripe: BLACK, nose: 0.3, low: 0.95 }),
    landini: make([18, 62, 142], SILVER, [18, 62, 142], { stripe: SILVER, nose: 0.2 }),
    massey: make([200, 26, 32], SILVER, [196, 199, 202], { stripe: [150, 154, 158], nose: 0.22 }),
    newholland: make([20, 82, 166], WHITE, WHITE, { nose: 0.32, combine: [250, 200, 20] }),
    same: make([208, 34, 38], WHITE, BLACK, { stripe: WHITE, nose: 0.28 }),
    steyr: make([204, 24, 44], WHITE, [204, 24, 44], { stripe: WHITE, nose: 0.06 }),
    ursus: make([188, 44, 40], YELLOW, WHITE, { nose: 0, low: 0.94 }),
    valtra: make([172, 26, 40], BLACK, BLACK, { stripe: SILVER, nose: 0.14, low: 1.02 }),
    selfsprayer: make([48, 118, 40], YELLOW, [48, 118, 40]) };      // no make, but a machine of its own kind (selfSprayer)
  const shade = (c, k) => c.map(v => v * k);
  const solid = () => pitch > FROM && !!perspM && !!perspMInv;
  // From straight above the picture is AgOpenGPS's own; another make is drawn with body there too, so that it can be told.
  const above = () => !!perspM && !!perspMInv && (config.look || looks)[0] !== 'aog';

  // ---- the camera ----
  const matrix = buildScreenMatrix, ground = drawGroundTextureSk, toWorld = s2w;
  buildScreenMatrix = () => {
    const was = pitch;
    pitch = was * STEEPER;
    try {
      const m = matrix();
      return m && was > 0 ? CK.M44.multiply(CK.M44.translated([0, vh * LOWER * Math.min(1, was / 1.1), 0]), m) : m;
    } finally { pitch = was; }
  };
  // The ground goes on to the horizon (it is drawn as far as the screen is wide, at least 300 m).
  drawGroundTextureSk = canvas => {
    const was = pxPerM;
    if (solid()) pxPerM = Math.min(was, Math.max(vw, vh) / 3000);
    try { ground(canvas); } finally { pxPerM = was; }
  };
  // A finger on the sky is on no place of the field.
  s2w = (x, y) => { const p = toWorld(x, y); return p && pw(p.e, p.n) > 0 ? p : null; };

  let skyPaint = null, skyKey = '', skyShader = null;
  function sky(canvas) {
    if (!solid()) return;
    const l = Math.hypot(perspM[12], perspM[13]); if (l < 1e-6) return;
    const e = perspM[12] / l, n = perspM[13] / l, horizon = (perspM[4] * e + perspM[5] * n) / l;
    const far = Math.max(300, 4 * vh / pxPerM), haze = w2s(camE + e * far, camN + n * far)[1];
    if (haze <= 0) return;
    const key = [Math.round(horizon * 2), Math.round(haze * 2), mapIsDay].join();
    if (key !== skyKey) {
      skyKey = key;
      if (!skyPaint) skyPaint = new CK.Paint();
      if (skyShader) skyShader.delete();
      const [high, low] = mapIsDay ? [[74, 136, 196], [206, 224, 236]] : [[6, 10, 20], [38, 48, 64]];
      const top = Math.min(0, horizon - 1), at = y => (y - top) / (haze - top);
      skyShader = CK.Shader.MakeLinearGradient([0, top], [0, haze], [CK.Color(...high, 1), CK.Color(...low, 1), CK.Color(...low, 0)], [0, at(horizon), 1], CK.TileMode.Clamp);
      skyPaint.setShader(skyShader);
    }
    canvas.drawRect(CK.LTRBRect(0, 0, vw, haze), skyPaint);
  }

  // ---- pieces: { box: [x0, x1, y0, y1, z0, z1], faces: [{ at: [points], colour, on: [{ at, colour }] }] } ----
  // x to the right, y forward, z up, in metres. The points of a face go round it against the clock, seen from outside.
  // A block from the rectangle `b` at the height z0 to the rectangle `t` at z1 (both x0, x1, y0, y1).
  function block(b, t, z0, z1, colour, marks = {}) {
    const p = [[b[0], b[2], z0], [b[1], b[2], z0], [b[1], b[3], z0], [b[0], b[3], z0], [t[0], t[2], z1], [t[1], t[2], z1], [t[1], t[3], z1 - (marks.fall || 0)], [t[0], t[3], z1 - (marks.fall || 0)]];
    const sides = { back: [0, 1, 5, 4], right: [1, 2, 6, 5], front: [2, 3, 7, 6], left: [3, 0, 4, 7], top: [4, 5, 6, 7], under: [3, 2, 1, 0] };
    const faces = Object.entries(sides).map(([side, q]) => {
      const at = q.map(i => p[i]), own = marks[side] || (side === 'left' || side === 'right' ? marks.side : null) || [];
      // A mark: [from, to] across and [from, to] up, as parts of the side.
      const on = own.map(([u0, u1, v0, v1, c]) => ({ colour: c, at: [[u0, v0], [u1, v0], [u1, v1], [u0, v1]].map(([u, v]) => mix(mix(at[0], at[1], u), mix(at[3], at[2], u), v)) }));
      return { at, colour: marks[side + 'Colour'] || colour, on };
    });
    return { box: [Math.min(b[0], t[0]), Math.max(b[1], t[1]), Math.min(b[2], t[2]), Math.max(b[3], t[3]), z0, z1], faces };
  }
  const mix = (a, b, u) => a.map((v, i) => v + (b[i] - v) * u);
  const box = (x0, x1, y0, y1, z0, z1, colour, marks) => block([x0, x1, y0, y1], [x0, x1, y0, y1], z0, z1, colour, marks);
  // A bar between two points, `w` wide and `high`.
  const bar = (p, q, w, colour, high = w) => { const z = (o, by) => [o[0], o[1], o[2] + by * high / 2]; return leaf(z(p, -1), z(q, -1), z(p, 1), z(q, 1), w, colour); };
  // A plate `w` thick that stands on the line p-q and ends above in the line r-s, which runs the same way.
  function leaf(p, q, r, s, w, colour, put = o => o) {
    const l = Math.hypot(q[0] - p[0], q[1] - p[1]) || 1, x = (q[1] - p[1]) / l * w / 2, y = -(q[0] - p[0]) / l * w / 2;
    const at = [[p, -1], [p, 1], [q, 1], [q, -1], [r, -1], [r, 1], [s, 1], [s, -1]].map(([o, k]) => put([o[0] + k * x, o[1] + k * y, o[2]]));
    const of = i => [Math.min(...at.map(a => a[i])), Math.max(...at.map(a => a[i]))];
    return { box: [...of(0), ...of(1), ...of(2)], faces: [[0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7], [4, 5, 6, 7], [3, 2, 1, 0]].map(f => ({ at: f.map(i => at[i]), colour, on: [] })) };
  }
  // A wheel on its axle at (x, y): `turned` in radians to the right, `rolled` in metres. Discs, rollers and reels are wheels too.
  // With a rim it is a tyre: round shoulders, lugs to the left and the right in turn.
  function wheel(x, y, r, w, turned = 0, rolled = 0, { rim = RIM, teeth = 20, z = r, tread = [LUG, TYRE], face = TYRE } = {}) {
    const c = Math.cos(turned), s = Math.sin(turned), put = (u, v, z) => [x + u * c + v * s, y - u * s + v * c, z], h = w / 2, faces = [], n = teeth;
    const ring = (u, k, turn, count = n) => Array.from({ length: count }, (_, i) => { const a = (i / count) * 2 * Math.PI * turn + rolled / r; return put(u, Math.sin(a) * r * k, z + Math.cos(a) * r * k); });
    const strip = (out, into, shift, two = tread) => { for (let i = 0; i < n; i++) faces.push({ at: [out[i], out[(i + 1) % n], into[(i + 1) % n], into[i]], colour: two[(i + shift) % 2], on: [] }); };
    if (rim) {
      const edge = [shade(tread[0], 0.85), tread[1]], [a, b, m, d, e] = [ring(h, 0.88, 1), ring(h * 0.76, 1, 1), ring(0, 1, 1), ring(-h * 0.76, 1, 1), ring(-h, 0.88, 1)];
      strip(b, m, 0); strip(m, d, 1); strip(a, b, 0, edge); strip(d, e, 1, edge);
      for (const side of [1, -1]) faces.push({ at: ring(side * h, 0.88, -side), colour: face, on: [[0.6, rim, 16], [0.5, shade(rim, 0.78), 16], [0.3, rim, 10], [0.17, STEEL, 6]].map(([k, colour, count]) => ({ at: ring(side * h, k, -side, count), colour })) });
    } else {
      strip(ring(h, 1, 1), ring(-h, 1, 1), 0);
      for (const side of [1, -1]) faces.push({ at: ring(side * h, 1, -side), colour: face, on: [] });
    }
    const a = Math.abs(h * c) + Math.abs(r * s), b = Math.abs(h * s) + Math.abs(r * c);
    return { box: [x - a, x + a, y - b, y + b, z - r, z + r], faces, round: true };
  }
  // Several small things painted as one, in the order given: nothing else may stand between them.
  function group(parts) {
    const of = (i, f) => f(...parts.map(p => p.box[i]));
    return { box: [of(0, Math.min), of(1, Math.max), of(2, Math.min), of(3, Math.max), of(4, Math.min), of(5, Math.max)], faces: parts.flatMap(p => p.faces), parts };
  }
  const pair = (f, ...a) => [f(-1, ...a), f(1, ...a)];
  const lamps = (n, v0, v1, c = LAMP) => Array.from({ length: n }, (_, i) => { const u = n > 1 ? 0.06 + i * 0.76 / (n - 1) : 0.44; return [u, u + 0.12, v0, v1, c]; });
  const slats = (n, u0, u1, v0, v1, c) => Array.from({ length: n }, (_, i) => { const d = (v1 - v0) / n; return [u0, u1, v0 + i * d, v0 + (i + 0.55) * d, c]; });
  function cab(x, y0, y1, z0, z1, k, roof) {
    const pane = [[0.05, 0.95, 0.05, 0.95, GLASS], [0.05, 0.95, 0.72, 0.95, shade(GLASS, 0.82)]];
    // Two panes at each side: the door before, the quarter window behind; a shine runs over the windscreen.
    const right = [[0.05, 0.36, 0.26, 0.94, GLASS], [0.42, 0.95, 0.04, 0.94, GLASS], [0.44, 0.5, 0.3, 0.42, BLACK]], left = right.map(([a, b, c, d, e]) => [1 - b, 1 - a, c, d, e]), high = z1 + 0.1 * k;
    return [
      block([-x, x, y0, y1], [-x * 0.9, x * 0.9, y0 + 0.08 * k, y1 - 0.14 * k], z0, z1, DARK, { front: [...pane, [0.6, 0.72, 0.05, 0.72, shade(GLASS, 1.12)]], back: pane, right, left }),
      block([-x * 1.04, x * 1.04, y0 - 0.06 * k, y1 + 0.14 * k], [-x * 1.06, x * 1.06, y0 - 0.08 * k, y1 + 0.12 * k], z1 + 0.001, high, DARK, { front: lamps(4, 0.12, 0.88), back: [...lamps(1, 0, 0), [0.06, 0.2, 0.12, 0.88, LAMP], [0.8, 0.94, 0.12, 0.88, LAMP]].slice(1) }),
      block([-x * 1.06, x * 1.06, y0 - 0.08 * k, y1 + 0.12 * k], [-x * 0.9, x * 0.9, y0 + 0.06 * k, y1 - 0.06 * k], high + 0.001, high + 0.13 * k, roof, { top: [[0.2, 0.8, 0.14, 0.42, shade(roof, 0.88)]] }),
      wheel(-x * 0.78, y0 + 0.2 * k, 0.07 * k, 0.12 * k, 0, 0, { rim: null, teeth: 6, z: high + 0.2 * k, tread: [AMBER, shade(AMBER, 0.85)], face: AMBER }),
      block([-0.15 * k, 0.15 * k, y1 - 0.42 * k, y1 - 0.12 * k], [-0.1 * k, 0.1 * k, y1 - 0.37 * k, y1 - 0.17 * k], high + 0.131 * k, high + 0.23 * k, [250, 250, 250]),
      ...pair(s => group([bar([s * x, y1 - 0.1 * k, z1 - 0.12 * k], [s * x * 1.32, y1 + 0.02 * k, z1 - 0.12 * k], 0.04 * k, DARK), box(s * x * 1.38 - 0.09 * k, s * x * 1.38 + 0.09 * k, y1 - 0.02 * k, y1 + 0.05 * k, z1 - 0.6 * k, z1 - 0.1 * k, DARK, { back: [[0.12, 0.88, 0.08, 0.92, SILVER]] })])),
    ];
  }
  // A mudguard over a wheel at y: down behind it, level above it and down before it; `lit`: with a red lamp behind.
  function guard(l, r, y, R, k, colour, lit) {
    const z = 2 * R + 0.03, t = 0.07 * k, low = 1.62 * R;
    return [block([l, r, y - 1.1 * R, y - 1.02 * R], [l, r, y - 0.62 * R - t, y - 0.6 * R], low, z + t * 0.6, colour, lit ? { back: [l + r < 0 ? [0.08, 0.36, 0.12, 0.6, RED] : [0.64, 0.92, 0.12, 0.6, RED], l + r < 0 ? [0.4, 0.56, 0.12, 0.6, AMBER] : [0.44, 0.6, 0.12, 0.6, AMBER]] } : {}),
      box(l, r, y - 0.6 * R + 0.002, y + 0.52 * R, z, z + t, colour),
      block([l, r, y + 0.92 * R, y + R], [l, r, y + 0.522 * R, y + 0.54 * R + t], low + 0.1 * R, z + t * 0.6, colour)];
  }
  const steps = (l, r, y0, y1, z0, z1, n) => group(Array.from({ length: n }, (_, i) => box(l, r, y0, y1, z0 + i * (z1 - z0) / n, z0 + i * (z1 - z0) / n + 0.05, DARK, { top: [[0.1, 0.9, 0.2, 0.8, STEEL]] })));
  // A bonnet: upright sides, then slanting ones up to the ridge, which falls to the front.
  function bonnet(x, y0, y1, z0, z1, k, m) {
    const fall = m.nose * k, mid = z1 - Math.max(0.2 * k, fall + 0.07 * k), dark = shade(m.body, 0.8), stripe = m.stripe ? [[0.01, 0.99, 0.02, 0.16, m.stripe]] : [];
    const vents = (a, b) => [[a, b, 0.3, 0.88, DARK], ...slats(4, a + 0.02, b - 0.02, 0.36, 0.86, LUG)];
    return [
      block([-0.44 * x, 0.44 * x, y0, y1], [-0.44 * x, 0.44 * x, y0, y1 - 0.05 * k], z0, mid, m.body, { front: [[0.12, 0.88, 0.04, 0.96, DARK], ...slats(4, 0.17, 0.83, 0.08, 0.74, LUG), [0.02, 0.26, 0.74, 0.98, LAMP], [0.74, 0.98, 0.74, 0.98, LAMP]], right: [...vents(0.52, 0.9), [0.47, 0.475, 0.16, 1, dark], ...stripe], left: [...vents(0.1, 0.48), [0.525, 0.53, 0.16, 1, dark], ...stripe] }),
      block([-0.44 * x, 0.44 * x, y0, y1 - 0.05 * k], [-0.3 * x, 0.3 * x, y0, y1 - 0.14 * k], mid + 0.001, z1, m.body, { fall, front: [[0.3, 0.7, 0.15, 0.75, DARK]], top: [[0.2, 0.8, 0.66, 0.92, DARK], [0.48, 0.52, 0.05, 0.6, dark]] })];
  }
  const limit = (v, a, b) => Math.max(a, Math.min(b, v));

  // The pieces of a machine, in groups along its length: { pieces, y, turned } from front to back, each
  // turned about the machine's middle; between two of them is a plane across at y.
  function tractor(tw, wb, steer, rolled, m = MAKES.aog) {
    const k = limit(wb / 2.7, 0.6, 1.5), R = 0.93 * k, F = R * m.front, rim = { rim: m.rim }, w = limit(tw * 0.29, 0.3, 0.8), x = limit((tw - w) / 2 / 0.68, 0.6 * k, 1.3 * k), nose = wb + 0.75 * k, deck = Math.max(0.98 * k, F + 0.3 * k), top = Math.max(1.72 * k * m.low, deck + 0.6 * k);
    const y0 = R + 0.1 * k, y1 = wb - F - 0.12 * k, in0 = 0.29 * x, out = (tw - w * 0.3) / 2;       // the room between the wheels: a tank and the steps
    return [{ pieces: [
      ...pair(s => wheel(s * tw / 2, 0, R, w, 0, rolled, rim)), ...pair(s => wheel(s * tw / 2, wb, F, w * 0.8, steer, rolled, rim)),
      box(-tw / 2 + w * 0.5, tw / 2 - w * 0.5, -0.13 * k, 0.13 * k, R - 0.14 * k, R + 0.12 * k, DARK),
      box(-tw / 2 + w * 0.5, tw / 2 - w * 0.5, wb - 0.1 * k, wb + 0.1 * k, F - 0.12 * k, F + 0.05 * k, STEEL),
      box(-0.27 * x, 0.27 * x, -0.55 * k, nose - 0.05 * k, F + 0.06 * k, deck, DARK, { back: [[0.36, 0.64, 0.1, 0.42, STEEL]] }),
      box(-0.33 * x, 0.33 * x, nose, nose + 0.3 * k, 0.5 * k, 0.98 * k, DARK, { front: Array.from({ length: 6 }, (_, i) => [0.06 + i * 0.15, 0.17 + i * 0.15, 0.08, 0.92, LUG]), top: Array.from({ length: 6 }, (_, i) => [0.06 + i * 0.15, 0.17 + i * 0.15, 0.08, 0.92, LUG]) }),
      ...bonnet(x, 0.76 * k, nose, deck + 0.01, top, k, m),
      // the exhaust on the right, the way of the air on the left
      box(0.45 * x, 0.55 * x, 0.86 * k, 0.98 * k, deck + 0.2 * k, 2.1 * k, STEEL), block([0.46 * x, 0.54 * x, 0.88 * k, 0.96 * k], [0.46 * x, 0.54 * x, 0.8 * k, 0.88 * k], 2.1 * k + 0.001, 2.55 * k, DARK),
      box(-0.62 * x, 0.62 * x, -0.72 * k, 0.74 * k, deck + 0.01, 1.45 * k, m.body, { back: [[0.3, 0.7, 0.1, 0.8, DARK], [0.36, 0.46, 0.3, 0.6, STEEL], [0.54, 0.64, 0.3, 0.6, STEEL]] }),
      ...cab(0.68 * x, -0.74 * k, 0.74 * k, 1.46 * k, 2.6 * k, k, m.roof),
      ...(y1 - y0 > 0.2 * k && out - in0 > 0.15 ? [block([in0, out, y0, y1], [in0, out, y0, y1], 0.52 * k, deck - 0.02, DARK, { right: [[0.08, 0.92, 0.12, 0.88, LUG]] }), steps(-out, -in0, y0, y0 + Math.min(0.45 * k, y1 - y0), 0.42 * k, deck + 0.05, 3)] : []),
      ...pair(s => { const a = s * 0.7 * x, b = s * (tw + w) / 2; return guard(Math.min(a, b), Math.max(a, b), 0, R, k, m.body, true); }).flat(),
      ...pair(s => block([s * tw / 2 - w * 0.4, s * tw / 2 + w * 0.4, wb - 0.7 * F, wb + 0.4 * F], [s * tw / 2 - w * 0.4, s * tw / 2 + w * 0.4, wb - 0.6 * F, wb + 0.34 * F], 2 * F + 0.05 * k, 2 * F + 0.1 * k, DARK)),
    ] }];
  }
  // `reach`: how far ahead the back of what it carries stands.
  function harvester(tw, wb, steer, rolled, m = MAKES.aog, reach = 0) {
    const rim = { rim: m.rim }, green = m.combine, dark = shade(green, 0.84), stripe = m.stripe ? [[0.02, 0.98, 0.78, 0.88, m.stripe]] : [];
    const k = limit(wb / 3.6, 0.6, 1.4), R = 0.95 * k, r = 0.6 * k, w = limit(tw * 0.26, 0.35, 0.9), x = (tw - w) / 2 - 0.05, X = (tw + w) / 2, b = -wb - 1.3 * k, C = Math.min(0.85 * k, X);
    const line = u => [u, u + 0.006, 0.06, 0.94, shade(green, 0.62)], doors = [[0.05, 0.3, 0.1, 0.7, dark], ...slats(5, 0.08, 0.27, 0.2, 0.62, DARK), line(0.33), line(0.62)];
    return [{ pieces: [
      ...pair(s => wheel(s * tw / 2, 0, R, w, 0, rolled, rim)), ...pair(s => wheel(s * tw / 2 * 0.95, -wb, r, w * 0.65, -steer, rolled, rim)),
      box(-tw / 2 + w * 0.3, tw / 2 - w * 0.3, -wb - 0.12 * k, -wb + 0.12 * k, r - 0.1 * k, r + 0.1 * k, STEEL),
      box(-x, x, -wb + r + 0.15, 0.9 * k, 0.6 * k, 1.95 * k, DARK, { side: [[0.1, 0.45, 0.25, 0.8, LUG], [0.5, 0.62, 0.2, 0.85, STEEL]] }),
      // the straw goes out here
      block([-0.8 * x, 0.8 * x, b, -wb + r], [-0.8 * x, 0.8 * x, b - 0.2 * k, -wb + r], 1.25 * k, 1.95 * k, DARK, { back: slats(5, 0.06, 0.94, 0.08, 0.92, LUG) }),
      // the way of the crop from the header up to the drum
      ...(reach > 1.1 * k ? [bar([0, 0.91 * k, 1.3 * k], [0, reach, 0.62], 1.1 * k, dark, 0.66 * k), bar([0, 0.95 * k, 1.3 * k + 0.34 * k], [0, reach - 0.12, 0.64 + 0.34 * k], 0.8 * k, DARK, 0.03)]
        : [block([-0.55 * k, 0.55 * k, 0.91 * k, 1.75 * k], [-0.55 * k, 0.55 * k, 0.91 * k, 1.2 * k], 0.45 * k, 1.5 * k, dark, { front: [[0.1, 0.9, 0.08, 0.92, DARK]] })]),
      block([-X, X, b + 0.1 * k, -0.35 * k], [-X, X, b + 0.35 * k, -0.35 * k], 1.96 * k, 2.8 * k, green,
        { back: [[0.25, 0.75, 0.1, 0.9, DARK], ...slats(5, 0.28, 0.72, 0.16, 0.86, LUG), [0.03, 0.12, 0.1, 0.45, RED], [0.88, 0.97, 0.1, 0.45, RED], [0.03, 0.12, 0.5, 0.7, AMBER], [0.88, 0.97, 0.5, 0.7, AMBER]], right: [...doors, ...stripe], left: [...doors.map(([u, v, ...q]) => [1 - v, 1 - u, ...q]), ...stripe] }),
      block([-X, X, b + 0.35 * k, -0.35 * k], [-0.86 * X, 0.86 * X, b + 0.55 * k, -0.4 * k], 2.801 * k, 3.05 * k, green, { top: [[0.3, 0.8, 0.05, 0.24, DARK], ...slats(4, 0.32, 0.78, 0.07, 0.23, LUG)] }),
      block([-0.62 * X, 0.7 * X, -0.68 * wb, -0.5 * k], [-0.8 * X, 0.88 * X, -0.74 * wb, -0.42 * k], 3.06 * k, 3.5 * k, DARK, { top: [[0.05, 0.95, 0.05, 0.95, [206, 160, 58]], [0.18, 0.82, 0.18, 0.82, [226, 184, 80]], [0.34, 0.66, 0.34, 0.66, [238, 200, 100]]] }),
      // the pipe that empties the tank, folded back
      group([bar([-0.93 * X, b + 0.05 * k, 3.28 * k], [-0.93 * X, -0.55 * k, 3.28 * k], 0.3 * k, green), box(-1.02 * X, -0.84 * X, b - 0.14 * k, b + 0.04 * k, 2.95 * k, 3.4 * k, DARK)]),
      box(-x, x, -0.33 * k, 1.4 * k, 1.96 * k, 2.1 * k, dark),
      ...(X - C > 0.12 ? [steps(-X, -C - 0.02, 0.95 * R + 0.1, 0.95 * R + 0.5 * k, 0.55 * k, 2 * k, 5), box(-X, -X + 0.04, -0.2 * k, 1.35 * k, 2.55 * k, 2.6 * k, YELLOW)] : []),
      ...cab(C, -0.2 * k, 1.35 * k, 2.11 * k, 3.35 * k, k, m.roof),
    ] }];
  }
  function articulated(tw, wb, steer, rolled, m = MAKES.aog) {
    const rim = { rim: m.rim };
    const k = limit(wb / 3.6, 0.6, 1.5), R = 0.95 * k, w = limit(tw * 0.27, 0.35, 0.75), a = wb / 2, x = limit((tw - w) / 2 / 0.68, 0.6 * k, 1.3 * k), nose = a + 1.75 * k, far = tw / 2 + w * 1.6;
    const wheels = y => [...pair(s => wheel(s * tw / 2, y, R, w, 0, rolled, rim)), ...pair(s => wheel(s * (tw / 2 + w * 1.12), y, R, w, 0, rolled, rim)), box(-tw / 2 + w * 0.5, tw / 2 - w * 0.5, y - 0.15 * k, y + 0.15 * k, R - 0.18 * k, R + 0.08 * k, DARK)];
    return [
      { turned: steer / 2, pieces: [...wheels(a),
        box(-0.4 * x, 0.4 * x, 0.1, nose - 0.1 * k, 0.7 * k, 1.2 * k, DARK),
        box(-0.4 * x, 0.4 * x, nose - 0.05 * k, nose + 0.2 * k, 0.6 * k, 1.15 * k, DARK, { front: slats(3, 0.06, 0.94, 0.1, 0.9, LUG) }),
        ...bonnet(1.18 * x, a - 0.05 * k, nose, 1.21 * k, 2.15 * k, k, m),
        box(0.55 * x, 0.66 * x, a + 0.1 * k, a + 0.24 * k, 1.9 * k, 2.5 * k, STEEL), block([0.56 * x, 0.65 * x, a + 0.12 * k, a + 0.22 * k], [0.56 * x, 0.65 * x, a + 0.02 * k, a + 0.12 * k], 2.501 * k, 3 * k, DARK),
        box(-0.66 * x, 0.66 * x, 0.12, a - 0.06 * k, 1.21 * k, 1.75 * k, m.body, { side: [[0.06, 0.94, 0.08, 0.3, DARK]] }),
        steps(-0.98 * x, -0.67 * x, 0.14, 0.14 + 0.4 * k, 0.55 * k, 1.75 * k, 4),
        ...pair(s => block([s > 0 ? 0.53 * x : -far, s > 0 ? far : -0.53 * x, a - 0.62 * R, a + 0.62 * R], [s > 0 ? 0.53 * x : -far, s > 0 ? far : -0.53 * x, a - 0.55 * R, a + 0.55 * R], 2 * R + 0.03, 2 * R + 0.1 * k, DARK)),
        ...cab(0.72 * x, 0.1, a - 0.08 * k, 1.76 * k, 2.95 * k, k, m.roof)] },
      { y: 0, turned: -steer / 2, pieces: [...wheels(-a),
        box(-0.16 * x, 0.16 * x, -0.1, 0.09, 0.8 * k, 1.1 * k, STEEL),           // the joint
        box(-0.4 * x, 0.4 * x, -a - 1.1 * k, -0.1, 0.7 * k, 1.2 * k, DARK, { back: [[0.36, 0.64, 0.1, 0.5, STEEL]] }),
        block([-0.62 * x, 0.62 * x, -a - 0.95 * k, -0.25 * k], [-0.55 * x, 0.55 * x, -a - 0.8 * k, -0.3 * k], 1.21 * k, 1.9 * k, m.body, { back: [[0.05, 0.2, 0.3, 0.7, RED], [0.8, 0.95, 0.3, 0.7, RED], [0.3, 0.7, 0.15, 0.85, DARK]], side: [[0.1, 0.9, 0.2, 0.5, DARK]], top: [[0.12, 0.88, 0.1, 0.9, shade(m.body, 0.86)], [0.2, 0.8, 0.5, 0.8, DARK]] }),
        ...pair(s => guard(s > 0 ? 0.64 * x : -far, s > 0 ? far : -0.64 * x, -a, R, k, m.body, true)).flat()] }];
  }

  // A self-propelled sprayer: on four high, narrow wheels with the crop passing under it, the cab before, the tank in the
  // middle and the engine behind. Steered by the wheels before, as a tractor: a look of that type of vehicle.
  function selfSprayer(tw, wb, steer, rolled, m = MAKES.selfsprayer) {
    const k = limit(wb / 3.2, 0.7, 1.35), R = 0.96 * k, rim = { rim: m.rim, teeth: 22 }, w = limit(tw * 0.19, 0.28, 0.5), X = (tw + w) / 2, inn = Math.max(0.3, (tw - w) / 2 - 0.05), over = 2 * R + 0.06, low = 1.28 * k, deck = 1.52 * k;
    const t0 = 0.12 * k, t1 = wb - 0.62 * k, top = over + 0.98 * k, b = -1.3 * k, C = Math.min(0.8 * k, X * 0.88), nose = wb + 1.02 * k, n = Math.min(0.5 * k, inn * 0.8);
    const stripe = [[0.02, 0.98, 0.3, 0.42, m.body]], level = [0.47, 0.5, 0.5, 0.95, STEEL], step = Math.min(0.5 * k, wb - 2 * R - 0.2 * k), vents = [[0.12, 0.88, 0.25, 0.85, DARK], ...slats(5, 0.15, 0.85, 0.3, 0.82, LUG)];
    const legs = y => [...pair(s => wheel(s * tw / 2, y, R, w, y ? steer : 0, rolled, rim)), ...pair(s => box(Math.min(s * inn, s * (inn - 0.15 * k)), Math.max(s * inn, s * (inn - 0.15 * k)), y - 0.11 * k, y + 0.11 * k, R - 0.14 * k, low - 0.141 * k, DARK)),
      box(-inn, inn, y - 0.12 * k, y + 0.12 * k, low - 0.14 * k, low - 0.001, STEEL)];
    return [{ pieces: [
      ...legs(0), ...legs(wb),
      box(-0.4 * k, 0.4 * k, b, nose - 0.1 * k, low, deck, DARK),
      // what the boom hangs on
      box(-0.52 * k, 0.52 * k, b - 0.2 * k, b - 0.001, 1.1 * k, over, DARK, { back: [[0.08, 0.92, 0.1, 0.24, STEEL], [0.08, 0.92, 0.7, 0.84, STEEL]] }),
      // the tank, narrow between the wheels and as wide as the machine above them, with its lid
      block([-inn * 0.5, inn * 0.5, t0, t1], [-inn * 0.9, inn * 0.9, t0, t1], deck + 0.001, over, WHITE),
      box(-X * 0.97, X * 0.97, t0, t1, over + 0.001, over + 0.6 * k, WHITE, { right: [...stripe, level], left: [...stripe, level] }),
      block([-X * 0.97, X * 0.97, t0, t1], [-X * 0.7, X * 0.7, t0 + 0.2 * k, t1 - 0.2 * k], over + 0.6 * k + 0.001, top, WHITE),
      wheel(0, (t0 + t1) / 2, 0.22 * k, 0.14, 0, 0, { rim: null, teeth: 8, z: top + 0.07, tread: [BLACK, DARK], face: BLACK }),
      // the engine
      box(-inn * 0.9, inn * 0.9, b, t0 - 0.02, deck + 0.001, over, DARK),
      block([-0.86 * X, 0.86 * X, b, t0 - 0.02], [-0.78 * X, 0.78 * X, b + 0.16 * k, t0 - 0.02], over + 0.001, over + 0.74 * k, m.body, { side: vents, back: [[0.22, 0.78, 0.12, 0.88, DARK], ...slats(5, 0.25, 0.75, 0.18, 0.84, LUG), [0.04, 0.15, 0.12, 0.42, RED], [0.85, 0.96, 0.12, 0.42, RED], [0.04, 0.15, 0.46, 0.62, AMBER], [0.85, 0.96, 0.46, 0.62, AMBER]], top: [[0.25, 0.75, 0.2, 0.7, shade(m.body, 0.84)]] }),
      box(0.56 * X, 0.56 * X + 0.1 * k, -0.25 * k, -0.15 * k, over + 0.741 * k, over + 1.25 * k, STEEL),
      // the cab over the wheels before, its front down to the frame
      block([-n, n, t1 + 0.02, nose - 0.16 * k], [-n, n, t1 + 0.02, nose], deck + 0.001, over, m.body, { front: [[0.14, 0.86, 0.12, 0.5, DARK], [0.04, 0.28, 0.58, 0.92, LAMP], [0.72, 0.96, 0.58, 0.92, LAMP]] }),
      ...pair(s => box(Math.min(s * C * 1.02, s * X), Math.max(s * C * 1.02, s * X), wb - 0.58 * k, wb + 0.62 * k, over, over + 0.05 * k, DARK)),
      ...cab(C, t1 + 0.1 * k, nose, over + 0.02, over + 1.42 * k, k, m.roof),
      // the ladder on the left and the box for the cans on the right, between the wheels
      ...(step > 0.2 * k ? [steps(-X, -n, wb - R - 0.1 * k - step, wb - R - 0.1 * k, 0.5 * k, over - 0.1 * k, 5), box(n, X * 0.96, R + 0.1 * k, R + 0.1 * k + step, 0.9 * k, low - 0.02, WHITE, { right: [[0.1, 0.9, 0.3, 0.5, m.body]] })] : []),
    ] }];
  }
  // The body a vehicle of a type is drawn with, and whether it is a sprayer that drives by itself.
  const alone = (type, look) => type === 0 && look === 'selfsprayer';
  const bodyOf = (type, look) => alone(type, look) ? selfSprayer : [tractor, harvester, articulated][type];

  // The tool, held by the hitch. Whatever kind it is, each section's part has the colour of its state, at the
  // place it has on the flat map (which reaches a metre before and behind the tool's own point).
  const KINDS = ['general', 'plough', 'cultivator', 'subsoiler', 'disc', 'seedbed', 'powerharrow', 'tiller', 'striptill', 'roller', 'seeder', 'planter', 'potato', 'weeder', 'hoe',
    'sprayer', 'spreader', 'slurry', 'manure', 'mower', 'mulcher', 'rake', 'baler', 'header', 'corn', 'lifter'];
  // Those that bring a frame, and pulled ones a body and wheels, of their own.
  const OWN = ['plough', 'spreader', 'sprayer', 'slurry', 'manure', 'baler', 'lifter', 'rake'];
  const FRAME = [44, 84, 138], TANK = [70, 120, 84], SOILY = [96, 74, 54], TINE = [150, 154, 160];
  function tool(mount, spans, colours, hitch, high, rolled, kind = 'general', turned = 1, link = null) {
    const lo = Math.min(...spans.map(s => s.left)), hi = Math.max(...spans.map(s => s.right)), wide = hi - lo, mid = (lo + hi) / 2;
    // Written for a tool behind the machine; before it, front and back change places.
    const side = mount === 0 ? -1 : 1, span = (a, b) => side > 0 ? [a, b] : [-b, -a], pieces = [], add = (...p) => pieces.push(...p);
    const at = (x0, x1, y0, y1, z0, z1, c, marks) => box(x0, x1, ...span(y0, y1), z0, z1, c, marks);
    const lean = (x0, x1, b, t, z0, z1, c, marks) => block([x0, x1, ...span(...b)], [x0, x1, ...span(...t)], z0, z1, c, marks);
    const bright = p => { p.bright = true; return p; };
    const parts = spans.map((s, i) => [s.left + 0.04, s.right - 0.04, colours[i] || colours[-1]]).filter(([l, r]) => r - l > 0.02);
    const each = f => { for (const [l, r, c] of parts) add(bright(f(l, r, c))); };
    // Things in a row, about `apart` metres from each other but no more than `most` of them: [x, colour of the section there, room].
    const row = (apart, most) => { const n = limit(Math.round(wide / apart), 1, most); return Array.from({ length: n }, (_, i) => { const x = lo + (i + 0.5) * wide / n, s = parts.find(([l, r]) => x >= l - 0.05 && x <= r + 0.05); return [x, s ? s[2] : colours[-1], wide / n]; }); };
    const pulled = mount >= 2, long = Math.hypot(hitch[0], hitch[1]), room = pulled && hitch[1] > 2.35 && !(mount === 2 && kind === 'slurry'), body = limit(hitch[1] - 0.45, 1.9, 2.7), half = Math.min(wide * 0.3, 1.5), ends = [lo + 0.06, hi - 0.06];
    const disc = (x, y, r, turn = 0, w = 0.05) => wheel(x, side * y, r, w, side * turn, rolled, { rim: null, teeth: 14, tread: [STEEL, TINE], face: SILVER });
    const small = (x, y, r, w) => wheel(x, side * y, r, w, 0, rolled, { rim: RIM, teeth: 12 });
    // Stiff tines that come down from the beam at y, and bend forward to the share.
    const tines = (y, z, apart, most, shift = 0, thick = 0.035) => { for (const [x0, , e] of row(apart, most)) { const x = limit(x0 + shift * e, ends[0], ends[1]); add(group([lean(x - thick, x + thick, [y - 0.17, y - 0.09], [y - 0.04, y + 0.05], z * 0.45, z, DARK), lean(x - thick, x + thick, [y + 0.02, y + 0.1], [y - 0.17, y - 0.09], 0.08, z * 0.45 - 0.001, DARK), lean(x - thick * 2.6, x + thick * 2.6, [y - 0.04, y + 0.16], [y - 0.02, y + 0.08], 0, 0.079, TINE)])); } };
    // Thin ones, of spring steel.
    const comb = (y, z, apart, most, shift = 0, back = 0.2) => { add(group(row(apart, most).map(([x0, , e]) => { const x = limit(x0 + shift * e, ends[0], ends[1]); return lean(x - 0.014, x + 0.014, [y - back, y - back + 0.03], [y, y + 0.03], 0, z, TINE); }))); };
    // A roller of rings under a beam, held by an arm at each end.
    const packer = (y, r = 0.27, apart = 0.3) => {
      for (const [x, , e] of row(apart, 22)) add(wheel(x, side * y, r, e * 0.72, 0, rolled, { rim: null, teeth: 12, tread: [LUG, TYRE], face: DARK }));
      add(at(lo, hi, y - 0.05, y + 0.05, 2 * r + 0.06, 2 * r + 0.16, FRAME), ...pair(s => bar([mid + s * wide * 0.32, side * (y + 0.05), 2 * r + 0.12], [mid + s * wide * 0.32, side * (y + 0.62), 2 * r + 0.12], 0.08, FRAME)));
    };
    const cage = (y, r = 0.2) => add(wheel(mid, side * y, r, wide * 0.98, 0, rolled, { rim: null, teeth: 12, tread: [STEEL, DARK], face: DARK }), ...pair(s => at(mid + s * wide * 0.4 - 0.04, mid + s * wide * 0.4 + 0.04, y - 0.03, y + 0.6, 2 * r + 0.03, 2 * r + 0.1, FRAME)));
    // What lies on the ground where the thrown stuff falls.
    const thrown = () => each((l, r, c) => at(l, r, -0.9, -0.1, 0.01, 0.06, c));
    // Two wheels, or four one behind the other, under a body of its own.
    const axle = (y, r, w, out, two) => { for (const o of two ? [-r * 1.06, r * 1.06] : [0]) add(...pair(s => wheel(mid + s * out, side * (y + o), r, w, 0, rolled))); add(at(mid - out + w / 2, mid + out - w / 2, y - 0.08, y + 0.08, r - 0.08, r + 0.08, DARK)); };
    const gearbox = (y0, y1, z0, z1) => add(lean(mid - 0.22, mid + 0.22, [y0, y1], [y0 + 0.06, y1 - 0.06], z0, z1, DARK), at(mid - 0.05, mid + 0.05, y1, y1 + 0.35, z0 + 0.06, z0 + 0.16, YELLOW));
    let from = 2, low = 0.5, tall = 0.75, box0 = false;      // where the drawbar begins; the height of the frame; whether it carries a hopper
    const boom = kind === 'boom';      // a sprayer's, on the machine that carries the tank
    if (boom) [kind, low, tall] = ['sprayer', 1.36, 1.5];

    if (kind === 'planter') {
      // A unit for each row: its seed box with a lid, the coulter with a wheel at its side, and the wheel that closes the slit.
      for (const [x, c, e] of row(0.75, 22)) {
        const w = Math.min(0.2, e * 0.34);
        add(bright(lean(x - w * 0.8, x + w * 0.8, [-0.34, 0.02], [-0.4, 0.1], 0.6, 0.98, c)), at(x - w, x + w, -0.42, 0.12, 0.981, 1.04, DARK), lean(x - w * 0.35, x + w * 0.35, [-0.55, 0.12], [-0.4, 0.12], 0.3, 0.59, DARK), disc(x, -0.12, 0.2, 0, 0.03),
          small(x + w * 0.62, -0.25, 0.2, w * 0.5), wheel(x, side * -0.72, 0.16, w * 0.7, 0, rolled, { rim: null, teeth: 10 }));
      }
      box0 = wide > 2;
    } else if (kind === 'potato') {
      // One hopper before the ridges it makes, a pair of discs at each.
      each((l, r, c) => lean(l, r, [-0.95, -0.2], [-0.72, -0.4], 0.12, 0.42, c));
      for (const [x, , e] of row(0.75, 12)) add(disc(x - e * 0.4, 0, 0.24, 0.5), disc(x + e * 0.4, 0, 0.24, -0.5), at(x - 0.1, x + 0.1, -0.2, 0.12, 0.44, 0.95, DARK));
      if (!pulled) add(lean(lo + 0.05, hi - 0.05, [-0.1, 0.35], [-0.45, 0.5], 0.96, 1.65, FRAME, { back: [[0.04, 0.96, 0.72, 0.86, WHITE]] }), lean(lo + 0.12, hi - 0.12, [-0.3, 0.35], [-0.3, 0.35], 1.651, 1.72, [170, 134, 82]));
      box0 = true;
    } else if (kind === 'sprayer') {
      // A boom at the height of the crop: its sections with their nozzles under a lattice.
      each((l, r, c) => at(l, r, -0.12, 0.08, 0.74, 0.88, c));
      add(group(row(0.5, 48).map(([x]) => at(x - 0.025, x + 0.025, -0.05, 0.01, 0.62, 0.735, BLACK))));
      const ribs = row(1.2, 24), a = lo * 0.95 + mid * 0.05, b = hi * 0.95 + mid * 0.05;
      add(at(a, b, -0.05, 0.01, 1.2, 1.27, SILVER), group(ribs.flatMap(([x, , e], i) => { const u = limit(x - e / 2, a, b), v = limit(x + e / 2, a, b), z = i % 2 ? [0.9, 1.19] : [1.19, 0.9]; return [bar([u, side * -0.02, z[0]], [v, side * -0.02, z[1]], 0.04, SILVER)]; })));
      add(...pair(s => at(mid + s * 0.5 - 0.05, mid + s * 0.5 + 0.05, 0.12, 0.24, 0.6, 1.75, DARK)), at(mid - 0.55, mid + 0.55, 0.12, 0.24, 1.76, 1.86, DARK), at(mid - 0.55, mid + 0.55, 0.12, 0.24, 0.92, 1, DARK));
      const [y0, y1] = room ? [0.62, body] : [0.42, 1.15], w = room ? 0.95 : 0.85, z = room ? 0.98 : 0.7, green = [60, 130, 70], stripe = { back: [[0.08, 0.92, 0.3, 0.45, green]], side: [[0.06, 0.94, 0.3, 0.45, green], [0.47, 0.51, 0.5, 0.95, STEEL]] };
      if (room || !pulled && !boom) add(lean(mid - w * 0.84, mid + w * 0.84, [y0 + 0.06, y1 - 0.06], [y0, y1], z, z + 0.2, WHITE), lean(mid - w, mid + w, [y0, y1], [y0, y1], z + 0.201, z + 0.62, WHITE, stripe),
        block([mid - w, mid + w, ...span(y0, y1)], [mid - w * 0.72, mid + w * 0.72, ...span(y0 + 0.12, y1 - 0.1)], z + 0.621, z + 0.95, WHITE), wheel(mid, side * (y0 + y1) / 2, 0.2, 0.12, 0, 0, { rim: null, teeth: 8, z: z + 1.0, tread: [BLACK, DARK], face: BLACK }));
      if (room) { const c = body * 0.6; axle(c, 0.75, 0.4, 1.2); add(at(mid - 0.6, mid + 0.6, 0.62, body + 0.05, 0.84, 0.97, DARK), ...pair(s => at(mid + s * 1.2 - 0.24, mid + s * 1.2 + 0.24, c - 0.55, c + 0.55, 1.55, 1.6, DARK))); }
      from = body + 0.05;
    } else if (kind === 'plough') {
      // A reversible plough: the bodies that work, each behind and beside the one before it, and over the beam the other
      // set, for the way back. `turned`: the soil goes to the right (1) or to the left (-1); the first body is on that side.
      const all = row(0.42, 9), n = all.length, deep = Math.min(0.72 * n, 4.6), z = 0.98, k = Math.min(all[0][2], 0.55), legs = [], ahead = side > 0 ? 0.02 : deep * (n - 1) / n + 0.35;     // before the machine it still faces forward
      if (turned > 0) all.reverse();
      all.forEach(([x, c], i) => {
        const y = ahead - deep * i / n, move = ([a, b, h], u, up) => [a + turned * 0.5 * u, b + 0.87 * u, h + up];        // (u: along the way the plate looks)
        const p = [x - turned * k * 0.55, y + 0.1, 0.02], q = [x + turned * k * 0.5, y - 0.45, 0.02], p1 = move(p, -0.13, 0.32), q1 = move(q, -0.13, 0.32), q2 = mix(p1, q1, 1.22);
        const leg = move(mix(p1, q1, 0.4), -0.17, 0), over = o => [2 * leg[0] - o[0], o[1], 2 * z - o[2]];
        legs.push(leg);
        // The mouldboard in two plates, which lean back and then curl over, with the share before its foot.
        const body = (colour, share, put) => [leaf(p, q, p1, q1, 0.05, colour, put), leaf(move(p1, 0, 0.01), move(q1, 0, 0.01), move(p1, 0.12, 0.32), move(q2, 0.12, 0.32), 0.05, colour, put),
          leaf(move(p, 0.13, -0.01), move(mix(p, q, 0.8), 0.13, -0.01), move(p, 0.06, 0.09), move(mix(p, q, 0.8), 0.06, 0.09), 0.05, share, put)];
        add(...body(c, SILVER).map(bright), ...body(STEEL, SILVER, over));
        for (const [a, b] of [[0.3, z - 0.1], [z + 0.1, 2 * z - 0.3]]) add(box(leg[0] - 0.045, leg[0] + 0.045, leg[1] - 0.06, leg[1] + 0.06, a, b, DARK));
      });
      const first = legs[0], last = legs[n - 1], end = n > 1 ? mix(first, last, 1 + 0.16 / (n - 1)) : [first[0] - turned * 0.1, first[1] - 0.2], w = last[0] - turned * (k * 0.55 + 0.42), wy = last[1] + 0.12;
      add(bar([...first.slice(0, 2), z], [...end.slice(0, 2), z], 0.17, FRAME), side > 0 ? bar([mid, 0.42, z], [first[0], first[1] + 0.12, z], 0.15, FRAME) : bar([mid, -0.42, z], [last[0], last[1] - 0.12, z], 0.15, FRAME),
        at(mid - 0.45, mid + 0.45, 0.5, 0.75, 0.5, 0.64, DARK), at(mid - 0.17, mid + 0.17, 0.5, 0.72, 0.65, 1.3, DARK),
        // the wheel that keeps the depth, on the land not yet ploughed
        wheel(w, wy, 0.32, 0.2, 0, rolled), box(w + turned * 0.19 - 0.04, w + turned * 0.19 + 0.04, wy - 0.05, wy + 0.05, 0.28, z - 0.08, DARK), bar([w + turned * 0.15, wy, z], [last[0] - turned * 0.1, wy, z], 0.1, DARK));
      if (room) add(bar([mid, 2, 0.6], [mid, 0.75, 0.6], 0.18, DARK));
    } else if (kind === 'cultivator') {
      // Three beams with stiff tines, discs that level behind them, and a packer.
      [0, -0.42, -0.84].forEach((y, k) => { each((l, r, c) => at(l, r, y - 0.06, y + 0.06, 0.6, 0.74, c)); tines(y, 0.59, 0.85, 12, (k - 1) / 3); });
      add(...pair(s => at(mid + s * wide * 0.3 - 0.05, mid + s * wide * 0.3 + 0.05, -1.5, 0.15, 0.75, 0.83, FRAME)));
      for (const [x, , ] of row(0.6, 12)) add(disc(x, -1.16, 0.2, x < mid ? 0.35 : -0.35));
      packer(-1.6, 0.26);
      tall = 0.74; low = 0.58;
    } else if (kind === 'subsoiler') {
      // A few strong legs that reach deep, set in a V, and a roller with teeth.
      const all = row(0.75, 9), n = all.length;
      each((l, r, c) => at(l, r, -0.14, 0.1, 0.78, 0.98, c));
      all.forEach(([x], i) => { const y = -0.75 * Math.abs(n > 1 ? 2 * i / (n - 1) - 1 : 0); add(bar([x, side * -0.02, 0.9], [x, side * (y - 0.16), 0.9], 0.13, FRAME), group([lean(x - 0.05, x + 0.05, [y - 0.06, y + 0.2], [y - 0.3, y - 0.04], 0.05, 0.83, DARK), lean(x - 0.16, x + 0.16, [y - 0.05, y + 0.34], [y - 0.05, y + 0.24], 0, 0.049, TINE)])); });
      cage(-1.35, 0.24); add(...pair(s => bar([mid + s * wide * 0.4, side * -0.1, 0.72], [mid + s * wide * 0.4, side * -0.85, 0.6], 0.09, FRAME)));
      low = 0.76; tall = 0.98;
    } else if (kind === 'disc') {
      // Two rows of hollow discs that look to different sides, each on its own arm, and a packer.
      for (const [y, turn] of [[0, 0.32], [-0.72, -0.32]]) { each((l, r, c) => at(l, r, y - 0.07, y + 0.07, 0.68, 0.82, c)); for (const [x] of row(0.42, 18)) add(group([lean(x - 0.03, x + 0.03, [y - 0.24, y - 0.16], [y - 0.05, y + 0.03], 0.36, 0.67, DARK)]), disc(x, y - 0.2, 0.29, turn)); }
      add(...pair(s => at(mid + s * wide * 0.3 - 0.05, mid + s * wide * 0.3 + 0.05, -1.35, 0.15, 0.83, 0.91, FRAME)));
      packer(-1.45, 0.28);
      low = 0.62; tall = 0.82;
    } else if (kind === 'seedbed') {
      // Light and shallow: a board that levels, many spring tines, and two crumbling rollers.
      add(lean(lo, hi, [0.02, 0.06], [-0.04, 0], 0.04, 0.4, SOILY));
      [-0.18, -0.42, -0.66, -0.9].forEach((y, k) => { each((l, r, c) => at(l, r, y - 0.035, y + 0.035, 0.46, 0.54, c)); comb(y, 0.45, 0.4, 24, (k - 1.5) / 4, -0.1); });
      add(...pair(s => at(mid + s * wide * 0.3 - 0.04, mid + s * wide * 0.3 + 0.04, -1.2, 0.15, 0.55, 0.62, FRAME)));
      cage(-1.18, 0.17); cage(-1.55, 0.14);
      low = 0.45; tall = 0.62;
    } else if (kind === 'powerharrow') {
      // The trough with the gears, under it the pairs of tines that turn, a board and a packer.
      each((l, r, c) => lean(l, r, [-0.42, 0.06], [-0.34, -0.02], 0.36, 0.58, c));
      for (const [x, , e] of row(0.28, 24)) { const a = rolled * 6 + x * 5, u = Math.cos(a) * e * 0.4, v = Math.sin(a) * e * 0.4; add(group([1, -1].map(s => box(x + s * u - 0.02, x + s * u + 0.02, side * -0.18 + s * v - 0.02, side * -0.18 + s * v + 0.02, 0, 0.35, TINE)))); }
      add(...pair(s => at(mid + s * (wide / 2 + 0.03) - 0.02, mid + s * (wide / 2 + 0.03) + 0.02, -0.55, 0.1, 0.05, 0.45, FRAME)), at(lo, hi, -0.62, -0.58, 0.04, 0.34, SOILY));
      gearbox(-0.36, 0.05, 0.59, 0.95); packer(-1, 0.25);
      low = 0.6; tall = 0.78;
    } else if (kind === 'tiller') {
      // The rotor under a rounded hood, with the flap behind.
      each((l, r, c) => block([l, r, ...span(-0.6, 0.12)], [l, r, ...span(-0.45, -0.02)], 0.55, 0.78, c));
      add(wheel(mid, side * -0.22, 0.26, wide * 0.96, 0, rolled * 3, { rim: null, teeth: 14, z: 0.27, tread: [TINE, SOILY], face: DARK }), lean(lo, hi, [-1, -0.96], [-0.64, -0.6], 0.05, 0.54, FRAME), ...pair(s => at(mid + s * (wide / 2 + 0.04) - 0.03, mid + s * (wide / 2 + 0.04) + 0.03, -0.62, 0.14, 0, 0.66, FRAME)));
      gearbox(-0.42, 0, 0.79, 1.08);
      low = 0.6; tall = 0.76;
    } else if (kind === 'striptill') {
      // For each row a disc that cuts, stars that clear, a tine and two discs that heap up; the land between is left alone.
      for (const [x, c, e] of row(0.75, 18)) { const w = Math.min(0.13, e * 0.25); add(bright(at(x - w, x + w, -0.5, 0.1, 0.56, 0.74, c)), disc(x, -0.02, 0.27), group([lean(x - 0.03, x + 0.03, [-0.4, -0.3], [-0.52, -0.42], 0.02, 0.55, DARK)]), disc(x - w * 1.3, -0.68, 0.2, -0.4), disc(x + w * 1.3, -0.68, 0.2, 0.4), wheel(x, side * -1.05, 0.17, w * 1.8, 0, rolled, { rim: null, teeth: 10, tread: [STEEL, DARK], face: DARK })); }
      box0 = true;
    } else if (kind === 'roller') {
      // Rings side by side the whole width, their beam over them.
      for (const [x, , e] of row(0.22, 40)) add(wheel(x, side * -0.35, 0.29, e * 0.8, 0, rolled, { rim: null, teeth: 14, tread: [TINE, STEEL], face: STEEL }));
      each((l, r, c) => at(l, r, -0.42, -0.28, 0.66, 0.8, c));
      add(...pair(s => at(mid + s * wide * 0.3 - 0.05, mid + s * wide * 0.3 + 0.05, -0.3, 0.16, 0.81, 0.89, FRAME)), ...pair(s => at(mid + s * (wide / 2 + 0.03) - 0.03, mid + s * (wide / 2 + 0.03) + 0.03, -0.42, -0.28, 0.25, 0.8, FRAME)));
      low = 0.6; tall = 0.8;
    } else if (kind === 'weeder') {
      // Rows of long thin tines that comb through the crop.
      [0, -0.3, -0.6, -0.9].forEach((y, k) => { each((l, r, c) => at(l, r, y - 0.03, y + 0.03, 0.62, 0.69, c)); comb(y, 0.61, 0.25, 40, (k - 1.5) / 4, 0.24); });
      add(...pair(s => at(mid + s * wide * 0.3 - 0.035, mid + s * wide * 0.3 + 0.035, -0.95, 0.15, 0.7, 0.77, FRAME)), ...pair(s => small(mid + s * wide * 0.36, 0.35, 0.22, 0.14)));
      low = 0.62; tall = 0.76;
    } else if (kind === 'hoe') {
      // Between the rows of the crop: a unit on its own wheel, with three shares; a camera looks at the rows.
      for (const [x, c, e] of row(0.6, 20)) {
        const w = Math.min(0.11, e * 0.22);
        add(bright(at(x - w * 0.6, x + w * 0.6, -0.85, -0.1, 0.42, 0.54, c)), group([at(x - 0.03, x + 0.03, -0.1, 0.15, 0.46, 0.5, DARK), at(x - 0.03, x + 0.03, -0.1, 0.15, 0.6, 0.64, DARK), at(x - 0.04, x + 0.04, -0.12, -0.08, 0.42, 0.68, DARK)]), small(x, -0.12, 0.17, w * 0.9),
          group([[-0.5, 0], [-0.75, -1], [-0.75, 1]].flatMap(([y, s]) => [at(x + s * w - 0.015, x + s * w + 0.015, y - 0.02, y + 0.02, 0.05, 0.41, STEEL), lean(x + s * w - 0.09, x + s * w + 0.09, [y - 0.06, y + 0.1], [y - 0.02, y + 0.02], 0, 0.049, TINE)])));
      }
      add(at(mid - 0.05, mid + 0.05, 0.2, 0.3, 0.8, 1.35, DARK), at(mid - 0.09, mid + 0.09, 0.05, 0.31, 1.351, 1.47, WHITE));
    } else if (kind === 'spreader') {
      // One hopper; what it throws is far wider: the sections lie on the ground.
      const [a, b] = room ? [0.5, Math.min(body, 2.3)] : [0.2, 1.05], w = room ? 1.1 : 1.0, orange = [226, 120, 30];
      thrown();
      add(...pair(s => wheel(mid + s * 0.38, side * -0.02, 0.27, 0.02, 0, rolled, { rim: null, teeth: 10, z: 0.4, tread: [STEEL, STEEL], face: STEEL })), at(mid - 0.62, mid + 0.62, a - 0.1, b, 0.65, 0.8, DARK),
        ...pair(s => block([mid + s * w * 0.42 - 0.16, mid + s * w * 0.42 + 0.16, ...span(a + 0.12, b - 0.2)], [mid + s * w * 0.5 - w * 0.49, mid + s * w * 0.5 + w * 0.49, ...span(a, b)], 0.801, 1.3, orange)),
        at(mid - w, mid + w, a, b, 1.301, 1.62, orange, { back: [[0.12, 0.88, 0.3, 0.7, WHITE], [0.02, 0.09, 0.3, 0.7, RED], [0.91, 0.98, 0.3, 0.7, RED]], side: [[0.1, 0.9, 0.35, 0.65, WHITE]] }), at(mid - w, mid + w, a, b, 1.621, 1.68, DARK, { top: [[0.04, 0.96, 0.06, 0.94, [236, 234, 224]]] }));
      if (room) axle((a + b) / 2, 0.55, 0.35, 1.0);
      from = b + 0.05; low = 0.43; tall = 0.57;
    } else if (kind === 'slurry') {
      // The tank on its wheels, and behind it the hoses that lay it down between the plants.
      each((l, r, c) => at(l, r, -0.1, 0.1, 0.72, 0.9, c));
      add(group(row(0.3, 40).map(([x]) => lean(x - 0.03, x + 0.03, [-0.5, -0.42], [-0.06, 0.02], 0.02, 0.71, BLACK))), at(mid - 0.3, mid + 0.3, 0.11, 0.4, 0.75, 1.15, DARK), wheel(mid, side * 0.02, 0.22, 0.3, 0, 0, { rim: null, teeth: 12, z: 1.15, tread: [STEEL, DARK], face: STEEL }));
      if (room) {
        const y1 = limit(hitch[1] - 0.9, 1.75, 4.2), l = y1 - 0.6, r = 0.85, c = 0.6 + l / 2;
        add(wheel(mid, side * c, r, l, Math.PI / 2, 0, { rim: null, teeth: 20, z: 1.75, tread: [TANK, TANK], face: shade(TANK, 0.85) }), at(mid - 0.5, mid + 0.5, 0.6, y1 + 0.1, 0.8, 0.95, DARK), at(mid - 0.2, mid + 0.2, c - 0.2, c + 0.2, 2.6, 2.7, DARK));
        axle(c - 0.1, 0.6, 0.45, 1.05, l > 2.6);
        from = y1;
      }
    } else if (kind === 'manure') {
      // A deep box on wheels, with upright beaters behind; what it throws lies on the ground.
      thrown();
      const [a, b] = room ? [0.4, limit(hitch[1] - 0.9, 1.75, 4.4)] : [0.25, 1], w = room ? 1.05 : 0.85, z = room ? 0.95 : 0.6;
      add(at(mid - w * 0.8, mid + w * 0.8, a, b, z - 0.14, z, DARK), block([mid - w * 0.85, mid + w * 0.85, ...span(a, b)], [mid - w, mid + w, ...span(a, b)], z + 0.001, z + 0.95, FRAME, { side: Array.from({ length: 5 }, (_, i) => [0.08 + i * 0.2, 0.11 + i * 0.2, 0, 1, shade(FRAME, 0.7)]), top: [[0.05, 0.95, 0.04, 0.96, SOILY], [0.15, 0.85, 0.1, 0.9, shade(SOILY, 0.8)]] }),
        ...[-0.66, -0.22, 0.22, 0.66].map(s => at(mid + s * w - 0.12, mid + s * w + 0.12, a - 0.28, a - 0.06, z, z + 1.05, STEEL, { back: slats(5, 0, 1, 0.02, 0.98, DARK), side: slats(5, 0, 1, 0.02, 0.98, DARK) })), at(mid - w, mid + w, a - 0.3, a - 0.04, z + 1.051, z + 1.13, FRAME));
      if (room) axle((a + b) / 2, 0.62, 0.45, 1.3, b - a > 2.8);
      from = b; low = 0.4; tall = 0.55;
    } else if (kind === 'mower') {
      // Discs under a cover with a cloth round it, that lays the grass in a swath.
      each((l, r, c) => block([l, r, ...span(-0.92, 0.1)], [l + 0.04, r - 0.04, ...span(-0.72, -0.08)], 0.36, 0.56, c));
      add(at(lo, hi, -0.95, 0.12, 0.08, 0.355, DARK, { back: slats(9, 0, 1, 0, 1, DARK), side: [[0.1, 0.9, 0, 0.9, LUG]] }), ...pair(s => at(mid + s * wide * 0.28 - 0.06, mid + s * wide * 0.28 + 0.06, -0.5, 0.15, 0.561, 0.66, FRAME)));
      gearbox(-0.5, -0.12, 0.57, 0.8);
      low = 0.56; tall = 0.72;
    } else if (kind === 'mulcher') {
      // A steel hood over the flails, and the roller it runs on.
      each((l, r, c) => block([l, r, ...span(-0.62, 0.12)], [l, r, ...span(-0.4, -0.06)], 0.5, 0.74, c));
      add(at(lo, hi, -0.62, 0.12, 0.12, 0.499, FRAME, { front: slats(1, 0.02, 0.98, 0, 0.4, DARK) }), ...pair(s => at(mid + s * (wide / 2 + 0.04) - 0.03, mid + s * (wide / 2 + 0.04) + 0.03, -0.75, 0.14, 0.03, 0.62, FRAME)));
      gearbox(-0.4, 0, 0.75, 1.05); cage(-0.85, 0.12);
      low = 0.55; tall = 0.7;
    } else if (kind === 'rake') {
      // Rotors with arms, on a beam; the tines hang from the arms' ends.
      const all = row(3.2, 8);
      each((l, r, c) => at(l, r, -0.08, 0.08, 0.86, 0.98, c));
      for (const [x, , e] of all) {
        const R = Math.min(e * 0.52, 1.7), arms = Array.from({ length: 10 }, (_, i) => { const a = i * Math.PI / 5 + rolled * 0.8, p = [x + Math.cos(a) * R, side * -0.05 + Math.sin(a) * R]; return [bar([x, side * -0.05, 0.6], [...p, 0.52], 0.05, SILVER), bar([p[0], p[1], 0.26], [p[0] + Math.sin(a) * 0.22, p[1] - Math.cos(a) * 0.22, 0.26], 0.03, YELLOW, 0.46)]; }).flat();
        add(group(arms), at(x - 0.14, x + 0.14, -0.19, 0.09, 0.62, 0.85, DARK), ...pair(s => small(x + s * 0.3, -0.05, 0.18, 0.14)));
      }
      if (pulled) add(bar([mid, side * 0.1, 0.92], [mid, side * (room ? 2 : 0.4), 0.7], 0.16, FRAME));
      low = 0.86; tall = 0.98;
    } else if (kind === 'baler') {
      // The pick-up, and behind it the round chamber where the bale is made.
      const w = limit(wide * 0.36, 0.55, 0.75), r = 0.8;
      each((l, r, c) => at(l, r, 0.02, 0.18, 0.5, 0.62, c));
      add(wheel(mid, side * 0.02, 0.2, wide * 0.94, 0, rolled * 2, { rim: null, teeth: 12, z: 0.24, tread: [TINE, DARK], face: DARK }));
      add(wheel(mid, side * -1.25, r, w * 2, 0, 0, { rim: null, teeth: 18, z: 1.3, tread: [FRAME, FRAME], face: shade(FRAME, 0.86) }), lean(mid - w, mid + w, [-0.46, 0.1], [-0.46, -0.1], 0.72, 1.95, FRAME, { front: [[0.1, 0.9, 0.2, 0.6, DARK]], side: [[0.1, 0.9, 0.4, 0.6, WHITE]] }), ...pair(s => wheel(mid + s * (w + 0.26), side * -1.25, 0.55, 0.42, 0, rolled)));
      add(bar([mid, side * 0.1, 0.8], [mid, side * (room ? 2 : 0.42), 0.66], 0.2, DARK));
      low = 0.62; tall = 0.76;
    } else if (kind === 'lifter') {
      // Potatoes or beet: a share and discs at each row, the web that sieves, and a bunker at the side when it is pulled.
      each((l, r, c) => at(l, r, -0.3, -0.12, 0.52, 0.68, c));
      for (const [x, , e] of row(0.6, 12)) add(disc(x - e * 0.32, 0.02, 0.27, 0.2), disc(x + e * 0.32, 0.02, 0.27, -0.2), group([lean(x - e * 0.22, x + e * 0.22, [-0.1, 0.2], [-0.3, -0.02], 0, 0.16, TINE)]));
      const long1 = Math.min(body, 2.3), back = room ? -1.4 : -1.1;
      add(lean(lo + 0.05, hi - 0.05, [back, -0.32], [back, back + 0.12], 0.3, 0.95, DARK, { front: slats(8, 0.03, 0.97, 0.04, 0.96, TINE) }), ...pair(s => lean(mid + s * wide / 2 - 0.03, mid + s * wide / 2 + 0.03, [back, -0.2], [back, back + 0.25], 0.25, 1.1, FRAME)));
      if (room) { add(at(mid - 0.55, mid + 0.55, 0.45, long1, 0.85, 0.99, DARK), block([mid - 0.7, mid + 0.7, 0.5, long1 - 0.1], [mid - 1.05, mid + 1.05, 0.4, long1], 0.991, 1.95, FRAME, { side: [[0.08, 0.92, 0.55, 0.75, WHITE]], back: [[0.08, 0.92, 0.55, 0.75, WHITE]], top: [[0.05, 0.95, 0.05, 0.95, [170, 134, 82]], [0.2, 0.8, 0.2, 0.8, [188, 152, 98]]] })); axle(1.35, 0.55, 0.45, 1.0); }
      from = long1 + 0.05; low = 0.7; tall = 0.84;
    } else if (kind === 'header' || kind === 'corn') {
      // The cutting table of a combine.
      const table = shade(FRAME, 1.1);
      if (kind === 'header') {
        // The reel turns over the knife: six bats between two stars.
        each((l, r, c) => block([l, r, ...span(-1, -0.12)], [l, r, ...span(-0.5, -0.12)], 0.08, 0.3, c));
        const y = side * -0.8, spin = rolled * 1.4, z = 1.02, bats = Array.from({ length: 6 }, (_, i) => [y + Math.sin(i * Math.PI / 3 + spin) * 0.42, z + Math.cos(i * Math.PI / 3 + spin) * 0.42]);
        add(wheel(mid, side * -0.32, 0.17, wide * 0.96, 0, rolled, { rim: null, teeth: 10, z: 0.48, tread: [SILVER, STEEL], face: DARK }), box(lo + 0.05, hi - 0.05, y - 0.03, y + 0.03, z - 0.03, z + 0.03, DARK));
        for (const [u, v] of bats) add(box(lo + 0.05, hi - 0.05, u - 0.03, u + 0.03, v - 0.025, v + 0.025, YELLOW), group(row(0.35, 30).map(([x]) => box(x - 0.012, x + 0.012, u - 0.012, u + 0.012, v - 0.2, v - 0.03, STEEL))));
        for (const x of [lo + 0.05, hi - 0.05]) for (let i = 0; i < 3; i++) add(bar([x, bats[i][0], bats[i][1]], [x, bats[i + 3][0] + 1e-4, bats[i + 3][1]], 0.03, YELLOW, 0.05));
      } else {
        // Maize: a snout between each two rows, the rollers that pull the stalks down under them.
        each((l, r, c) => at(l, r, -0.45, -0.12, 0.3, 0.62, c));
        const n = limit(Math.round(wide / 0.75), 1, 24), e = wide / n;
        for (let i = 0; i <= n; i++) { const x = lo + i * e, w = Math.min(e * 0.36, 0.27); add(block([x - w * 0.9, x + w * 0.9, ...span(-0.95, -0.46)], [x - w * 0.6, x + w * 0.6, ...span(-0.9, -0.46)], 0.22, 0.6, table), side > 0 ? block([x - w * 0.9, x + w * 0.9, -1.75, -0.951], [x - w * 0.12, x + w * 0.12, -1, -0.951], 0.1, 0.56, YELLOW) : block([x - w * 0.9, x + w * 0.9, 0.951, 1.75], [x - w * 0.12, x + w * 0.12, 0.951, 1], 0.1, 0.56, YELLOW)); }
      }
      add(at(lo, hi, -0.115, 0.1, 0.1, 1.05, table, { front: [[0.02, 0.98, 0.1, 0.9, shade(table, 0.8)]], back: [[0.02, 0.98, 0.1, 0.9, shade(table, 0.8)]] }));
      if (kind === 'header') add(...pair(s => { const x = s < 0 ? lo - 0.08 : hi + 0.08; return block([x - 0.06, x + 0.06, ...span(-1.6, 0.1)], [x - 0.05, x + 0.05, ...span(-0.6, 0.1)], 0.05, 0.8, table); }));
    } else if (kind === 'seeder') {
      // Coulters close to each other under the sections, and a harrow that covers the seed.
      each((l, r, c) => lean(l, r, [-0.44, 0.1], [-0.34, 0.02], 0.44, 0.6, c));
      for (const [x] of row(0.15 * Math.max(1, wide / 3), 24)) add(disc(x, -0.02, 0.17, 0.12), group([lean(x - 0.018, x + 0.018, [-0.42, -0.34], [-0.28, -0.2], 0.06, 0.43, DARK)]), wheel(x, side * -0.58, 0.13, 0.05, 0, rolled, { rim: null, teeth: 10 }));
      add(at(lo, hi, -0.86, -0.8, 0.44, 0.5, FRAME), ...pair(s => at(mid + s * wide * 0.38 - 0.03, mid + s * wide * 0.38 + 0.03, -0.8, -0.3, 0.61, 0.66, FRAME))); comb(-0.84, 0.43, 0.2, 40);
      if (!room) {
        const a = lo + wide * 0.04, b = hi - wide * 0.04;
        add(block([a, b, ...span(-0.36, 0.02)], [a, b, ...span(-0.56, 0.12)], 0.68, 1.05, HOPPER), at(a, b, -0.56, 0.12, 1.051, 1.25, HOPPER, { back: [[0.05, 0.95, 0.3, 0.75, WHITE]], front: [[0.05, 0.95, 0.3, 0.75, WHITE]] }), at(a - 0.02, b + 0.02, -0.58, 0.14, 1.251, 1.32, DARK, { top: [[0.02, 0.98, 0.44, 0.54, LUG]] }));
      }
      box0 = true;
    } else {
      // What stands on its feet, as one piece: the eye is always higher, so the body comes last.
      for (const [l, r, c] of parts) {
        const inset = Math.min(0.12, (r - l) / 4), [a, b] = span(-1, 0.13), body = block([l, r, a, b], [l + inset / 2, r - inset / 2, a + 0.12, b - 0.12], 0.32, 0.78, c);
        const under = [[0.1, 0.35], [-0.4, -0.15]].flatMap(([u, v]) => box(l + inset, r - inset, ...(u < 0 ? [b + u, b + v] : [a + u, a + v]), 0, 0.31, STEEL).faces.slice(0, 4));
        add({ box: [l, r, a, b, 0, 0.78], faces: [...under, ...body.faces.slice(0, 5)], bright: true });
      }
      box0 = true;
    }
    const slim = OWN.includes(kind), [f0, f1] = span(0.15, 0.4);
    if (!slim) add(box(lo, hi, f0, f1, low, tall, FRAME));
    else if (kind !== 'plough' && !(room && kind !== 'rake' && kind !== 'baler')) add(box(mid - 0.45, mid + 0.45, f0, f1, low, tall, DARK));
    // (what stands behind its beam hangs on two arms)
    if (kind === 'powerharrow' || kind === 'potato' || kind === 'lifter') { const reach = kind === 'powerharrow' ? [-0.1, 0.145, 0.6, 0.68] : kind === 'potato' ? [-0.62, 0.145, 0.43, 0.5] : [-0.3, 0.145, 0.7, 0.78]; add(...pair(s => at(mid + s * Math.min(0.38, wide * 0.4) - 0.04, mid + s * Math.min(0.38, wide * 0.4) + 0.04, ...reach, FRAME))); }
    if (pulled) {
      // Pulled: a tongue to the hitch, and wheels and a hopper where there is room for them.
      add(bar([mid, room ? from : f1, 0.6], [hitch[0], hitch[1], 0.6], 0.16, DARK));
      if (room) add(at(hitch[0] - 0.32, hitch[0] - 0.24, hitch[1] - 0.75, hitch[1] - 0.67, 0.05, 0.85, STEEL));      // the stand
      if (room && !slim) {
        add(...pair(s => bar([mid + s * half * 0.6, 0.4, 0.66], [mid + s * 0.12, 2, 0.62], 0.13, FRAME)), ...pair(s => wheel(mid + s * (half * 0.7 + 0.24), 1.2, 0.46, 0.34, 0, rolled)), box(mid - half * 0.7, mid + half * 0.7, 1.1, 1.3, 0.4, 0.52, DARK));
        if (box0 && mount === 3) add(box(mid - half * 0.55, mid + half * 0.55, 0.55, 1.75, 0.75, 0.86, DARK), block([mid - half * 0.5, mid + half * 0.5, 0.7, 1.6], [mid - half, mid + half, 0.42, 1.9], 0.861, 1.4, HOPPER), box(mid - half, mid + half, 0.42, 1.9, 1.401, 1.75, HOPPER, { back: [[0.06, 0.94, 0.3, 0.7, ROOF]], side: [[0.06, 0.94, 0.3, 0.7, ROOF]] }), block([mid - half, mid + half, 0.42, 1.9], [mid - half * 0.85, mid + half * 0.85, 0.6, 1.7], 1.751, 1.88, DARK));
      }
    } else {
      for (const h of high) add(bar([mid + (h[0] < hitch[0] ? -0.4 : 0.4), side > 0 ? f1 : f0, boom ? 1.43 : 0.65], h, 0.1, STEEL));
      if (link && (kind === 'plough' || !OWN.includes(kind) && !['header', 'corn', 'seeder', 'potato'].includes(kind))) add(bar([mid, side * (kind === 'plough' ? 0.72 : 0.37), 1.25], link, 0.07, DARK));      // the upper link
      if (!OWN.includes(kind) && kind !== 'header' && kind !== 'corn' && kind !== 'seeder' && kind !== 'potato') {
        // the tower the upper link holds
        if (high.length) add(...pair(s => lean(mid + s * 0.36 - 0.05, mid + s * 0.36 + 0.05, [0.2, 0.36], [0.24, 0.36], tall + 0.001, 1.22, FRAME)), at(mid - 0.41, mid + 0.41, 0.24, 0.36, 1.221, 1.32, FRAME));
        if (high.length && Math.abs(hitch[1]) > 0.5) add(bar([mid, side * 0.37, 1.24], [hitch[0], hitch[1], 1.2], 0.06, STEEL));
      }
    }
    return pieces;
  }

  // What a pulled tool hangs on: the drawbar under the tractor, from the end of its frame at `from` to the pin at `to`.
  function drawbar(from, to, k) {
    const l = Math.hypot(to[0] - from[0], to[1] - from[1]);
    if (l < 0.05) return [];
    const on = u => [from[0] + (to[0] - from[0]) * u / l, from[1] + (to[1] - from[1]) * u / l];
    return [bar([...on(-0.3), 0.45], [...on(l + 0.09), 0.45], 0.14, STEEL, 0.08), box(from[0] - 0.17, from[0] + 0.17, from[1] + 0.02, from[1] + 0.22, 0.492, 0.8 * k, DARK), wheel(...to, 0.035, 0.035, 0, 0, { rim: null, teeth: 6, z: 0.725, tread: [SILVER, SILVER], face: SILVER })];
  }
  // The cart between the tractor and a tool that is towed behind it, on its wheels at 0; the pin is `long` metres ahead.
  function cart(long, rolled, body = HOPPER) {
    const l = limit(long * 0.45, 0.5, 1.7), w = 1.05, y0 = -Math.min(l, 1.1);
    return [...pair(s => wheel(s * 1.28, 0, 0.62, 0.42, 0, rolled)), box(-1.06, 1.06, -0.09, 0.09, 0.54, 0.7, DARK), box(-0.5, 0.5, y0, l, 0.71, 0.86, DARK), bar([0, l - 0.05, 0.6], [0, long, 0.6], 0.16, DARK), bar([0, y0 + 0.1, 0.6], [0, -0.1, 0.6], 0.16, DARK),
      block([-0.5, 0.5, y0 + 0.1, l - 0.15], [-w, w, y0, l], 0.861, 1.5, body), box(-w, w, y0, l, 1.501, 1.95, body, { back: [[0.1, 0.9, 0.3, 0.6, ROOF]], side: [[0.08, 0.92, 0.3, 0.6, ROOF]] }), block([-w, w, y0, l], [-w * 0.85, w * 0.85, y0 + 0.15, l - 0.15], 1.951, 2.08, DARK)];
  }

  // ---- which make and which kind of tool ----
  // Chosen for each vehicle and implement profile, or read from the names they have.
  const WORDS = { selfsprayer: /self[ -]?propelled.*spray|spray.*self[ -]?propelled|high[ -]?clearance|hidas|[oö]nj[aá]r[oó].*permet|selbstfahr.*spritz|automoteur|autopropuls|automotri[cz]|semovent|samojezdn|samohodn|selvk[oø]r|zelfrijd/,
    case: /\bcase|magnum|puma\b|optum|maxxum|quadtrac|steiger/, challenger: /challenger/, claas: /claas|arion|axion|lexion|xerion/, deutz: /deutz|agrotron/, fendt: /fendt|vario/, holder: /\bholder\b/, jcb: /jcb|fastrac/,
    johndeere: /john ?deere|\bjd\b|\bdeere/, kubota: /kubota/, landini: /landini|landpower|powerfarm/, massey: /massey|ferguson|\bmf\b/, newholland: /new ?holland|\bnh\b/, same: /\bsame\b/, steyr: /steyr/, ursus: /ursus/, valtra: /valtra|valmet/ };
  // (the first that fits: what is said more exactly stands before what is said in general)
  const TOOLS = { sprayer: /spray|permetez|spritze|pulv[eé]ris|pulveriz|opryskiwacz|post[rř]ikova/,
    lifter: /(potato|beet|burgony|r[eé]pa|kartoffel|r[uü]ben).*(harvest|lift|digg|kisz|bet|rod)|\blifter|roder\b/, potato: /potato|burgony|kartoffel|ziemnia|brambor/,
    corn: /corn head|(kukoric|corn|mais).*(adapter|header|cs[oő]t[oö]r|pfl[uü]cker|vorsatz)|cs[oő]t[oö]r/, header: /header|v[aá]g[oó]asztal|schneidwerk/,
    slurry: /slurry|h[ií]gtr[aá]gy|tr[aá]gyal|g[uü]lle|lisier|gnojow/, manure: /manure|muck|szervestr|ist[aá]ll[oó]tr|\bmist|fumier|obornik/,
    planter: /planter|szemenk|kukoric|einzelkorn|monosem|optima|tempo/, spreader: /spread|m[uű]tr[aá]gya|streuer|[eé]pandeur|rozsiewacz/, seeder: /seed ?drill|seeder|seeding|\bdrill|vet[oő]|s[aä]e?mas|semoir|siewnik|sembrad|semin/,
    plough: /plou?gh?\b|plow|\beke|pflug|charrue|p[lł]ug|arado|aratro/, striptill: /strip ?-?till/, tiller: /rotavat|rotary till|talajmar|bodenfr[aä]s|\bfr[aä]se|\btiller/, powerharrow: /power ?harrow|rotary harrow|forg[oó]boron|kreiselegge|herse rotative|\bdrillstar/,
    subsoiler: /subsoil|laz[ií]t|tiefenl|ripper|d[eé]compact|g[lł][eę]bosz/, seedbed: /seed ?bed|kombin[aá]tor|kompaktor|compactor|saatbett|mag[aá]gy/, disc: /\bdis[ck]|t[aá]rcs|scheiben|disque|talerz/, weeder: /weeder|gyomf[eé]s|striegel|tine harrow/, hoe: /\bhoe|sork[oö]zm|\bhacke|hackger|bineuse/,
    cultivator: /cultiv|kultiv|grubber|chisel|g?ruber/, mulcher: /mulch|sz[aá]rz[uú]|flail|topper/, rake: /\brake|rendk|rendsodr|rendk[eé]pz|rendter|schwader|tedder|wender/, baler: /\bbal(er|ing)|b[aá]l[aá]z|\bpresse/,
    mower: /mow|kasza|m[aä]h|fauch|kosiark/, roller: /\broller|\bhenger|walze|rouleau|\bwa[lł]\b/ };
  const named = (words, name) => Object.keys(words).find(k => words[k].test(String(name || '').toLowerCase().replace(/_/g, ' ')));
  let looks = ['aog', 'general'], auto = looks, menuKey = '';
  // What is being done: the kind of tool, or for a tool of no said kind what the job is called ("Spraying").
  let ofJob = ['', 'general'];
  function kind() {
    const job = statusBar && statusBar.jobName || '';
    if (job !== ofJob[0]) ofJob = [job, named(TOOLS, job) || 'general'];
    return looks[1] === 'general' ? ofJob[1] : looks[1];
  }
  function choose() {
    if (!config || !config.vehicle || !config.tool) return;
    const { vehicle: v, tool: t } = config;
    const { selfsprayer, ...makes } = WORDS;
    auto = [named(v.type ? makes : WORDS, profiles && profiles.activeVehicle || v.name) || 'aog', ''];
    const make = Object.hasOwn(MAKES, v.look) ? v.look : auto[0];
    auto[1] = named(TOOLS, profiles && profiles.activeTool) || (v.type === 1 && !t.type ? 'header' : alone(v.type, make) && t.type === 1 ? 'sprayer' : 'general');
    looks = [make, KINDS.includes(t.look) ? t.look : auto[1]];
    const key = JSON.stringify([v.look, t.look, v.type, auto, I18n.language, I18n.text('General')]);
    if (key !== menuKey) { menuKey = key; menu(); }
  }
  // The choice stands under the type of the vehicle, the implement's under its type too. It is saved with the profile at once.
  addEventListener('languagechange-app', () => { menuKey = ''; choose(); });
  const NAMES = { aog: 'AgOpenGPS', case: 'Case IH', challenger: 'Challenger', claas: 'Claas', deutz: 'Deutz-Fahr', fendt: 'Fendt', holder: 'Holder', jcb: 'JCB', johndeere: 'John Deere',
    kubota: 'Kubota', landini: 'Landini', massey: 'Massey Ferguson', newholland: 'New Holland', same: 'Same', steyr: 'Steyr', ursus: 'Ursus', valtra: 'Valtra', selfsprayer: tr('Self-propelled sprayer') };
  const SORTS = { general: tr('General'), plough: tr('Plough'), cultivator: tr('Cultivator'), subsoiler: tr('Subsoiler'), disc: tr('Disc harrow'), seedbed: tr('Seedbed cultivator'), powerharrow: tr('Power harrow'),
    tiller: tr('Rotary tiller'), striptill: tr('Strip-till'), roller: tr('Roller'), seeder: tr('Seed drill'), planter: tr('Row crop planter'), potato: tr('Potato planter'), weeder: tr('Tine weeder'), hoe: tr('Row crop hoe'),
    sprayer: tr('Sprayer'), spreader: tr('Fertiliser spreader'), slurry: tr('Slurry tanker'), manure: tr('Manure spreader'), mower: tr('Mower'), mulcher: tr('Mulcher'), rake: tr('Rake'), baler: tr('Baler'),
    header: tr('Combine header'), corn: tr('Corn header'), lifter: tr('Root crop harvester') };
  // As AgOpenGPS's brands: a picture and a name for each, the make drawn on the type of machine that is chosen.
  function menu() {
    const type = limit(config.vehicle.type | 0, 0, 2);
    const tiles = (box, key, title, list, own, say, draw) => {
      const head = document.createElement('div'), grid = document.createElement('div'), now = cfgGet(key) || '';
      head.className = 'cfg-label'; head.textContent = title; grid.className = 'ml-tiles';
      for (const k of ['', ...Object.keys(list)]) {
        if (k === 'selfsprayer' && type) continue;      // (steers by the wheels before, as a tractor)
        const tile = document.createElement('button'), pic = document.createElement('canvas'), name = document.createElement('span');
        tile.className = 'vc-typecard' + (k === now ? ' active' : ''); tile.dataset.look = k; tile.setAttribute('translate', 'no');
        pic.width = 264; pic.height = 156; pic.drawIt = () => picture(pic, draw(k || own));
        name.textContent = k ? say(list[k]) : I18n.text('Auto') + ': ' + say(list[own]);
        tile.onpointerdown = e => { e.stopPropagation(); transport.send('config.set|' + key + ':' + k); };     // (saved at once: no edit left open)
        tile.append(pic, name); grid.append(tile); seen.observe(pic);
      }
      box.replaceChildren(head, grid);
    };
    for (const box of document.querySelectorAll('.machine-look'))
      if (box.dataset.of === 'tool') tiles(box, 'tool.look', tr('Kind of tool'), SORTS, auto[1], n => I18n.text(n), implement);
      else tiles(box, 'vehicle.look', tr('Make of the machine'), NAMES, auto[0], n => n === NAMES.selfsprayer ? I18n.text(n) : n, make => ({ eye: [7, 10, 5], groups: bodyOf(type, make)(1.9, 2.8, 0, 0, MAKES[make]) }));
  }
  // Drawn when they first come on screen: nothing to do for a window that stays closed.
  const seen = new IntersectionObserver(list => { for (const { target, isIntersecting } of list) if (isIntersecting) { seen.unobserve(target); target.drawIt(); } });
  function implement(kind) {
    const spans = Array.from({ length: 6 }, (_, i) => ({ left: i * 0.7 - 2.1, right: i * 0.7 - 1.4 })), colours = [[78, 168, 62]]; colours[-1] = colours[0];
    const front = kind === 'header' || kind === 'corn', pulled = !front && !['mower', 'mulcher', 'plough', 'subsoiler', 'powerharrow', 'tiller', 'weeder', 'hoe'].includes(kind), y = front ? -1.2 : pulled ? 3.6 : 1.2;
    return { eye: front ? [6, 9, 6] : kind === 'plough' ? [-8, -7, 6] : [6, -9, 6], groups: [{ pieces: tool(front ? 0 : pulled ? 3 : 1, spans, colours, [0, y], [[-0.42, y, 0.8], [0.42, y, 0.8]], 0, kind) }] };
  }
  // The same solids on a small canvas of their own, seen from `eye`, as large as fits.
  function picture(canvas, { groups, eye }) {
    const g2 = canvas.getContext('2d'), unit = v => { const l = Math.hypot(...v); return v.map(c => c / l); }, dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    const boxes = groups.flatMap(g => g.pieces.map(p => p.box)), mid = [0, 2, 4].map(i => (Math.min(...boxes.map(b => b[i])) + Math.max(...boxes.map(b => b[i + 1]))) / 2);
    const from = eye.map((v, i) => v * 1.6 + (i < 2 ? mid[i] : 0)), look = unit(mid.map((v, i) => v - from[i])), right = unit([look[1], -look[0], 0]);
    const up = [right[1] * look[2] - right[2] * look[1], right[2] * look[0] - right[0] * look[2], right[0] * look[1] - right[1] * look[0]];
    const flat = p => { const d = from.map((v, i) => p[i] - v), z = dot(d, look); return [dot(d, right) / z, -dot(d, up) / z]; };
    const all = groups.flatMap(g => g.pieces.flatMap(p => p.faces.flatMap(f => f.at.map(flat)))), xs = all.map(p => p[0]), ys = all.map(p => p[1]);
    const lo = [Math.min(...xs), Math.min(...ys)], hi = [Math.max(...xs), Math.max(...ys)], k = Math.min((canvas.width - 8) / (hi[0] - lo[0]), (canvas.height - 8) / (hi[1] - lo[1]));
    const put = p => { const q = flat(p); return [canvas.width / 2 + (q[0] - (lo[0] + hi[0]) / 2) * k, canvas.height / 2 + (q[1] - (lo[1] + hi[1]) / 2) * k]; };
    const fill = (at, c, lit) => {
      g2.beginPath(); at.forEach((p, i) => g2[i ? 'lineTo' : 'moveTo'](...put(p))); g2.closePath();
      g2.fillStyle = g2.strokeStyle = `rgb(${c.map(v => Math.min(255, Math.round(v * lit))).join(',')})`; g2.lineWidth = 0.7; g2.fill(); g2.stroke();     // (the stroke closes the seams)
    };
    g2.clearRect(0, 0, canvas.width, canvas.height);
    for (const faces of ordered(tree(groups.flatMap(g => g.pieces.map(p => item(p)))), from)) for (const f of faces) {
      const n = [f.x, f.y, f.z];
      if (dot(n, from) <= f.k) continue;
      const lit = 0.68 + 0.46 * Math.max(0, dot(n, eye[1] > 0 ? [0.42, 0.36, 0.83] : [0.42, -0.36, 0.83]));
      fill(f.at, f.colour, lit);
      for (const m of f.on) fill(m.at, m.colour, lit);
    }
  }

  // ---- painting ----
  // A piece as the tree takes it. Its points are [x, y, z] of its own frame, which are drawn, and after them [x, y, z] of the
  // frame of the tree (`to` leads there): a trailed implement stands at an angle to the tractor.
  function item(piece, to, g) {
    const point = to ? p => [...p, ...to(p)] : p => [p[0], p[1], p[2], p[0], p[1], p[2]];
    return boxed({ parts: piece.parts, round: piece.round, to, g, bright: piece.bright, faces: piece.faces.map(f => {
      const a = f.at[0], b = f.at[1], d = f.at[f.at.length - 1], u = [b[0] - a[0], b[1] - a[1], b[2] - a[2]], v = [d[0] - a[0], d[1] - a[1], d[2] - a[2]];
      const x = u[1] * v[2] - u[2] * v[1], y = u[2] * v[0] - u[0] * v[2], z = u[0] * v[1] - u[1] * v[0], l = Math.hypot(x, y, z) || 1;
      return { at: f.at.map(point), colour: f.colour, on: f.on.map(m => ({ colour: m.colour, at: m.at.map(point) })), g, bright: piece.bright, x: x / l, y: y / l, z: z / l, k: (x * a[0] + y * a[1] + z * a[2]) / l };
    }) });
  }
  // The ways in which gaps are looked for: those of the tree's frame, then those of each frame that stands at an angle to it.
  const ALONG = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
  let ways = ALONG;
  function boxed(it) {
    const m = ways.length, b = it.box = new Float64Array(m * 2);
    for (let i = 0; i < m; i++) { b[i * 2] = 1e9; b[i * 2 + 1] = -1e9; }
    for (const { at } of it.faces) for (let j = 0; j < at.length; j++) {
      const p = at[j], x = p[3], y = p[4], z = p[5];
      if (x < b[0]) b[0] = x; if (x > b[1]) b[1] = x;
      if (y < b[2]) b[2] = y; if (y > b[3]) b[3] = y;
      if (z < b[4]) b[4] = z; if (z > b[5]) b[5] = z;
      for (let i = 3; i < m; i++) { const w = ways[i], v = w[0] * x + w[1] * y + w[2] * z; if (v < b[i * 2]) b[i * 2] = v; if (v > b[i * 2 + 1]) b[i * 2 + 1] = v; }
    }
    return it;
  }
  const NEAR = 2e-3, over = (n, d, p) => n[0] * p[3] + n[1] * p[4] + n[2] * p[5] - d;
  // How far a piece reaches before and behind a plane.
  function reach(it, n, d) {
    let lo = -d, hi = -d;
    for (let i = 0; i < 3; i++) { const a = n[i] * it.box[i * 2], b = n[i] * it.box[i * 2 + 1]; lo += Math.min(a, b); hi += Math.max(a, b); }
    if (lo >= -NEAR || hi <= NEAR) return [lo, hi];
    lo = 1e9; hi = -1e9;
    for (const f of it.faces) for (const p of f.at) { const v = over(n, d, p); if (v < lo) lo = v; if (v > hi) hi = v; }
    return [lo, hi];
  }
  // The part of a ring of points on one side of a plane.
  function clip(at, n, d, side) {
    const out = [];
    for (let i = 0; i < at.length; i++) {
      const p = at[i], q = at[(i + 1) % at.length], a = side * over(n, d, p), b = side * over(n, d, q);
      if (a >= 0) out.push(p);
      if (a * b < 0) out.push(mix(p, q, a / (a - b)));
    }
    return out;
  }
  function part(it, n, d, side) {
    const faces = [];
    for (const f of it.faces) {
      const at = clip(f.at, n, d, side);
      if (at.length > 2) faces.push({ ...f, at, on: f.on.map(m => ({ colour: m.colour, at: clip(m.at, n, d, side) })).filter(m => m.at.length > 2) });
    }
    return faces.length ? [boxed({ ...it, parts: null, faces })] : [];
  }
  const apart = items => items.flatMap(it => it.parts ? it.parts.map(p => item({ ...p, bright: it.bright }, it.to, it.g)) : [it]);
  function parted(items, n, d, deep, was, way) {
    const behind = [], before = [];
    for (const it of items) {
      const [lo, hi] = way === undefined ? reach(it, n, d) : [it.box[way * 2] - d, it.box[way * 2 + 1] - d];
      const under = hi <= NEAR, above = lo >= -NEAR;
      if (under && (!above || lo + hi < 0)) behind.push(it); else if (above) before.push(it); else { behind.push(...part(it, n, d, -1)); before.push(...part(it, n, d, 1)); }
    }
    if (!was && !(behind.length && before.length)) return { faces: items.flatMap(it => it.faces) };
    return { n, d, way, behind: tree(behind, deep + 1, was && was.behind), before: tree(before, deep + 1, was && was.before) };
  }
  // { n, d, behind, before }: a plane and what lies on its sides; or { faces } of what stands alone. `was`: the tree of the
  // same machine a moment ago. Its planes are taken again (any plane is right, only the search for good ones takes long).
  function tree(items, deep = 0, was = null) {
    if (items.length < 2) return { faces: items.length ? items[0].faces : [] };
    if (was && was.n) return Object.assign(parted(was.apart ? apart(items) : items, was.n, was.d, deep, was, was.way), { apart: was.apart });
    // A plane across one of the ways that goes between them, as near to the middle as there is one.
    let best = 1e9, cut = null;
    for (let i = 0; i < ways.length; i++) {
      const by = [...items].sort((a, b) => a.box[i * 2] - b.box[i * 2]);
      for (let j = 1, top = by[0].box[i * 2 + 1]; j < by.length; j++) {
        const low = by[j].box[i * 2], off = Math.abs(j - by.length / 2);
        if (top <= low + NEAR && off < best) { best = off; cut = { i, d: (top + low) / 2, by, j }; }
        top = Math.max(top, by[j].box[i * 2 + 1]);
      }
    }
    if (cut) return parted(items, ways[cut.i], cut.d, deep, null, cut.i);
    if (items.some(it => it.parts)) return Object.assign(tree(apart(items), deep + 1), { apart: true });
    // None does: the plane of a side that cuts the fewest.
    const planes = [], every = Math.max(1, Math.floor(items.length / 8));
    for (let i = 0; i < items.length; i += every) {
      const sides = items[i].round ? items[i].faces.filter(f => f.at.length > 4) : items[i].faces;    // (of a wheel only the two flat ones)
      for (const { at } of sides) {
        const a = at[0], b = at[1], c = at[at.length - 1], u = [b[3] - a[3], b[4] - a[4], b[5] - a[5]], v = [c[3] - a[3], c[4] - a[4], c[5] - a[5]];
        const n = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]], l = Math.hypot(...n);
        if (l > 1e-9) { for (let k = 0; k < 3; k++) n[k] /= l; planes.push([n, n[0] * a[3] + n[1] * a[4] + n[2] * a[5]]); }
      }
    }
    best = 1e9;
    for (const [n, d] of planes) {
      let behind = 0, before = 0, both = 0;
      for (const it of items) { const [lo, hi] = reach(it, n, d); if (hi <= NEAR) behind++; else if (lo >= -NEAR) before++; else both++; if (both * 4 >= best) break; }
      const cost = both * 4 + Math.abs(behind - before);
      if (cost < best && (both || behind) && (both || before)) { best = cost; cut = [n, d]; }
    }
    if (!cut || deep > 40) return { faces: items.flatMap(it => it.faces) };
    return parted(items, ...cut, deep);
  }
  // The sides in the order in which they are painted for an eye there.
  function ordered(node, eye, out = []) {
    if (node.faces) { out.push(node.faces); return out; }
    const near = node.n[0] * eye[0] + node.n[1] * eye[1] + node.n[2] * eye[2] > node.d;
    ordered(near ? node.behind : node.before, eye, out);
    return ordered(near ? node.before : node.behind, eye, out);
  }
  // A place of its own on the field: from its metres to those round the camera, and back; `s` and `c` of its heading.
  function frame(e, n, heading) {
    const s = Math.sin(heading), c = Math.cos(heading), de = e - camE, dn = n - camN;
    return { s, c, de, dn, put: p => [de + p[0] * c + p[1] * s, dn - p[0] * s + p[1] * c, p[2]], back: q => [(q[0] - de) * c - (q[1] - dn) * s, (q[0] - de) * s + (q[1] - dn) * c, q[2]] };
  }
  function hull(points) {
    points.sort((a, b) => a[0] - b[0] || a[1] - b[1]);
    const half = list => { const h = []; for (const p of list) { while (h.length > 1 && (h[h.length - 1][0] - h[h.length - 2][0]) * (p[1] - h[h.length - 2][1]) - (h[h.length - 1][1] - h[h.length - 2][1]) * (p[0] - h[h.length - 2][0]) <= 0) h.pop(); h.push(p); } h.pop(); return h; };
    return [...half(points), ...half([...points].reverse())];
  }
  // The outlines of the shadows on the ground.
  function shadesOf(pieces, place) {
    const shades = [], sx = SHADE[0] * place.c - SHADE[1] * place.s, sy = SHADE[0] * place.s + SHADE[1] * place.c;
    for (const { box: b, faces } of pieces.flatMap(p => p.parts && p.parts.length < 24 ? p.parts : [p])) {
      if (b[5] - b[4] < 0.15 && b[1] - b[0] < 0.4 && b[3] - b[2] < 0.4) continue;
      const at = [], corner = (x, y, z) => at.push([x + sx * z, y + sy * z]);
      // (the corners of a block or a bar are those above and those below it; of all else the room it takes is enough)
      if (faces.length === 6) for (const f of [faces[4], faces[5]]) for (const q of f.at) corner(...q);
      else for (const x of [b[0], b[1]]) for (const y of [b[2], b[3]]) for (const z of [b[4], b[5]]) corner(x, y, z);
      shades.push(hull(at));
    }
    return shades;
  }
  // From the metres of a frame to the screen: [x, y, z, 1] of each row.
  function lens(f) {
    const m = perspM, row = i => [m[i] * f.c - m[i + 1] * f.s, m[i] * f.s + m[i + 1] * f.c, m[i + 2], m[i] * f.de + m[i + 1] * f.dn + m[i + 3]];
    return [row(0), row(4), row(12)];
  }
  let shadow = null, colour = null;
  function shadows(canvas, groups, solid = 1) {
    const cmds = [];
    for (const g of groups) {
      const [X, Y, W] = lens(g.frame);
      for (const ring of g.shades) for (let i = 0; i <= ring.length; i++) {
        if (i === ring.length) { cmds.push(CK.CLOSE_VERB); break; }
        const [x, y] = ring[i], w = W[0] * x + W[1] * y + W[3];
        if (w < 1) return;
        cmds.push(i ? CK.LINE_VERB : CK.MOVE_VERB, (X[0] * x + X[1] * y + X[3]) / w, (Y[0] * x + Y[1] * y + Y[3]) / w);
      }
    }
    const path = cmds.length && CK.Path.MakeFromCmds(cmds);
    if (!path) return;
    if (!shadow) { shadow = new CK.Paint(); shadow.setAntiAlias(true); shadow.setColor(CK.Color(0, 0, 0, 0.38)); }
    shadow.setAlphaf(0.38 * solid);
    canvas.drawPath(path, shadow); path.delete();
  }
  // (as many corners as were ever needed at once; kept, so that nothing is thrown away with each frame)
  let xy = new Float32Array(24000), rgb = new Uint32Array(12000), px = new Float32Array(64);
  // `sides`: lists of sides, those behind first; each knows its group, which has a frame of its own. `only`: that group alone.
  function paint(canvas, sides, groups, eye, only) {
    const night = mapIsDay ? 1 : 0.86;
    let n = 0, X, Y, W, last = null, ex, ey, ez, lx, ly;
    const fan = (at, c, lit) => {
      const count = at.length;
      for (let i = 0; i < count; i++) {
        const p = at[i], w = W[0] * p[0] + W[1] * p[1] + W[2] * p[2] + W[3];
        if (w < 1) return false;
        px[i * 2] = (X[0] * p[0] + X[1] * p[1] + X[2] * p[2] + X[3]) / w; px[i * 2 + 1] = (Y[0] * p[0] + Y[1] * p[1] + Y[2] * p[2] + Y[3]) / w;
      }
      if (n + count * 3 > rgb.length) { const a = xy, b = rgb; xy = new Float32Array(a.length * 2); xy.set(a); rgb = new Uint32Array(b.length * 2); rgb.set(b); }
      const v = (0xff000000 | (Math.min(255, c[0] * lit) << 16) | (Math.min(255, c[1] * lit) << 8) | Math.min(255, c[2] * lit)) >>> 0;
      for (let i = 2; i < count; i++) for (const k of [0, i - 1, i]) { xy[n * 2] = px[k * 2]; xy[n * 2 + 1] = px[k * 2 + 1]; rgb[n++] = v; }
      return true;
    };
    for (const faces of sides) {
      for (const q of faces) {
        if (only && !only(q.g)) continue;
        if (q.g !== last) {
          last = q.g;
          const f = groups[last].frame;
          [ex, ey, ez] = f.back(eye); lx = LIGHT[0] * f.c - LIGHT[1] * f.s; ly = LIGHT[0] * f.s + LIGHT[1] * f.c; [X, Y, W] = lens(f);
        }
        if (q.x * ex + q.y * ey + q.z * ez <= q.k) continue;       // it looks away
        const light = Math.max(0, q.x * lx + q.y * ly + q.z * LIGHT[2]), lit = (q.bright ? 0.78 + 0.26 * light : 0.62 + 0.48 * light) * night;
        if (fan(q.at, q.colour, lit)) for (const m of q.on) fan(m.at, m.colour, m.colour === LAMP || m.colour === RED ? 1 : lit);
      }
    }
    if (!n) return;
    if (!colour) { colour = new CK.Paint(); colour.setAntiAlias(true); }
    const mesh = CK.MakeVertices(CK.VertexMode.Triangles, xy.subarray(0, n * 2), null, rgb.subarray(0, n), null, true);
    canvas.drawVertices(mesh, CK.BlendMode.Dst, colour); mesh.delete();
  }

  // How far each machine has gone, so that its wheels roll: the one nearest to where it was.
  let rolls = [];
  function rolled(p) {
    const now = performance.now();
    rolls = rolls.filter(r => now - r.at < 2000);
    let r = null, best = 3;
    for (const o of rolls) { const d = Math.hypot(o.e - p.e, o.n - p.n); if (d < best) { best = d; r = o; } }
    if (!r) rolls.push(r = { e: p.e, n: p.n, way: 0 });
    r.way = (r.way + (p.e - r.e) * Math.sin(p.heading) + (p.n - r.n) * Math.cos(p.heading)) % 1000;
    r.e = p.e; r.n = p.n; r.at = now;
    return r.way;
  }

  // A reversible plough throws the soil to where the last pass lies: seen as it is set in, from where it was lifted.
  const soil = { side: 1, down: false, e: 0, n: 0, known: false };
  function thrown(t, wide) {
    const down = !!(tick && tick.sections && tick.sections.some(s => s > 0 && s < 4)), e = t.e, n = t.n;
    if (down && !soil.down && soil.known) {
      const beside = (soil.e - e) * Math.cos(t.heading) - (soil.n - n) * Math.sin(t.heading);
      if (Math.abs(beside) > wide * 0.4 && Math.abs(beside) < wide * 3) soil.side = Math.sign(beside);
    }
    soil.down = down;
    if (down) { soil.e = e; soil.n = n; soil.known = true; }
    return soil.side;
  }

  // At most so often, and never more than a small part of the time: on a cheap tablet it takes 40 ms, and ten a second left
  // little for the rest. Where the machine and its implement stand is drawn anew in each frame all the same.
  const REBUILD_MS = 100, REBUILD_SHARE = 25, REBUILD_MOST = 500, built = new Map();
  let tints = null;
  // An implement is drawn where its working point is, but never inside the machine: with a length too short to be true (that of the
  // hitch alone, say) it stands just behind the tyres, or before the nose. A combine's header has its knife at that point. Returns
  // how far it goes from the machine, `y` metres ahead of whose axle the point is.
  const far = new Map();
  function clear(mount, type, look, tw, wb, spans, kind, turned, y) {
    const key = [mount, type, alone(type, look), tw, wb, kind, turned, y.toFixed(2), spans[0].left, spans[spans.length - 1].right, spans.length].join();
    if (far.has(key)) return far.get(key);
    const boxes = pieces => pieces.flatMap(p => p.parts || p).map(p => p.box), way = mount === 0 ? 1 : -1, back = way > 0 && (kind === 'header' || kind === 'corn') ? 1 : 0, gap = way > 0 && type === 1 ? 0.4 : 0.06;
    const body = boxes(bodyOf(type, look)(tw, wb, 0, 0).flatMap(g => g.pieces)), held = boxes(tool(mount, spans, { [-1]: DARK }, [0, 0], [], 0, kind, turned));
    let more = -back;
    for (const b of body) for (const h of held) {
      if (Math.min(b[1], h[1]) - Math.max(b[0], h[0]) < 0.02 || Math.min(b[5], h[5]) - Math.max(b[4], h[4]) < 0.02) continue;
      more = Math.max(more, gap + (way > 0 ? b[3] - (h[2] + y) : h[3] + y - b[2]));
    }
    if (far.size > 50) far.clear();
    far.set(key, more = Math.min(more, 6));
    return more;
  }
  function machine(canvas, p) {
    const veh = config && config.vehicle, tw = veh && veh.trackWidth, wb = veh && veh.wheelbase;
    if (!(tw > 0.3 && wb > 0.5)) return false;
    const i = perspMInv, eye = [i[2] / i[14], i[6] / i[14], i[10] / i[14]], steer = (tick && tick.vehicleSteerAngle || 0) * Math.PI / 180, way = rolled(p);
    const [brand, sort] = config.look || looks;     // (config.look: another machine than the own one is drawn)
    const own = frame(p.e, p.n, p.heading), at = own.back(eye), t = renderTool(), spans = scene && scene.toolSections, held = t && (t.e || t.n) && spans && spans.length;
    if (held && !tints) { tints = SKP.sectionFill.map(f => [...f.getColor()].slice(0, 3).map(v => v * 255)); tints[-1] = tints[5]; }
    const mount = (config.tool && config.tool.type) | 0, self = alone(limit(veh.type | 0, 0, 2), brand), end = self && mount === 1 ? -1.5 * limit(wb / 3.2, 0.7, 1.35) : mount === 0 ? (veh.type === 1 ? 0.95 : wb + 0.8) : veh.type === 1 ? -wb - 1 : veh.type === 2 ? -wb / 2 - 1.1 : -0.55;
    const wheels = limit(veh.type | 0, 0, 2), side = held && sort === 'plough' && !config.look ? thrown(t, spans[spans.length - 1].right - spans[0].left) : 1, named = self && mount === 1 && sort === 'sprayer' ? 'boom' : KINDS.includes(sort) ? sort : 'general';
    const off = held && mount < 2 ? (mount === 0 ? 1 : -1) * clear(mount, wheels, brand, tw, wb, spans, named, side, own.back([t.e - camE, t.n - camN, 0])[1]) : 0;
    const place = held && frame(t.e + Math.sin(t.heading) * off, t.n + Math.cos(t.heading) * off, t.heading), local = (x, y, z) => place.back(own.put([x, y, z]));
    // The pin on the tractor. Behind a cart the tool hangs on that, where its own length says.
    const pin = held && mount >= 2 && tick && (tick.hitchE || tick.hitchN) ? own.back([tick.hitchE - camE, tick.hitchN - camN, 0]) : [0, end, 0], towed = config.tool && config.tool.trailingHitchLength + config.tool.trailingToolToPivotLength;
    const told = held && (mount === 2 && towed > 0.3 ? [0, towed, 0] : local(...pin)), hub = held && mount === 2 && towed > 0.3 && place.put(told), ahead = hub && own.put(pin), pull = hub ? Math.hypot(ahead[0] - hub[0], ahead[1] - hub[1]) : 0;
    const wagon = pull > 1.2 ? frame(hub[0] + camE, hub[1] + camN, Math.atan2(ahead[0] - hub[0], ahead[1] - hub[1])) : null, cartBent = wagon ? Math.atan2(ahead[0] - hub[0], ahead[1] - hub[1]) - p.heading : 0;
    // Built again at once when the machine is another one or a section switches; for what moves on it (the wheels, the hitch) some
    // times a second; not for the side it is seen from.
    const slot = config.look ? 'other ' + brand + sort : 'own', was = built.get(slot), now = performance.now(), round = (v, by) => Math.round(v / by);
    const of = [brand, sort, wheels, tw, wb, mount, side, held ? spans : null, held && tick ? String(tick.sections) : ''];
    const moving = [round(steer, 0.01), round(way, 0.02), round(p.heading, 0.01), ...(held ? [round(told[0], 0.02), round(told[1], 0.02), round(t.heading - p.heading, 0.01), round(cartBent, 0.01), round(pull, 0.05)] : [])];
    const same = (a, b) => a.length === b.length && a.every((v, i) => v === b[i]);
    let made = was;
    if (!was || !same(was.of, of) || (now - was.time >= limit(was.cost * REBUILD_SHARE, REBUILD_MS, REBUILD_MOST) && !same(was.moving, moving))) {
      const groups = bodyOf(wheels, brand)(tw, wb, steer, way, MAKES[brand] || MAKES.aog, held && mount === 0 ? own.back(place.put([0, 0, 0]))[1] - (named === 'header' || named === 'corn' ? 0.11 : 0.41) : 0), all = [], shades = [];
      const turns = [...groups.filter(g => g.turned).map(g => g.turned), ...(held && t.heading !== p.heading ? [t.heading - p.heading] : []), ...(wagon ? [cartBent] : [])];
      const bent = held ? t.heading - p.heading : 0, again = was && same(was.of.slice(0, 8), of.slice(0, 8)) && same(was.turned, groups.map(g => g.turned || 0)) && Math.abs(bent - was.bent) < 0.06 && Math.abs(cartBent - was.cartBent) < 0.06;
      ways = again ? was.ways : [...ALONG, ...turns.flatMap(a => [[Math.cos(a), -Math.sin(a), 0], [Math.sin(a), Math.cos(a), 0]])];
      const add = (pieces, f, turned) => { for (const p of pieces) all.push(item(p, turned ? q => own.back(f.put(q)) : null, shades.length)); shades.push(shadesOf(pieces, f)); };
      for (const g of groups) add(g.pieces, frame(p.e, p.n, p.heading + (g.turned || 0)), g.turned);
      if (held && mount >= 2) {
        const a = veh.type === 2 ? -steer / 2 : 0, k = limit(wb / (veh.type ? 3.6 : 2.7), 0.6, 1.5), y = veh.type === 1 ? -wb - 0.6 * k : veh.type === 2 ? -wb / 2 - k : -0.45 * k;
        all.push(...drawbar([Math.sin(a) * y, Math.cos(a) * y], pin.slice(0, 2), k).map(q => item(q, null, 0)));
      }
      if (held) {
        const lit = (tick && tick.sections || []).map(s => tints[s] || tints[5]); lit[-1] = tints[5];
        add(tool(mount, spans, lit, told, mount === 0 && wheels === 1 ? [] : named === 'boom' ? [local(-0.4, end, 1.43), local(0.4, end, 1.43)] : [local(-tw * 0.22, end, 0.8), local(tw * 0.22, end, 0.8)], way, named, side, mount === 0 && wheels === 1 ? null : local(0, mount === 0 ? end - 0.05 : veh.type ? end + 0.3 : -0.68, mount === 0 ? 0.95 : 1.2)), place, true);
        if (wagon) add(cart(pull, way), wagon, true);
      }
      if (built.size > 12) built.clear();
      built.set(slot, made = { of, moving, time: now, turned: groups.map(g => g.turned || 0), shades, tree: tree(all, 0, again ? was.tree : null), ways, bent: again ? was.bent : bent, cartBent: again ? was.cartBent : cartBent });
      ways = ALONG;
      made.cost = again && was.cost ? was.cost * 0.7 + (performance.now() - now) * 0.3 : REBUILD_MS / REBUILD_SHARE;    // (the first one, with the search, tells nothing)
    }
    const groups = made.shades.map((shades, i) => ({ shades, frame: i < made.turned.length ? frame(p.e, p.n, p.heading + made.turned[i]) : i > made.turned.length && wagon ? wagon : place }));
    const sides = ordered(made.tree, at), tooled = made.turned.length, [body, work] = [ScreenView.opacity('solid'), ScreenView.opacity('tool')];
    if (groups.length === tooled || body === work) {
      shadows(canvas, groups, body);
      ScreenView.drawn('solid', canvas, () => paint(canvas, sides, groups, eye));
      return true;
    }
    // Each as solid as it is set to be: the implement is behind or before the whole machine.
    const parts = [['solid', g => g < tooled], ['tool', g => g >= tooled]];
    if (at[1] < end !== (mount !== 0)) parts.reverse();
    for (const [part, mine] of parts) shadows(canvas, groups.filter((_, g) => mine(g)), ScreenView.opacity(part));
    for (const [part, mine] of parts) ScreenView.drawn(part, canvas, () => paint(canvas, sides, groups, eye, mine));
    return true;
  }

  // Trouble here never costs the map its picture: then it is drawn flat, as before.
  let given = false;
  const flat = [drawHitchSk, toolFootprintSk, vehicleSk, svennArrowSk], tram = drawTramLinesSk, shown = () => !given && config && (solid() || above()) && config.vehicle && config.vehicle.trackWidth > 0.3 && config.vehicle.wheelbase > 0.5 && !!renderPose();
  const tried = (canvas, draw) => {
    const saves = canvas.getSaveCount();
    try { return draw(); } catch (e) { given = true; console.warn('solid', e); return false; }
    finally { canvas.restoreToCount(saves); }
  };
  drawTramLinesSk = canvas => { tram(canvas); if (!given) tried(canvas, () => sky(canvas)); };
  drawHitchSk = canvas => { if (!shown()) ScreenView.drawn('tool', canvas, () => flat[0](canvas)); };
  // The arrow in front lies on the field: the machine hides it, not the other way round.
  svennArrowSk = (canvas, p) => { if (!shown()) flat[3](canvas, p); };
  toolFootprintSk = canvas => { if (shown()) flat[3](canvas, renderPose()); else ScreenView.drawn('tool', canvas, () => flat[1](canvas)); };
  vehicleSk = (canvas, p) => { if (!shown() || !tried(canvas, () => machine(canvas, p))) ScreenView.drawn('solid', canvas, () => flat[2](canvas, p)); };
  implementKind = kind;
  return { choose, get implement() { return looks[1]; } };
})();
