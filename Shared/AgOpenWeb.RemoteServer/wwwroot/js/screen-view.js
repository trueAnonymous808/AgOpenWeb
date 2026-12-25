// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// This screen's own view: how the grid lies, how bright the screen is, how solid the machine.

// AgOpenGPS's grid window (along the line, or by two points; pressed again the grid lies north
// again) and its brightness and opacity settings. The brightness dims the page, so it works on
// every tablet and phone without asking the system for the backlight. Kept by the browser, but for
// the grid, which is of the field that is open.
const ScreenView = (() => {
  const $ = id => document.getElementById(id);
  const KEY = 'screen.view', LEAST = { bright: 30, solid: 10, tool: 10 }; // %: a screen that is dimmed too far cannot be set back
  const own = { bright: 100, solid: 100, tool: 100 };   // solid: the tractor or machine; tool: its implement
  try {
    const kept = JSON.parse(localStorage.getItem(KEY)) || {};
    for (const k of Object.keys(own)) if (kept[k] >= LEAST[k] && kept[k] <= 100) own[k] = +kept[k];
  } catch (_) {}
  const dim = document.createElement('div');
  dim.id = 'screendim'; document.body.append(dim);
  let paint = null;
  let grid = { how: '', heading: 0, e: 0, n: 0, field: '' };

  function show() {
    dim.style.opacity = 1 - own.bright / 100;
    dim.hidden = own.bright >= 100;
    for (const k of Object.keys(own)) { $('sv-' + k).value = own[k]; $('sv-' + k + '-v').textContent = own[k] + ' %'; }
    for (const how of ['line', 'points']) $('sv-grid-' + how).classList.toggle('active', grid.how === how);
  }
  for (const k of Object.keys(own)) $('sv-' + k).addEventListener('input', e => {
    own[k] = +e.target.value;
    try { localStorage.setItem(KEY, JSON.stringify(own)); } catch (_) {}
    show();
  });

  const field = () => scene && scene.hasField ? scene.fieldName || '' : '';
  function lay(how, a, b) {
    grid = { how, heading: Math.atan2(b.e - a.e, b.n - a.n), e: a.e, n: a.n, field: field() };
    if (config && config.display && !config.display.gridVisible && iHoldControl) cfgSend('display.gridVisible', '1');
    show();
  }
  function north() { grid = { how: '', heading: 0, e: 0, n: 0, field: '' }; show(); }
  const onPress = (id, fn) => $(id).addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); fn(); });
  onPress('sv-grid-line', () => {
    if (grid.how === 'line') { north(); return; }
    const pts = scene && (scene.guidanceLine || (scene.tracks && scene.tracks[0] && scene.tracks[0].points));
    if (!pts || pts.length < 2) { showToast(tr('Choose a guidance line first')); return; }
    lay('line', pts[0], pts[pts.length - 1]);
  });
  onPress('sv-grid-points', () => {
    if (grid.how === 'points') { north(); return; }
    lnCloseAll();
    startMapTap({ hint: tr('Tap the first point of the grid line'), onTap: (e, n) => {
      const a = { e, n };
      startMapTap({ hint: tr('Tap the second point of the grid line'), onTap: (e2, n2) => {
        if (Math.hypot(e2 - a.e, n2 - a.n) < 1) return; // the same spot again: no direction
        endMapTap(); lay('points', a, { e: e2, n: n2 });
      } });
    } });
  });
  show();
  return {
    /** How the grid lies: its heading (rad) and a point it goes through. */
    get grid() { if (grid.how && grid.field !== field()) north(); return grid; },
    /** How solid the tractor ('solid') or the implement ('tool') is, 0..1. */
    opacity: part => own[part] / 100,
    /** Draws the tractor ('solid') or the implement ('tool') as solid as it is set to be. */
    drawn(part, canvas, draw) {
      if (own[part] >= 100) { draw(); return; }
      if (!paint) paint = new CK.Paint();
      paint.setAlphaf(own[part] / 100);
      const saves = canvas.getSaveCount();
      canvas.saveLayer(paint);
      try { draw(); } finally { canvas.restoreToCount(saves); }
    },
  };
})();
