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
