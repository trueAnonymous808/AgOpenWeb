// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Draw AB (AgOpenGPS FormABDraw): the whole field on its own map, a tap for A and one for B on
// the boundary, and an AB line or a curve along the edge from them. The lines are worked on as
// a copy: OK sends them all in one (track.edit), Cancel leaves the field as it was.
// "Field edge": the land's edge that the U-turns keep to at each end of the field. A tap at the edge puts a line there; it
// is dragged with a finger, slanted by its ends, or moved with - and + (turn.limits). How far inside or over it the turns go
// is the general distance from the boundary, or the line's own (`own`), set beside the U-turn indicator (js/overlays.js).

const pointInRing = (r, e, n) => {
  let inside = false;
  for (let i = 0, j = r.length - 1; i < r.length; j = i++)
    if ((r[i].n > n) !== (r[j].n > n) && e < (r[j].e - r[i].e) * (n - r[i].n) / (r[j].n - r[i].n) + r[i].e) inside = !inside;
  return inside;
};
// The line through two points, to the edge of the field either way from its middle. `land`: the field beyond it, where
// the tractor turns: the smaller part, or the one on the side of `keep`; `out`: square to the line, towards that part.
function turnLimitAcross(r, p, q, keep) {
  const l = Math.hypot(q.e - p.e, q.n - p.n); if (!(l > 0.5)) return null;
  const m = { e: (p.e + q.e) / 2, n: (p.n + q.n) / 2 }, u = { e: (q.e - p.e) / l, n: (q.n - p.n) / l };
  if (!pointInRing(r, m.e, m.n)) return null;
  let a = null, b = null;
  r.forEach((s, i) => {
    const t = r[(i + 1) % r.length], ds = (s.e - m.e) * u.n - (s.n - m.n) * u.e, dt = (t.e - m.e) * u.n - (t.n - m.n) * u.e;
    if ((ds > 0) === (dt > 0)) return;
    const k = ds / (ds - dt), at = { e: s.e + (t.e - s.e) * k, n: s.n + (t.n - s.n) * k, side: i };
    at.d = (at.e - m.e) * u.e + (at.n - m.n) * u.n;
    if (at.d < 0 && (!a || at.d > a.d)) a = at;
    if (at.d >= 0 && (!b || at.d < b.d)) b = at;
  });
  if (!a || !b) return null;
  const part = (from, to) => { const out = [from]; for (let i = from.side; i !== to.side; i = (i + 1) % r.length) out.push(r[(i + 1) % r.length]); out.push(to); return out; };
  const area = x => { let s = 0; x.forEach((c, i) => { const d = x[(i + 1) % x.length]; s += c.e * d.n - d.e * c.n; }); return s / 2; };
  const one = part(a, b), two = part(b, a), A1 = area(one), A2 = area(two);
  // which side of the line each part is on: counter-clockwise from a to b it lies to the right of the way b..a, and the other way about
  const outOf = (x, ar) => { const fwd = x === one ? 1 : -1, s = (ar > 0 ? 1 : -1) * fwd; return { e: u.n * s, n: -u.e * s }; };
  const o1 = outOf(one, A1), pick = keep ? (o1.e * keep.e + o1.n * keep.n > 0) : Math.abs(A1) <= Math.abs(A2);
  const land = pick ? one : two;
  if (Math.abs(pick ? A1 : A2) < 1 || Math.abs(pick ? A1 : A2) > Math.abs(pick ? A2 : A1) + 1) return null;   // the turning side is the smaller one
  return { a: { e: a.e, n: a.n }, b: { e: b.e, n: b.n }, out: pick ? o1 : outOf(two, A2), land };
}
// How far the line's middle is from the edge on the turning side.
function turnLimitFromEdge(r, s) {
  const m = { e: (s.a.e + s.b.e) / 2, n: (s.a.n + s.b.n) / 2 };
  let best = Infinity;
  r.forEach((p, i) => {
    const q = r[(i + 1) % r.length], de = q.e - p.e, dn = q.n - p.n, den = s.out.e * dn - s.out.n * de;
    if (Math.abs(den) < 1e-9) return;
    const d = ((p.e - m.e) * dn - (p.n - m.n) * de) / den, t = ((p.e - m.e) * s.out.n - (p.n - m.n) * s.out.e) / den;
    if (d >= -0.01 && t >= 0 && t <= 1) best = Math.min(best, Math.max(0, d));
  });
  return isFinite(best) ? best : 0;
}
// The line kept as it lies and moved out by so many metres; nothing where it would leave the field.
function turnLimitMoved(r, s, by) {
  const at = p => ({ e: p.e + s.out.e * by, n: p.n + s.out.n * by });
  return turnLimitAcross(r, at(s.a), at(s.b), s.out);
}
// The lines as the host takes them: two points, and the line's own distance where it has one.
const turnLimitsJson = lines => JSON.stringify(lines.map(l => [l.a.e, l.a.n, l.b.e, l.b.n].map(v => +v.toFixed(3)).concat(l.own ?? [])));
// Of the lines, the one a tractor at p driving h (radians) comes to first; -1 when none is ahead of it (within 15 degrees of its way: none of its pass's).
function turnLimitAhead(lines, p, h) {
  let best = -1, near = Infinity;
  const we = Math.sin(h), wn = Math.cos(h);
  lines.forEach((s, i) => {
    const crossing = s.out.e * we + s.out.n * wn, de = s.b.e - s.a.e, dn = s.b.n - s.a.n, l2 = de * de + dn * dn;
    if (crossing < 0.26 || !(l2 > 0)) return;
    const d = ((s.a.e - p.e) * s.out.e + (s.a.n - p.n) * s.out.n) / crossing;
    const along = ((p.e + we * d - s.a.e) * de + (p.n + wn * d - s.a.n) * dn) / l2;
    if (d > 0 && d < near && along >= 0 && along <= 1) { near = d; best = i; }
  });
  return best;
}

const AbDraw = (() => {
  const $ = id => document.getElementById(id);
  const win = $('abdraw'), cv = $('abd-map'), box = $('abd-mapbox'), nameEl = $('abd-name');
  const LONGER_M = 49;                     // what the host adds for a press (LongerStepMeters)
  const ZOOM = 6;                          // the magnifier's step
  let lines = [], deleted = [], sel = -1;  // the copy; sel = the chosen line
  let ring = 0, pts = [], arcs = null, way = 0;  // the boundary picked on, A and B, the two ways round
  let zoomOn = false, zoomAt = null, work = null, showWork = false;
  let raf = 0, timer = 0, dirty = false;
  let turning = false, starts = [], start = -1, grab = null, startsDirty = false;  // the turn lines, the chosen one, what a finger holds
  const TURN_STEP_M = 0.5;

  const isOpen = () => win.classList.contains('open');
  const rings = () => (scene && scene.boundaries) || [];
  const closed = p => p.length > 3 && Math.hypot(p[0].e - p[p.length - 1].e, p[0].n - p[p.length - 1].n) < 0.01;
  const degrees = (a, b) => ((Math.atan2(b.e - a.e, b.n - a.n) * 180 / Math.PI + 360) % 360).toFixed(1) + '°';

  function open() {
    if (!(rings()[0] && rings()[0].length >= 3)) { showToast(tr('Load a field with a boundary first')); return; }
    if (!iHoldControl) { showToast(tr('View only: another screen has control')); return; }
    if (abFlow) abCancel();
    lnCloseAll(); closeDialog();
    lines = []; deleted = []; dirty = false;
    (scene.trackList || []).forEach((t, i) => {
      if (t.type === 'Contour' || t.type === 'Path') return;   // no lines to steer by
      const p = (scene.trackLines || [])[i] || [];
      lines.push({ was: t.name, at: t.index, name: t.name, vis: t.visible, active: t.active, pts: p, curve: t.type !== 'Line', ring: closed(p), a: 0, b: 0 });
    });
    sel = lines.findIndex(l => l.active); if (sel < 0 && lines.length) sel = 0;
    zoomOn = false; showWork = false; work = null;
    turning = false; grab = null; startsDirty = false;
    starts = (scene.turnLimits || []).map(l => { const s = turnLimitAcross(rings()[0], l[0], l[1]); if (s) s.own = l.own; return s; }).filter(Boolean);
    start = starts.length ? 0 : -1;
    win.classList.add('open');
    clearPick(); show();
    clearInterval(timer); timer = setInterval(draw, 500);   // the tractor moves on
  }
  function close() { win.classList.remove('open'); clearInterval(timer); hideKeyboard(); }

  // ---- the buttons ----
  function show() {
    const l = lines[sel], two = pts.length === 2;
    $('abd-ab').disabled = $('abd-curve').disabled = !two;
    $('abd-ways').hidden = !two;
    $('abd-clear').disabled = !pts.length && !zoomAt;
    $('abd-longa').disabled = $('abd-longb').disabled = !(l && l.curve && !l.ring);
    $('abd-ring').disabled = lines.some(x => x.ring);
    $('abd-prev').disabled = $('abd-next').disabled = lines.length < 2;
    $('abd-del').disabled = $('abd-vis').disabled = $('abd-time').disabled = nameEl.disabled = !l;
    $('abd-vis').classList.toggle('on', !!l && l.vis);
    $('abd-vis').querySelector('span').textContent = l && !l.vis ? tr('Hidden') : tr('Shown');
    $('abd-zoom').classList.toggle('on', zoomOn);
    $('abd-work').classList.toggle('on', showWork);
    $('abd-count').textContent = l ? (sel + 1) + ' / ' + lines.length : '–';
    if (document.activeElement !== nameEl) nameEl.value = l ? l.name : '';
    $('abd-way-ab').classList.toggle('on', way === 0); $('abd-way-ba').classList.toggle('on', way === 1);
    $('abd-turn').classList.toggle('on', turning);
    $('abd-turnbar').hidden = !turning || !starts[start];
    if (turning) {
      for (const id of ['abd-longa', 'abd-longb', 'abd-clear', 'abd-vis', 'abd-ring', 'abd-del', 'abd-curve', 'abd-ab', 'abd-prev', 'abd-next', 'abd-time']) $(id).disabled = true;
      nameEl.disabled = true; $('abd-ways').hidden = true;
      if (starts[start]) $('abd-turnm').textContent = lenText(fromEdge(starts[start]));
      $('abd-hint').textContent = zoomOn && !zoomAt ? tr('Tap where to zoom in')
        : starts.length > 1 ? '' : starts.length ? tr('Drag the line, or tap the other end') : tr('Tap the end of the field where the tractor turns');
      draw(); return;
    }
    $('abd-hint').textContent = zoomOn && !zoomAt && !two ? tr('Tap where to zoom in')
      : !pts.length ? tr('Tap point A on the boundary') : !two ? tr('Tap point B on the boundary') : tr('AB line or curve?');
    draw();
  }
  function clearPick() { pts = []; arcs = null; ring = 0; zoomAt = null; }
  function unique(name, self) {
    const taken = n => lines.some(l => l !== self && l.name === n);
    if (!taken(name)) return name;
    for (let i = 2; ; i++) if (!taken(name + ' (' + i + ')')) return name + ' (' + i + ')';
  }
  function add(l) {
    l.name = unique(l.name, l); l.vis = true; l.a = l.b = 0;
    lines.push(l); sel = lines.length - 1; dirty = true;
    clearPick(); show();
  }
  function makeAb() {
    if (pts.length < 2) return;
    const [a, b] = pts;
    add({ name: 'AB ' + degrees(a, b), kind: 'ab', ringNo: ring, p: [a.e, a.n, b.e, b.n], pts: [a, b] });
  }
  function makeCurve() {
    if (pts.length < 2 || !arcs) return;
    const arc = arcs[way], a = arc[0], b = arc[arc.length - 1], via = along(arc, polyLen(arc) / 2);
    add({ name: 'Cu ' + degrees(a, b), kind: 'curve', ringNo: ring, curve: true, p: [a.e, a.n, b.e, b.n, via.e, via.n], pts: arc });
  }
  function makeRings() {
    rings().forEach((r, i) => add({ name: i ? 'Inner Boundary Curve ' + i : 'Boundary Curve', kind: 'ring', ringNo: i, curve: true, ring: true, p: [], pts: [...r, r[0]] }));
    sel = Math.max(0, lines.findIndex(l => l.ring)); show();
  }
  function along(line, dist) {
    for (let i = 1; i < line.length; i++) {
      const a = line[i - 1], b = line[i], d = Math.hypot(b.e - a.e, b.n - a.n);
      if (d > 0 && dist <= d) return { e: a.e + (b.e - a.e) * dist / d, n: a.n + (b.n - a.n) * dist / d };
      dist -= d;
    }
    return line[line.length - 1];
  }
  function step(by) { if (lines.length) { takeName(); sel = (sel + by + lines.length) % lines.length; show(); } }
  function remove() {
    const l = lines[sel]; if (!l) return;
    if (l.was) deleted.push(l);
    lines.splice(sel, 1); sel = Math.min(sel, lines.length - 1); dirty = true; show();
  }
  function takeName() {
    const l = lines[sel], v = nameEl.value.trim();
    if (l && !nameEl.disabled && v && v !== l.name) { l.name = unique(v, l); dirty = true; }
  }
  function longer(end) {
    const l = lines[sel]; if (!l || !l.curve || l.ring || l[end] >= 50) return;
    const p = l.pts.slice(), at = end === 'a' ? [p[0], p[1]] : [p[p.length - 1], p[p.length - 2]];
    const d = Math.hypot(at[0].e - at[1].e, at[0].n - at[1].n); if (!d) return;
    const q = { e: at[0].e + (at[0].e - at[1].e) / d * LONGER_M, n: at[0].n + (at[0].n - at[1].n) / d * LONGER_M };
    end === 'a' ? p.unshift(q) : p.push(q);
    l.pts = p; l[end]++; dirty = true; show();
  }
  function ok() {
    takeName();
    if (!iHoldControl) { showToast(tr('View only: another screen has control')); return; }
    if (dirty || (lines[sel] && !lines[sel].active))
      transport.send('track.edit|' + JSON.stringify({ lines: lines.map((l, i) => {
        const o = { name: l.name, vis: l.vis, active: i === sel, a: l.a, b: l.b };
        if (l.was) { o.was = l.was; o.at = l.at; } else { o.kind = l.kind; o.ring = l.ringNo; o.p = l.p.map(v => +v.toFixed(3)); }
        return o;
      }).concat(deleted.map(l => ({ was: l.was, at: l.at, del: true }))) }));
    if (startsDirty)
      transport.send('turn.limits|' + turnLimitsJson(starts));
    close();
  }

  // ---- the edges the turns keep to ----
  const lenText = m => toDisplayUnit(m, 'm').toFixed(1) + ' ' + unitLabel('m');
  // The line kept as it lies and its middle carried to a spot; nothing where it would leave the field.
  function carry(s, e, n) {
    const m = { e: (s.a.e + s.b.e) / 2, n: (s.a.n + s.b.n) / 2 }, by = (e - m.e) * s.out.e + (n - m.n) * s.out.n;
    return shift(s, by);
  }
  const fromEdge = s => turnLimitFromEdge(rings()[0], s), shift = (s, by) => turnLimitMoved(rings()[0], s, by);
  function setStart(i, s) { if (s) { s.own = starts[i].own; starts[i] = s; startsDirty = true; } show(); }
  // A tap at an end: a line along that edge, a little in from it, to be carried to where the land ends.
  const EDGE_IN_M = 5;
  function startAt(e, n) {
    const r = rings()[0], count = r.length;
    let side = 0, near = Infinity;
    const way = i => { const p = r[(i + count) % count], q = r[(i + 1 + count) % count]; return { p, q, de: q.e - p.e, dn: q.n - p.n, l: Math.hypot(q.e - p.e, q.n - p.n) }; };
    for (let i = 0; i < count; i++) {
      const w = way(i); if (!w.l) continue;
      const t = Math.max(0, Math.min(1, ((e - w.p.e) * w.de + (n - w.p.n) * w.dn) / (w.l * w.l)));
      const d = Math.hypot(w.p.e + t * w.de - e, w.p.n + t * w.dn - n);
      if (d < near) { near = d; side = i; }
    }
    // the edge on both sides of the tap, as far as it goes on much the same way
    const mid = way(side), same = w => !w.l || (w.de * mid.de + w.dn * mid.dn) / (w.l * mid.l) > 0.87;
    let from = mid.p, to = mid.q;
    for (let i = 1; i < count && same(way(side - i)); i++) from = way(side - i).p;
    for (let i = 1; i < count && same(way(side + i)); i++) to = way(side + i).q;
    const l = Math.hypot(to.e - from.e, to.n - from.n); if (l < 1) return;
    let out = { e: (to.n - from.n) / l, n: -(to.e - from.e) / l };
    const c = { e: (from.e + to.e) / 2, n: (from.n + to.n) / 2 };
    if (pointInRing(r, c.e + out.e * 0.5, c.n + out.n * 0.5) && !pointInRing(r, c.e - out.e * 0.5, c.n - out.n * 0.5)) out = { e: -out.e, n: -out.n };
    let made = null;
    for (let by = EDGE_IN_M; by >= 1 && !made; by /= 2) {
      const at = p => ({ e: p.e - out.e * by, n: p.n - out.n * by });
      made = turnLimitAcross(r, at(from), at(to), out);
    }
    if (!made) { showToast(tr('No room for a turn line there')); return; }
    starts.push(made); startsDirty = true; start = starts.length - 1; show();
  }
  function pressTurn(ev, x, y, v) {
    const px = p => Math.hypot(v.x(p.e) - x, v.y(p.n) - y), FINGER = 26;
    let hit = null;
    starts.forEach((s, i) => {                       // an end of the chosen line first, then any line
      if (i === start) for (const end of ['a', 'b']) if (px(s[end]) < FINGER && (!hit || !hit.end || px(s[end]) < hit.d)) hit = { i, end, d: px(s[end]) };
      if (hit && hit.end) return;
      const ax = v.x(s.a.e), ay = v.y(s.a.n), dx = v.x(s.b.e) - ax, dy = v.y(s.b.n) - ay, l2 = dx * dx + dy * dy || 1;
      const t = Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / l2)), d = Math.hypot(ax + t * dx - x, ay + t * dy - y);
      if (d < FINGER && (!hit || d < hit.d)) hit = { i, d };
    });
    if (!hit) { startAt(v.e(x), v.n(y)); return; }
    start = hit.i;
    const s = starts[start], m = { e: (s.a.e + s.b.e) / 2, n: (s.a.n + s.b.n) / 2 };
    grab = { id: ev.pointerId, end: hit.end, x, y, moved: false, offE: m.e - v.e(x), offN: m.n - v.n(y) };
    try { cv.setPointerCapture(ev.pointerId); } catch { /* a press made by a script */ }
    show();
  }
  cv.addEventListener('pointermove', ev => {
    if (!grab || ev.pointerId !== grab.id) return;
    const r = cv.getBoundingClientRect(), f = cv.clientWidth / r.width, v = view(), x = (ev.clientX - r.left) * f, y = (ev.clientY - r.top) * f;
    if (!grab.moved && Math.hypot(x - grab.x, y - grab.y) < 6) return;   // a tap only picks the line
    grab.moved = true;
    const s = starts[start];
    if (!grab.end) { setStart(start, carry(s, v.e(x) + grab.offE, v.n(y) + grab.offN)); return; }
    const to = nearest(v.e(x), v.n(y), v.k, 0), other = grab.end === 'a' ? s.b : s.a;
    if (Math.hypot(to.p.e - other.e, to.p.n - other.n) < 5) return;
    setStart(start, turnLimitAcross(rings()[0], grab.end === 'a' ? to.p : s.a, grab.end === 'a' ? s.b : to.p, s.out));
  });
  for (const t of ['pointerup', 'pointercancel']) cv.addEventListener(t, ev => { if (grab && ev.pointerId === grab.id) grab = null; });
  function paintTurns(g, v, day) {
    starts.forEach((s, i) => {
      const on = turning && i === start;
      g.globalAlpha = turning ? 1 : 0.55;
      g.beginPath(); s.land.forEach((q, k) => g[k ? 'lineTo' : 'moveTo'](v.x(q.e), v.y(q.n))); g.closePath();
      g.fillStyle = on ? 'rgba(240,150,40,.38)' : 'rgba(240,150,40,.2)'; g.fill();
      g.beginPath(); g.moveTo(v.x(s.a.e), v.y(s.a.n)); g.lineTo(v.x(s.b.e), v.y(s.b.n));
      g.setLineDash(on ? [] : [10, 7]); g.lineWidth = on ? 6 : 3; g.strokeStyle = day ? '#c96a00' : '#ffab3d'; g.stroke(); g.setLineDash([]);
      if (on) for (const p of [s.a, s.b]) {
        g.beginPath(); g.arc(v.x(p.e), v.y(p.n), 11, 0, 7); g.fillStyle = '#ffab3d'; g.fill(); g.lineWidth = 2; g.strokeStyle = '#111'; g.stroke();
      }
      if (!turning) return;
      const x = v.x((s.a.e + s.b.e) / 2), y = v.y((s.a.n + s.b.n) / 2), words = lenText(fromEdge(s));
      g.font = '700 14px system-ui, sans-serif'; g.textAlign = 'center'; g.textBaseline = 'middle';
      const w = g.measureText(words).width + 16;
      g.fillStyle = 'rgba(8,10,14,.86)'; g.beginPath(); g.roundRect(x - w / 2, y - 13, w, 26, 13); g.fill();
      g.fillStyle = '#fff'; g.fillText(words, x, y + 1);
    });
    g.globalAlpha = 1;
  }

  // ---- the map: the whole field, north up ----
  function view() {
    const w = cv.clientWidth, h = cv.clientHeight;
    let e0 = Infinity, e1 = -Infinity, n0 = Infinity, n1 = -Infinity;
    for (const r of rings()) for (const p of r) { e0 = Math.min(e0, p.e); e1 = Math.max(e1, p.e); n0 = Math.min(n0, p.n); n1 = Math.max(n1, p.n); }
    let k = Math.min((w - 48) / Math.max(1, e1 - e0), (h - 138) / Math.max(1, n1 - n0)), ce = (e0 + e1) / 2, cn = (n0 + n1) / 2;
    if (zoomAt) { k *= ZOOM; ce = zoomAt.e; cn = zoomAt.n; }
    const m = zoomAt ? h / 2 : h / 2 - 5;                 // between the words above and the ways below
    return { w, h, k, x: e => w / 2 + (e - ce) * k, y: n => m - (n - cn) * k,
      e: x => ce + (x - w / 2) / k, n: y => cn - (y - m) / k };
  }
  function draw() { if (!raf && isOpen()) raf = requestAnimationFrame(() => { raf = 0; if (isOpen()) paint(); }); }
  function paint() {
    const dpr = Math.min(2, devicePixelRatio || 1), v = view();
    if (v.w < 2 || !rings().length) return;
    const W = Math.round(v.w * dpr), H = Math.round(v.h * dpr);
    if (cv.width !== W || cv.height !== H) { cv.width = W; cv.height = H; }
    const g = cv.getContext('2d'), day = mapIsDay;
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.fillStyle = day ? '#dfe6dc' : '#0b0e0c'; g.fillRect(0, 0, v.w, v.h);
    g.lineJoin = g.lineCap = 'round';
    const path = (p, shut) => { g.beginPath(); p.forEach((q, i) => g[i ? 'lineTo' : 'moveTo'](v.x(q.e), v.y(q.n))); if (shut) g.closePath(); };

    // the field, its obstacles cut out
    g.beginPath();
    for (const r of rings()) { r.forEach((q, i) => g[i ? 'lineTo' : 'moveTo'](v.x(q.e), v.y(q.n))); g.closePath(); }
    g.fillStyle = day ? '#c3d6b4' : '#18251a'; g.fill('evenodd');
    if (showWork && work) {
      g.save(); g.globalAlpha = 0.75; g.imageSmoothingEnabled = true;
      g.drawImage(work.img, v.x(work.e0), v.y(work.n1), (work.e1 - work.e0) * v.k, (work.n1 - work.n0) * v.k); g.restore();
    }
    rings().forEach((r, i) => {
      path(r, true); g.lineWidth = i === ring ? 5 : 3;
      g.strokeStyle = i === ring ? (day ? '#1c7c3c' : '#4ade80') : (day ? '#7f9a80' : '#4d6b55'); g.stroke();
    });

    paintTurns(g, v, day);

    // the lines there are; the chosen one full, the others dashed
    const picking = pts.length > 0 || turning;
    lines.forEach((l, i) => {
      if (l.pts.length < 2) return;
      const on = i === sel, p = !l.curve ? reach(l.pts) : l.pts;
      g.globalAlpha = (l.vis ? 1 : 0.4) * (picking ? 0.35 : 1);
      g.setLineDash(on ? [] : [9, 9]); g.lineWidth = on ? 5 : 2.5;
      g.strokeStyle = l.ring ? '#d9963a' : l.curve ? (day ? '#0b8f9c' : '#35d0e0') : '#ff5a4f';
      path(p); g.stroke(); g.setLineDash([]);
      if (on && !picking && !l.ring) { dot(g, v, l.pts[0], 'A', 64); dot(g, v, l.pts[l.pts.length - 1], 'B', 64); }
    });
    g.globalAlpha = 1;

    if (pts.length === 2) {                // both that can be made of the two taps
      if (arcs) { path(arcs[way]); g.lineWidth = 7; g.strokeStyle = day ? 'rgba(11,143,156,.55)' : 'rgba(53,208,224,.55)'; g.stroke(); }
      path(pts); g.setLineDash([4, 8]); g.lineWidth = 3; g.strokeStyle = '#ff5a4f'; g.stroke(); g.setLineDash([]);
    }
    const pose = tick && tick.pose;
    if (pose) {
      const x = v.x(pose.e), y = v.y(pose.n);
      g.save(); g.translate(x, y); g.rotate(pose.heading);
      g.beginPath(); g.moveTo(0, -12); g.lineTo(8, 9); g.lineTo(0, 4); g.lineTo(-8, 9); g.closePath();
      g.fillStyle = '#ffd24a'; g.fill(); g.lineWidth = 1.5; g.strokeStyle = '#1b1b1b'; g.stroke(); g.restore();
    }
    pts.forEach((p, i) => dot(g, v, p, 'AB'[i]));
  }
  function reach(p) {                      // an AB line runs across the whole map
    const a = p[0], b = p[p.length - 1], d = Math.hypot(b.e - a.e, b.n - a.n) || 1, u = (b.e - a.e) / d, w = (b.n - a.n) / d;
    return [{ e: a.e - u * 5000, n: a.n - w * 5000 }, { e: b.e + u * 5000, n: b.n + w * 5000 }];
  }
  function dot(g, v, p, letter, top = 14) {   // (top: clear of the words over the map)
    const x = Math.max(14, Math.min(v.w - 14, v.x(p.e))), y = Math.max(top, Math.min(v.h - 14, v.y(p.n)));
    g.beginPath(); g.arc(x, y, 12, 0, 7); g.fillStyle = letter === 'A' ? '#ffbf59' : '#8f8fff'; g.fill();
    g.lineWidth = 2; g.strokeStyle = '#111'; g.stroke();
    g.fillStyle = '#111'; g.font = '700 14px system-ui, sans-serif'; g.textAlign = 'center'; g.textBaseline = 'middle'; g.fillText(letter, x, y + 1);
  }

  // The nearest spot on the edge; a corner when one is within a finger's tip. B stays on A's boundary.
  function nearest(e, n, k, only = pts.length === 1 ? ring : -1) {
    let best = null, corner = null;
    rings().forEach((r, ri) => {
      if (only >= 0 && ri !== only) return;
      r.forEach((a, i) => {
        const b = r[(i + 1) % r.length], dx = b.e - a.e, dn = b.n - a.n, l2 = dx * dx + dn * dn;
        const t = l2 > 0 ? Math.max(0, Math.min(1, ((e - a.e) * dx + (n - a.n) * dn) / l2)) : 0;
        const q = { e: a.e + t * dx, n: a.n + t * dn }, d = Math.hypot(q.e - e, q.n - n), dc = Math.hypot(a.e - e, a.n - n);
        if (!best || d < best.d) best = { ri, d, p: q };
        if (dc * k < 12 && (!corner || dc < corner.d)) corner = { ri, d: dc, p: { e: a.e, n: a.n } };
      });
    });
    return corner && corner.ri === best.ri ? corner : best;
  }
  cv.addEventListener('pointerdown', ev => {
    ev.preventDefault(); ev.stopPropagation();
    nameEl.blur();
    const r = cv.getBoundingClientRect(), f = cv.clientWidth / r.width, v = view();
    const e = v.e((ev.clientX - r.left) * f), n = v.n((ev.clientY - r.top) * f);
    if (zoomOn && !zoomAt) { zoomAt = { e, n }; if (pts.length === 2) pts = []; show(); return; }
    if (turning) { if (!grab) pressTurn(ev, (ev.clientX - r.left) * f, (ev.clientY - r.top) * f, v); return; }
    if (pts.length === 2) { pts = []; arcs = null; }          // a third tap: another A
    const at = nearest(e, n, v.k); if (!at) return;
    zoomAt = null;
    if (pts.length === 1 && Math.hypot(at.p.e - pts[0].e, at.p.n - pts[0].n) < 1) { show(); return; }  // one spot has no direction
    ring = at.ri; pts.push(at.p);
    if (pts.length === 2) {
      const two = boundaryArcs(rings()[ring], pts[0], pts[1]);
      arcs = [two[0], two[1].slice().reverse()];              // both from A to B
      way = polyLen(arcs[0]) <= polyLen(arcs[1]) ? 0 : 1;     // the shorter way round first, as AgOpenGPS
    }
    show();
  });

  // The worked ground, drawn small once when it is switched on.
  function workPicture() {
    if (typeof cov === 'undefined' || !cov || !cov.width) return null;
    const s = Math.min(1, 1024 / Math.max(cov.width, cov.height)), w = Math.max(1, Math.round(cov.width * s)), h = Math.max(1, Math.round(cov.height * s));
    const img = document.createElement('canvas'); img.width = w; img.height = h;
    const g = img.getContext('2d');
    if (cov.canvas) g.drawImage(cov.canvas, 0, 0, w, h);
    else if (cov.surface && CK && grCtx) {
      const small = CK.MakeRenderTarget(grCtx, w, h); if (!small) return null;
      const from = cov.surface.makeImageSnapshot(), paint = new CK.Paint();
      small.getCanvas().clear(CK.TRANSPARENT);
      small.getCanvas().drawImageRectOptions(from, CK.XYWHRect(0, 0, cov.width, cov.height), CK.XYWHRect(0, 0, w, h), CK.FilterMode.Linear, CK.MipmapMode.None, paint);
      small.flush();
      const snap = small.makeImageSnapshot();
      const px = snap.readPixels(0, 0, { width: w, height: h, colorType: CK.ColorType.RGBA_8888, alphaType: CK.AlphaType.Unpremul, colorSpace: CK.ColorSpace.SRGB });
      if (px) g.putImageData(new ImageData(new Uint8ClampedArray(px), w, h), 0, 0);
      snap.delete(); from.delete(); paint.delete(); small.delete();
    }
    return { img, e0: cov.originE, n0: cov.originN, e1: cov.originE + cov.width * cov.cellSize, n1: cov.originN + cov.height * cov.cellSize };
  }

  const on = (id, fn) => $(id).addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); if (!e.currentTarget.disabled) { if (document.activeElement === nameEl) nameEl.blur(); fn(); } });
  on('abd-longb', () => longer('b')); on('abd-longa', () => longer('a'));
  on('abd-work', () => { showWork = !showWork; if (showWork) work = workPicture(); show(); });
  on('abd-clear', () => { clearPick(); show(); });
  on('abd-vis', () => { lines[sel].vis = !lines[sel].vis; dirty = true; show(); });
  on('abd-ring', makeRings);
  on('abd-zoom', () => { zoomOn = !zoomOn; zoomAt = null; show(); });
  on('abd-turn', () => { takeName(); turning = !turning; clearPick(); zoomOn = false; show(); });
  on('abd-turnin', () => setStart(start, shift(starts[start], -TURN_STEP_M)));
  on('abd-turnout', () => setStart(start, shift(starts[start], TURN_STEP_M)));
  on('abd-turndel', () => { starts.splice(start, 1); start = starts.length - 1; startsDirty = true; show(); });
  on('abd-del', remove); on('abd-curve', makeCurve); on('abd-ab', makeAb);
  on('abd-prev', () => step(-1)); on('abd-next', () => step(1));
  on('abd-time', () => { const l = lines[sel]; l.name = unique(l.name + ' ' + new Date().toLocaleTimeString('en-GB'), l); dirty = true; show(); });
  on('abd-way-ab', () => { way = 0; show(); }); on('abd-way-ba', () => { way = 1; show(); });
  on('abd-cancel', close); on('abd-ok', ok);
  nameEl.addEventListener('blur', () => { takeName(); show(); });
  nameEl.addEventListener('keydown', e => { e.stopPropagation(); if (e.key === 'Enter') nameEl.blur(); });
  win.addEventListener('pointerdown', e => e.stopPropagation());
  addEventListener('keydown', e => { if (isOpen() && e.key === 'Escape') { e.stopPropagation(); close(); } }, true);
  new ResizeObserver(draw).observe(box);

  $('bn-abdraw').addEventListener('pointerdown', e => { e.stopPropagation(); abFlyoutClose(); open(); });
  $('trk-draw').addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); open(); });
  // Where a spot of the field is on the screen.
  const at = (e, n) => { const v = view(), r = cv.getBoundingClientRect(), f = r.width / cv.clientWidth; return [r.left + v.x(e) * f, r.top + v.y(n) * f]; };
  return { open, close, isOpen, at };
})();
