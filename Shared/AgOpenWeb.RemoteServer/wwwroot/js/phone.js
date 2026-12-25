// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Two fingers on the map (zoom, turn, tilt), and a phone's menu button (css/phone.css).

(() => {
  // ---- two fingers on the map ----
  // Apart or together zooms, round each other turns the view, both up or down tilts it. What the
  // fingers do first decides: a pinch does not tilt the map, nor a tilt zoom it.
  const START = 14, TURN_START = 0.2; // px, radians
  const fingers = new Map();          // pointerId -> [x, y], those that began on the map
  let g = null;
  function span() {
    const [a, b] = [...fingers.values()];
    return { d: Math.max(20, Math.hypot(b[0] - a[0], b[1] - a[1])), a: Math.atan2(b[1] - a[1], b[0] - a[0]), y: (a[1] + b[1]) / 2 };
  }
  const turnOf = (to, from) => Math.atan2(Math.sin(to - from), Math.cos(to - from));
  addEventListener('pointerdown', e => {
    if (e.pointerType !== 'touch') return;
    if (e.isPrimary) fingers.clear();  // a release never seen
    if (editDragIdx >= 0) return;      // a point of a line is being dragged
    fingers.set(e.pointerId, [e.clientX, e.clientY]);
    if (fingers.size === 2) { g = { from: span(), last: span(), how: '', turning: false }; dragging = false; gestureOnMap = false; }
  });
  addEventListener('pointermove', e => {
    const f = fingers.get(e.pointerId);
    if (!f) return;
    f[0] = e.clientX; f[1] = e.clientY;
    if (!g || fingers.size !== 2) return;
    const s = span(), was = g.last;
    if (!g.how) {
      const apart = Math.abs(s.d - g.from.d), up = Math.abs(s.y - g.from.y), turn = Math.abs(turnOf(s.a, g.from.a));
      if (apart < START && up < START && turn < TURN_START) return;
      g.how = up > apart && turn < TURN_START ? 'tilt' : 'pinch';
      g.last = s;
      return;
    }
    if (g.how === 'tilt') pitch = Math.min(MAX_PITCH, Math.max(0, pitch + (s.y - was.y) * -0.006));
    else {
      pxPerM = Math.min(200, Math.max(0.2, pxPerM * s.d / was.d));
      if (!g.turning && Math.abs(turnOf(s.a, g.from.a)) >= TURN_START) g.turning = true;
      else if (g.turning) viewTurn -= turnOf(s.a, was.a);
    }
    g.last = s;
  });
  function lift(e) { if (fingers.delete(e.pointerId)) { g = null; } }
  addEventListener('pointerup', lift, true);
  addEventListener('pointercancel', lift, true);

  // ---- the menu button: on a phone the left column stands behind it ----
  const body = document.body, button = document.getElementById('sb-menu'), column = document.getElementById('leftnav');
  const out = on => { body.classList.toggle('ln-out', on); button.classList.toggle('active', on); };
  button.addEventListener('pointerdown', e => {
    e.stopPropagation();
    const on = !body.classList.contains('ln-out');
    lnCloseAll(); out(on);
  });
  column.addEventListener('pointerdown', () => { if (body.classList.contains('ln-out')) setTimeout(() => { if (document.querySelector('.ln-panel.open')) out(false); }); }, true);
  // A tap beside it only puts it away.
  addEventListener('pointerdown', e => {
    if (!body.classList.contains('ln-out') || column.contains(e.target) || button.contains(e.target)) return;
    out(false);
    if (e.target.id === 'ck') e.stopImmediatePropagation();
  }, true);
})();
