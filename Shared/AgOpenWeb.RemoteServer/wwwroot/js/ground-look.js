// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// The ground and the work done on it, as they look in the field (Screen & Alerts › Field Texture, Realistic Work): stubble that turns to
// furrows behind a cultivator, tilled soil with rows coming up behind a drill, a crop with wheel tracks and a wet shine
// behind a sprayer, grass in swaths behind a mower. What is shown goes by the kind of implement (js/machines.js: implementKind); the rows
// run as the implement went. With Realistic Work off the work is an even patch in the coverage's colours.
//
// One small shader does it, on a noise tile made once here. Each place that is painted remembers how far it was from the
// middle of the implement and which way that went (the grid `ways`, coarser than the coverage's), so rows follow a curve.
// Coverage that came from the host as a whole (a page loaded again) brings that memory with it as strips (WorkTrail.cs);
// where there is none (a job of an older version), the rows run along the track.
const GroundLook = (() => {
  const SPAN = 64, SIDE = 512, REACH = 32;    // metres after which the noise repeats; the tile's pixels; m either side of the implement
  const MAX_WAYS = 2048;                      // the grid's largest side: 16 MB
  // ground and work: dark, light, rows [spacing m, relief]; work also: plants in the rows [colour, share, half width m],
  // specks [colour, share], swath [colour, share] in the middle, wheel tracks (share)
  const SOIL = [[104, 78, 54], [138, 106, 76]], CROP = [[62, 98, 40], [96, 136, 56]];
  const STUBBLE = [[134, 116, 76], [176, 154, 104]];
  const KINDS = {
    till: { ground: STUBBLE, gRow: [0.5, 0.10], work: [[58, 41, 29], [98, 72, 50]], row: [0.6, 0.34] },
    seed: { ground: SOIL, gRow: [0.6, 0.12], work: [[60, 43, 31], [88, 65, 46]], row: [0.5, 0.16], plant: [[96, 158, 58], 0.85, 0.10], track: 0.35 },
    plant: { ground: SOIL, gRow: [0.6, 0.12], work: [[60, 43, 31], [88, 65, 46]], row: [0.75, 0.2], plant: [[88, 152, 54], 0.9, 0.13], track: 0.3 },
    spray: { ground: CROP, gRow: [0.5, 0.16], work: [[14, 74, 66], [34, 122, 104]], row: [0.5, 0.16], speck: [[150, 206, 196], 0.55], track: 0.85 },
    spread: { ground: CROP, gRow: [0.5, 0.16], work: [[38, 78, 30], [62, 104, 42]], row: [0.5, 0.16], speck: [[238, 236, 222], 0.9], track: 0.85 },
    mow: { ground: [[50, 100, 34], [84, 142, 52]], gRow: [0.5, 0.04], work: [[132, 156, 78], [164, 184, 104]], row: [1.5, 0.12], swath: [[92, 128, 56], 0.8] },
    cut: { ground: [[186, 150, 70], [222, 188, 100]], gRow: [0.4, 0.08], work: [[118, 98, 62], [150, 128, 84]], row: [0.4, 0.2], swath: [[206, 184, 122], 0.85] },
    // furrow slices, dark and coarse; ridges with bare tops; a crop with the soil loosened between its rows; wet dark strips; straw and clods; chopped straw; hay in one swath
    plough: { ground: STUBBLE, gRow: [0.5, 0.10], work: [[46, 32, 23], [92, 66, 46]], row: [0.45, 0.6] },
    ridge: { ground: SOIL, gRow: [0.6, 0.12], work: [[56, 40, 29], [104, 78, 55]], row: [0.75, 0.62] },
    weed: { ground: CROP, gRow: [0.5, 0.16], work: [[84, 62, 43], [116, 88, 62]], row: [0.5, 0.2], plant: [[84, 146, 54], 1, 0.13], track: 0.4 },
    slurry: { ground: STUBBLE, gRow: [0.5, 0.10], work: [[44, 36, 24], [104, 84, 54]], row: [0.3, 0.45], track: 0.7 },
    manure: { ground: STUBBLE, gRow: [0.5, 0.10], work: [[82, 62, 38], [126, 100, 62]], row: [0.5, 0.08], speck: [[52, 34, 20], 0.95], track: 0.6 },
    mulch: { ground: STUBBLE, gRow: [0.5, 0.16], work: [[150, 128, 84], [190, 168, 116]], row: [0.5, 0.05], speck: [[216, 198, 146], 0.8] },
    rake: { ground: [[132, 156, 78], [164, 184, 104]], gRow: [1.5, 0.12], work: [[104, 140, 60], [136, 166, 82]], row: [0.4, 0.06], swath: [[96, 118, 56], 0.95] },
    bale: { ground: [[186, 150, 70], [222, 188, 100]], gRow: [0.4, 0.08], work: [[150, 124, 74], [184, 156, 98]], row: [0.4, 0.14], track: 0.4 } };
  const OF = { general: 'till', plough: 'plough', cultivator: 'till', subsoiler: 'till', disc: 'till', seedbed: 'till', powerharrow: 'till', tiller: 'till', striptill: 'till', roller: 'till', seeder: 'seed', planter: 'plant',
    potato: 'ridge', weeder: 'weed', hoe: 'weed', sprayer: 'spray', spreader: 'spread', slurry: 'slurry', manure: 'manure', mower: 'mow', mulcher: 'mulch', rake: 'rake', baler: 'bale', header: 'cut', corn: 'cut', lifter: 'till' };
  const GRASS = [[58, 84, 44], [80, 110, 58]];

  const COMMON = `
    uniform shader noise;
    uniform float2 off; uniform float3x3 eye; uniform float size; uniform float4 way; uniform float light;
    uniform float3 c1; uniform float3 c2; uniform float2 row; uniform float bare;
    const float TURN = 6.2831853;
    // rows as far as they can be seen: further off every other one, up to four times apart, then none
    float2 rows(float u, float space, float px) {
      float far = clamp(log2(max(px * 5.0 / space, 0.001)), 0.0, 2.0), step0 = floor(far), part = smoothstep(0.6, 1.0, far - step0);
      float s = space * exp2(step0), seen = 1.0 - smoothstep(0.28, 0.5, px / s);
      float a = cos(TURN * u / s), b = cos(TURN * u / (s * 2.0));
      return float2(mix(a, b, part) * seen, seen);
    }
    float3 soil(float3 a, float3 b, float3 n, float3 m) { return mix(a, b, clamp(n.r * 0.75 + (m.g - 0.5) * 0.8 + (m.r - 0.5) * 0.35 + 0.12, 0.0, 1.0)); }
    // (bare: a device that is slow or hot is spared the noise, most of the cost. The rows, the plants and the colours stay)
    float3 fine(float2 p) { if (bare > 0.5) return float3(0.5); return float3(noise.eval((p + off) * 64.0).rgb); }
    float3 broad(float2 p) { if (bare > 0.5) return float3(0.5); return float3(noise.eval((p + off) * 8.0).rgb); }
  `;
  const GROUND = COMMON + `
    half4 main(float2 at) {
      float3 h = eye * float3(at, 1.0);
      if (h.z <= 0.0) return half4(0.0);                                              // over the horizon
      float2 p = h.xy / h.z; float px = size / h.z;
      float3 n = fine(p), m = broad(p), col = soil(c1, c2, n, m);
      col *= 1.0 + row.y * rows(dot(p, way.xy) + way.z + (n.g + m.r - 1.0) * 0.14, row.x, px).x * (0.4 + 1.2 * n.r);
      return half4(half3(col * light), 1.0);
    }`;
  const WORK = COMMON + `
    uniform shader cov; uniform shader ways;
    uniform float4 grid; uniform float4 wgrid;
    uniform float4 plant; uniform float plantW; uniform float4 speck; uniform float4 swath; uniform float3 track; uniform float tint; uniform float rough; uniform float plain;
    half4 main(float2 at) {
      float3 h = eye * float3(at, 1.0);
      if (h.z <= 0.0) return half4(0.0);
      float2 p = h.xy / h.z;
      // the painted cells' steps are rounded off: the edge runs where half of what lies round a place is painted
      float2 q = float2(p.x - grid.x, grid.y - p.y) / grid.z;
      // (four looks round the place, for the rounding and for the edge's line; far off, where a pixel is wider than a cell, one does for the first)
      float px = size / h.z, wide = 2.2 * px / grid.z, near = max(wide, 0.76);
      float4 c = float4(cov.eval(q)), a = float4(cov.eval(q + float2(0.92, 0.4) * near)), b = float4(cov.eval(q + float2(-0.4, 0.92) * near)),
        d1 = float4(cov.eval(q + float2(-0.92, -0.4) * near)), d2 = float4(cov.eval(q + float2(0.4, -0.92) * near));
      float inner = min(min(a.a, b.a), min(d1.a, d2.a));
      if (wide < 1.5) c = c * 0.36 + 0.16 * (a + b + d1 + d2);
      float soft = clamp(px / grid.z * 0.7, 0.05, 0.45), mask = smoothstep(0.5 - soft, 0.5 + soft, c.a);
      if (mask <= 0.0) return half4(0.0);
      if (plain > 0.0) {                                                              // one even colour, a shade stronger along its edge
        float3 even = c.rgb / c.a;
        float rim = 1.0 - smoothstep(0.55, 0.98, c.a);
        return half4(half3(mix(even, even * 0.72, rim)), 1.0) * half(mask * mix(plain, 0.95, rim));
      }
      float u = dot(p, way.xy) + way.z, known = 0.0;
      if (wgrid.w > 0.5) {
        float2 cell = floor(float2(p.x - wgrid.x, wgrid.y - p.y) / wgrid.z) + 0.5;
        float4 d = floor(float4(ways.eval(cell)) * 255.0 + 0.5);
        if (d.a > 254.0) {
          float t = d.b / 255.0 * TURN;
          float2 middle = float2(wgrid.x + cell.x * wgrid.z, wgrid.y - cell.y * wgrid.z);
          u = (d.r * 256.0 + d.g) / 65535.0 * 64.0 - 32.0 + dot(p - middle, float2(cos(t), -sin(t)));
          known = 1.0;
        }
      }
      float3 n = fine(p), m = broad(p), col = soil(c1, c2, n, m);
      float2 r = rows(u + (n.g + m.r - 1.0) * rough, row.x, px);                      // no furrow is drawn with a ruler
      col *= (1.0 + row.y * r.x * (0.4 + 1.2 * n.r)) * (0.82 + 0.36 * n.r);
      float part = plantW / row.x;                                                    // plants stand on the ridge
      float stand = mix(part * 2.0, smoothstep(cos(TURN * min(part * 1.6, 0.5)), cos(TURN * part * 0.5), r.x), r.y);
      col = mix(col, plant.rgb * (0.7 + 0.6 * n.r), plant.a * stand * smoothstep(0.4, 0.8, n.r + m.r * 0.7));
      col = mix(col, speck.rgb, speck.a * smoothstep(0.55, 0.8, n.b) * (1.0 - smoothstep(0.08, 0.35, px)));
      float side = abs(u);
      col = mix(col, swath.rgb * (0.8 + 0.4 * n.r), known * swath.a * (1.0 - smoothstep(0.55, 0.95, side + n.g * 0.3)));
      float tyre = 1.0 - smoothstep(track.y, track.y + max(0.08, px), abs(side - track.x));
      col = mix(col, float3(0.20, 0.15, 0.11) * (0.8 + 0.4 * n.r), known * track.z * tyre);
      col *= light;
      if (tint > 0.0) col = mix(col, float3(c.rgb / max(c.a, 0.01)) * (0.7 + 0.3 * light), tint);
      // the edge of the work is lined in the coverage's colour: what is done has to be seen at a glance
      col = mix(col, float3(c.rgb / max(c.a, 0.01)) * (0.35 + 0.65 * light), 0.75 * (1.0 - smoothstep(0.2, 0.8, inner)));
      return half4(half3(col), 1.0) * half(mask);
    }`;

  // A strip's piece into the grid `ways`: for each cell how far its middle is from the implement's, and the way it went.
  const WAY = `
    uniform float2 from; uniform float2 right; uniform float left; uniform float cell; uniform float turn;
    half4 main(float2 at) {
      float v = floor(clamp((left + dot((at - from) * float2(cell, -cell), right) + 32.0) / 64.0, 0.0, 1.0) * 65535.0 + 0.5), high = floor(v / 256.0);
      return half4(half(high / 255.0), half((v - high * 256.0) / 255.0), half(turn), 1.0);
    }`;

  let effects = null, broken = false, faults = 0, restUntil = 0, noiseImg = null, noiseShader = null, paint = null, ways = null, stamps = [], waysPaint = null, strips = [], wayPaint = null;
  const tool = () => OF[implementKind()] || 'till';
  const on = () => !broken && performance.now() >= restUntil && !!CK && !!CK.RuntimeEffect && !!config && !!config.display && !!perspM;

  // A tile that goes on at its edges, from smooth noise of several sizes: red clods, green patches, blue scattered specks.
  function makeNoise() {
    let seed = 20261224;
    const random = () => { seed = (seed * 1664525 + 1013904223) >>> 0; return seed / 4294967296; };
    const layer = size => {
      const g = new Float32Array(size * size).map(random), out = new Float32Array(SIDE * SIDE), k = size / SIDE, smooth = t => t * t * (3 - 2 * t);
      for (let y = 0; y < SIDE; y++) {
        const fy = y * k, y0 = Math.floor(fy), ty = smooth(fy - y0), a = y0 * size, b = ((y0 + 1) % size) * size;
        for (let x = 0; x < SIDE; x++) {
          const fx = x * k, x0 = Math.floor(fx), tx = smooth(fx - x0), x1 = (x0 + 1) % size;
          out[y * SIDE + x] = (g[a + x0] * (1 - tx) + g[a + x1] * tx) * (1 - ty) + (g[b + x0] * (1 - tx) + g[b + x1] * tx) * ty;
        }
      }
      return out;
    };
    const l8 = layer(8), l32 = layer(32), l64 = layer(64), l128 = layer(128), l256 = layer(256), px = new Uint8Array(SIDE * SIDE * 4);
    for (let i = 0; i < SIDE * SIDE; i++) {
      px[i * 4] = 255 * Math.min(1, Math.max(0, (l64[i] * 0.3 + l128[i] * 0.4 + l256[i] * 0.3 - 0.5) * 1.7 + 0.5));
      px[i * 4 + 1] = 255 * Math.min(1, Math.max(0, (l8[i] * 0.45 + l32[i] * 0.35 + l64[i] * 0.2 - 0.5) * 1.6 + 0.5));
      px[i * 4 + 2] = 255 * l128[i] * (0.6 + 0.4 * l256[i]);
      px[i * 4 + 3] = 255;
    }
    return px;
  }
  function ready() {
    if (effects) return true;
    try {
      const say = e => console.error('Ground look: ' + e);
      const ground = CK.RuntimeEffect.Make(GROUND, say), work = CK.RuntimeEffect.Make(WORK, say), way = CK.RuntimeEffect.Make(WAY, say);
      if (!ground || !work || !way) { broken = true; return false; }
      const info = { width: SIDE, height: SIDE, colorType: CK.ColorType.RGBA_8888, alphaType: CK.AlphaType.Opaque, colorSpace: CK.ColorSpace.SRGB };
      noiseImg = CK.MakeImage(info, makeNoise(), SIDE * 4);
      const mips = noiseImg.makeCopyWithDefaultMipmaps();
      noiseImg.delete(); noiseImg = mips;
      noiseShader = noiseImg.makeShaderOptions(CK.TileMode.Repeat, CK.TileMode.Repeat, CK.FilterMode.Linear, CK.MipmapMode.Linear);
      paint = new CK.Paint(); paint.setAntiAlias(false);
      effects = { ground, work, way };
    } catch (e) { broken = true; console.error('Ground look', e); return false; }
    return true;
  }

  const rgb = c => [c[0] / 255, c[1] / 255, c[2] / 255];
  const rest = (v, by) => v - Math.floor(v / by) * by;
  // which way the rows of what has no memory run: along the track in use, else along the field's longest side
  let wayOf = null, wayFor = null;
  function along() {
    if (wayFor === scene && wayOf) return wayOf;
    wayFor = scene;
    const line = scene && (scene.guidanceLine || (scene.tracks && scene.tracks[0] && scene.tracks[0].points));
    let a = null, b = null;
    if (line && line.length > 1) { const i = line.length >> 1; a = line.length > 2 ? line[i - 1] : line[0]; b = line.length > 2 ? line[i] : line[1]; }
    else if (scene && scene.boundaries && scene.boundaries[0]) {
      const ring = drawnPts(scene.boundaries[0]); let best = 0;
      for (let i = 0; i < ring.length; i++) { const p = ring[i], q = ring[(i + 1) % ring.length], d = Math.hypot(q.e - p.e, q.n - p.n); if (d > best) { best = d; a = p; b = q; } }
    }
    const h = a && b ? Math.atan2(b.e - a.e, b.n - a.n) : 0;
    return wayOf = { x: Math.cos(h), y: -Math.sin(h), e: a ? a.e : 0, n: a ? a.n : 0 };
  }
  function common(look, colours, row) {
    const w = along(), moves = config.display.fieldTextureMoveable !== false, E = moves ? camE : 0, N = moves ? camN : 0;
    return [rest(E, SPAN), rest(N, SPAN), ...eye(), (pitch > 0.1 ? 1.4 : 1) / (perspM[15] * pxPerM * dpr),
      w.x, w.y, rest((camE - w.e) * w.x + (camN - w.n) * w.y, row[0] * 4), 0, mapIsDay ? 1 : 0.48,
      ...rgb(colours[0]), ...rgb(colours[1]), ...row, MapLoad.bare() ? 1 : 0];
  }
  // From the screen to the ground (z = 0): the projection's inverse, column by column. Everything is painted in screen
  // pixels and each finds its place on the ground itself, so nothing that lies behind the camera is ever projected.
  function eye() {
    const m = perspM, a = m[0], b = m[1], c = m[3], d = m[4], e = m[5], f = m[7], g = m[12], h = m[13], i = m[15];
    const A = e * i - f * h, B = f * g - d * i, C = d * h - e * g, det = a * A + b * B + c * C;
    return [A, B, C, c * h - b * i, a * i - c * g, b * g - a * h, b * f - c * e, c * d - a * f, a * e - b * d].map(v => v / det);
  }
  function fill(canvas, shader, path) {
    paint.setShader(shader);
    try { if (path) canvas.drawPath(path, paint); else canvas.drawRect(CK.LTRBRect(0, 0, vw, vh), paint); }
    finally { paint.setShader(null); shader.delete(); if (path) path.delete(); }
  }
  // Rings on the ground as one outline on the screen, cut where they pass behind the camera.
  // With `round`, what lies outside them on the screen instead (filled even-odd).
  function outline(rings, round) {
    const m = perspM, NEAR = 1, cmds = [];
    const w = p => m[12] * p[0] + m[13] * p[1] + m[15];
    for (const ring of rings) {
      let first = true, a = ring[ring.length - 1], wa = w(a);
      const put = (x, y, k) => { cmds.push(first ? CK.MOVE_VERB : CK.LINE_VERB, (m[0] * x + m[1] * y + m[3]) / k, (m[4] * x + m[5] * y + m[7]) / k); first = false; };
      for (const b of ring) {
        const wb = w(b);
        if ((wa < NEAR) !== (wb < NEAR)) { const t = (NEAR - wa) / (wb - wa); put(a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, NEAR); }
        if (wb >= NEAR) put(b[0], b[1], wb);
        a = b; wa = wb;
      }
      if (!first) cmds.push(CK.CLOSE_VERB);
    }
    if (!cmds.length) return null;
    if (round) cmds.push(CK.MOVE_VERB, 0, 0, CK.LINE_VERB, vw, 0, CK.LINE_VERB, vw, vh, CK.LINE_VERB, 0, vh, CK.CLOSE_VERB);
    return CK.Path.MakeFromCmds(cmds);
  }

  // ---- the ground: the field inside its boundary, grass round it ----
  function ground(canvas) {
    if (!on() || !ready()) return false;
    const look = KINDS[tool()], rings = ((scene && scene.boundaries) || []).filter(r => r.length > 2);
    const paintWith = (colours, row, path) => fill(canvas, effects.ground.makeShaderWithChildren(common(look, colours, row), [noiseShader]), path);
    if (!rings.length) { paintWith(look.ground, look.gRow, null); return true; }
    // Grass only where the field is not: what is painted over costs as much as what is seen.
    const near = rings.map(r => drawnPts(r).map(p => [p.e - camE, p.n - camN])), round = outline(near, true);
    if (round) round.setFillType(CK.FillType.EvenOdd);
    paintWith(GRASS, [1, 0], round);
    if (!round) return true;
    const field = outline(near);
    field.setFillType(CK.FillType.EvenOdd);   // what lies inside the field and is not of it (a pond, a wood) stays grass
    paint.setAntiAlias(true);
    try { paintWith(look.ground, look.gRow, field); } finally { paint.setAntiAlias(false); }
    return true;
  }

  // ---- the memory of the way the implement went ----
  function reset() { if (ways) { ways.surface.delete(); if (ways.shader) { ways.shader.delete(); ways.image.delete(); } } ways = null; stamps = []; strips = []; }
  function waysFor(c) {
    const E1 = c.originE + c.width * c.cellSize, N1 = c.originN + c.height * c.cellSize;
    if (ways && c.originE >= ways.e0 - 1e-6 && c.originN >= ways.n0 - 1e-6 && E1 <= ways.e0 + ways.w * ways.cell + 1e-6 && N1 <= ways.n0 + ways.h * ways.cell + 1e-6) return ways;
    if (!grCtx) return null;
    let cell = ways ? ways.cell : 0.5;
    while (Math.max(E1 - c.originE, N1 - c.originN) / cell > MAX_WAYS - 2) cell *= 2;
    const e0 = Math.floor(c.originE / cell) * cell, n0 = Math.floor(c.originN / cell) * cell;
    const w = Math.ceil((E1 - e0) / cell), h = Math.ceil((N1 - n0) / cell);
    let surface = null;
    try { surface = CK.MakeRenderTarget(grCtx, w, h); } catch (e) { surface = null; }
    if (!surface) return null;
    surface.getCanvas().clear(CK.TRANSPARENT);
    if (ways && ways.cell === cell) {
      const image = ways.surface.makeImageSnapshot();
      surface.getCanvas().drawImageOptions(image, Math.round((ways.e0 - e0) / cell), Math.round((n0 + h * cell - ways.n0 - ways.h * cell) / cell), CK.FilterMode.Nearest, CK.MipmapMode.None, null);
      image.delete();
    }
    const kept = [stamps, strips]; reset(); [stamps, strips] = kept;
    return ways = { surface, e0, n0, w, h, cell, dirty: true, image: null, shader: null };
  }
  /** Cells the implement just painted: [x, y, colour] triples of the coverage grid. */
  function painted(cells, t) {
    if (!t || !t.ready || !cov || cells.length > 60000) return;
    stamps.push({ cells, e: t.e, n: t.n, h: t.heading, e0: cov.originE, n0: cov.originN, cs: cov.cellSize });
    if (stamps.length > 4000) stamps.shift();
  }
  /** The way the implement went before this page was there (WorkTrail.cs), oldest first. */
  function trail(list) { strips = list.map(s => ({ ...s, at: 0 })); }
  const TRAIL_MS = 5;       // of a frame at most: a big field's strips come over some frames
  function follow(g) {
    if (!strips.length) return;
    letGo(g);
    const sk = g.surface.getCanvas(), until = performance.now() + TRAIL_MS, grow = 0.75 * g.cell, X = e => (e - g.e0) / g.cell, Y = n => g.h - (n - g.n0) / g.cell;
    if (!wayPaint) { wayPaint = new CK.Paint(); wayPaint.setAntiAlias(false); wayPaint.setBlendMode(CK.BlendMode.Src); }
    let done = 0;
    for (const s of strips) {
      const p = s.pairs;
      for (; s.at + 7 < p.length; s.at += 4) {
        if (performance.now() > until) { strips.splice(0, done); g.surface.flush(); g.dirty = true; return; }
        const i = s.at, [a, b, c, d, e, f, u, v] = p.subarray(i, i + 8), w = Math.hypot(c - a + u - e, d - b + v - f);
        if (w < 0.01) continue;
        const x = (c - a + u - e) / w, y = (d - b + v - f) / w, go = [-y * grow, x * grow], out = [x * grow, y * grow];   // (a little over its edges: the cells there too)
        const path = CK.Path.MakeFromCmds([CK.MOVE_VERB, X(a - out[0] - go[0]), Y(b - out[1] - go[1]), CK.LINE_VERB, X(c + out[0] - go[0]), Y(d + out[1] - go[1]),
          CK.LINE_VERB, X(u + out[0] + go[0]), Y(v + out[1] + go[1]), CK.LINE_VERB, X(e - out[0] + go[0]), Y(f - out[1] + go[1]), CK.CLOSE_VERB]);
        const turn = Math.round(rest(Math.atan2(-y, x), 2 * Math.PI) / (2 * Math.PI) * 255) / 255;
        const shader = effects.way.makeShader([X((a + e) / 2), Y((b + f) / 2), x, y, s.left, g.cell, turn]);
        wayPaint.setShader(shader); sk.drawPath(path, wayPaint); wayPaint.setShader(null);
        shader.delete(); path.delete();
      }
      done++;
    }
    strips = [];
    g.surface.flush();
    g.dirty = true;
  }
  // A picture of the grid that is still held when the grid is drawn on makes the GPU copy the whole of it first.
  function letGo(g) { if (g.shader) { g.shader.delete(); g.image.delete(); g.shader = g.image = null; } }
  function remember(g) {
    follow(g);
    if (strips.length) return;      // what is painted now lies over what was there before
    if (!stamps.length) return;
    letGo(g);
    const sk = g.surface.getCanvas();
    if (!waysPaint) { waysPaint = new CK.Paint(); waysPaint.setAntiAlias(false); waysPaint.setBlendMode(CK.BlendMode.Src); }
    for (const b of stamps) {
      const x = Math.cos(b.h), y = -Math.sin(b.h), turn = Math.round(rest(b.h, 2 * Math.PI) / (2 * Math.PI) * 255), done = new Set();
      for (let i = 0; i + 2 < b.cells.length; i += 3) {
        const cx = Math.floor((b.e0 + (b.cells[i] + 0.5) * b.cs - g.e0) / g.cell), cy = Math.floor((b.n0 + (b.cells[i + 1] + 0.5) * b.cs - g.n0) / g.cell), key = cy * g.w + cx;
        if (done.has(key)) continue;
        done.add(key);
        const de = g.e0 + (cx + 0.5) * g.cell - b.e, dn = g.n0 + (cy + 0.5) * g.cell - b.n, u = de * x + dn * y;
        if (Math.abs(u) >= REACH || Math.abs(dn * x - de * y) > 12) continue;   // not behind this implement: a whole field sent at once
        const v = Math.round((u + REACH) / (2 * REACH) * 65535);
        waysPaint.setColor(CK.Color(v >> 8, v & 255, turn, 1));
        sk.drawRect(CK.XYWHRect(cx, g.h - 1 - cy, 1, 1), waysPaint);
      }
    }
    stamps = [];
    g.surface.flush();
    g.dirty = true;
  }

  // ---- the work ----
  function coverage(canvas) {
    if (!on() || !cov || !cov.skImg || !ready()) return false;
    const g = waysFor(cov);
    if (g) {
      remember(g);
      if (g.dirty || !g.shader) {
        letGo(g);
        g.image = g.surface.makeImageSnapshot();
        g.shader = g.image.makeShaderOptions(CK.TileMode.Decal, CK.TileMode.Decal, CK.FilterMode.Nearest, CK.MipmapMode.None);
        g.dirty = false;
      }
    }
    if (cov.lookOf !== cov.skImg) {     // (a new picture of the coverage)
      if (cov.lookShader) cov.lookShader.delete();
      cov.lookShader = cov.skImg.makeShaderOptions(CK.TileMode.Decal, CK.TileMode.Decal, CK.FilterMode.Linear, CK.MipmapMode.None);
      cov.lookOf = cov.skImg;
    }
    const look = KINDS[tool()], v = config.vehicle, t = config.tool, none = [[0, 0, 0], 0, 0.1];
    const plant = look.plant || none, speck = look.speck || none, swath = look.swath || none;
    const x0 = cov.originE - camE, y1 = cov.originN + cov.height * cov.cellSize - camN;
    const x1 = x0 + cov.width * cov.cellSize, y0 = y1 - cov.height * cov.cellSize, area = outline([[[x0, y0], [x1, y0], [x1, y1], [x0, y1]]]);
    if (!area) return true;
    const uniforms = [...common(look, look.work, look.row), x0, y1, cov.cellSize, 0,
      ...(g ? [g.e0 - camE, g.n0 + g.h * g.cell - camN, g.cell, 1] : [0, 0, 1, 0]),
      ...rgb(plant[0]), plant[1], plant[2], ...rgb(speck[0]), speck[1], ...rgb(swath[0]), swath[1],
      ((v && v.trackWidth) || 1.8) / 2, 0.22, look.track || 0, t && t.isMultiColoredSections ? 0.45 : 0, look.plant ? 0.05 : 0.2, config.display.realisticWork ? 0 : mapIsDay ? 0.8 : 0.62];
    fill(canvas, effects.work.makeShaderWithChildren(uniforms, [noiseShader, cov.lookShader, g ? g.shader : noiseShader]), area);
    return true;
  }
  // One fault of the graphics is no reason to go without the pattern for the rest of the day: made anew after a moment, and given up
  // only when it keeps failing.
  function fault(e) {
    console.error('Ground look', e);
    restUntil = performance.now() + 2000;
    if (++faults >= 5) broken = true;
    if (cov) cov.lookShader = cov.lookOf = null;
    ways = null;
  }
  const safe = f => (...a) => { if (broken || performance.now() < restUntil) return false; try { return f(...a); } catch (e) { fault(e); return false; } };
  // The coverage is about to be drawn on (js/map-layers.js): its picture is let go here too.
  function release(c) { if (c.lookShader) c.lookShader.delete(); c.lookShader = c.lookOf = null; }
  return { eye, release: safe(release), ground: safe(ground), coverage: safe(coverage), painted: safe(painted), trail: safe(trail), reset: safe(reset), on: () => on() && !!effects, KINDS, OF };
})();
