// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The screen's look: as AgOpenGPS (the usual, css/look-agopengps.css) or as AgOpenWeb.

// Only where the bars stand and what they look like: the buttons and what they do are the same
// ones. This browser's own choice, as the card layout: a tablet and a phone may differ.
const Look = (() => {
  const KEY = 'screen.look';
  let look = 'aog';
  try { if (localStorage.getItem(KEY) === 'aow') look = 'aow'; } catch (_) {}
  const buttons = [...document.querySelectorAll('.sa-look')];
  function apply() {
    document.body.classList.toggle('look-aog', look === 'aog');
    for (const b of buttons) b.classList.toggle('active', b.dataset.look === look);
    placeHud(); placeCorner();
  }
  function set(name) {
    look = name;
    try { localStorage.setItem(KEY, look); } catch (_) {}
    apply();
  }
  for (const b of buttons) b.addEventListener('click', e => { e.stopPropagation(); set(b.dataset.look); });
  // The top bar's button: one tap to the other look and back.
  const top = document.getElementById('sb-look');
  top.addEventListener('pointerdown', e => e.stopPropagation()); // the map is not panned by it
  top.addEventListener('click', e => { e.stopPropagation(); set(look === 'aog' ? 'aow' : 'aog'); });
  apply();
  return { get name() { return look; } };
})();

// The bars', the text's and the bare field's colours, by day and by night. This browser's own choice too; only what was
// changed is kept, so a colour left alone follows the look.
const ScreenColours = (() => {
  const KEY = 'screen.colours';
  // (the bars and the text as the look's own style sheets have them, for the pickers)
  const USUAL = { day: { frame: '#dde4f0', field: MAP_CLEAR.day, text: '#0a0e18' }, night: { frame: '#08080a', field: MAP_CLEAR.night, text: '#f2f3f6' } };
  // (on the bars round the map only: the windows keep the theme's own letters on its own ground)
  const bars = document.querySelectorAll('#statusbar, #leftnav, #rightnav, #bottomnav .bn-bar');
  const inputs = [...document.querySelectorAll('.sa-colours [data-col]')];
  let own = {};
  try { own = JSON.parse(localStorage.getItem(KEY)) || {}; } catch (_) {}
  for (const k of Object.keys(own)) if (!/^#[0-9a-f]{6}$/i.test(own[k])) delete own[k];
  function apply() {
    const now = mapIsDay ? 'day' : 'night';
    for (const [name, vars] of [['frame', ['--frame', '--float-bg']], ['text', ['--text', '--text-2', '--text-muted']]])
      for (const v of vars) {
        const c = own[now + '.' + name];
        for (const b of bars) if (c) b.style.setProperty(v, c); else b.style.removeProperty(v);
      }
    for (const i of inputs) {
      const [when, name] = i.dataset.col.split('.');
      if (document.activeElement !== i) i.value = own[i.dataset.col] || USUAL[when][name];
    }
  }
  function keep() {
    try { localStorage.setItem(KEY, JSON.stringify(own)); } catch (_) {}
    apply();
  }
  for (const i of inputs) i.addEventListener('input', () => { own[i.dataset.col] = i.value; keep(); });
  document.getElementById('sa-colreset').addEventListener('click', e => { e.stopPropagation(); own = {}; keep(); });
  apply();
  return { apply, field: () => { const k = mapIsDay ? 'day' : 'night'; return own[k + '.field'] || MAP_CLEAR[k]; } };
})();
