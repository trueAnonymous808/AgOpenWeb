// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Which buttons the right side has and in what order (AgOpenGPS FormButtonsRightPanel).

// This browser's own choice, as the look. A button taken off still comes back while what it
// switches is on, so that it can always be switched off; AutoSteer's stays.
const RightButtons = (() => {
  const KEY = 'screen.rightButtons';
  const PARTS = {
    contour: ['rn-contour', 'rn-contourlock'], cycle: ['rn-cycle'], cycleback: ['rn-cycleback'], autotrack: ['rn-autotrack'],
    manual: ['rn-manual'], auto: ['rn-auto', 'rn-isobus'], youturn: ['rn-youturn'], steer: ['rn-steer'],
  };
  const ALL = Object.keys(PARTS), ALWAYS = 'steer';
  let order = null;   // the names from the top; null: all, as they stand in the page
  try { order = clean(JSON.parse(localStorage.getItem(KEY))); } catch (_) {}
  const picks = [...document.querySelectorAll('.sa-rightbtn')];

  function clean(names) {
    if (!Array.isArray(names)) return null;
    const kept = [...new Set(names)].filter(n => ALL.includes(n));
    return kept.includes(ALWAYS) ? kept : [...kept, ALWAYS];
  }
  function apply() {
    const shown = order || ALL;
    ALL.forEach((name, i) => {
      const at = shown.indexOf(name);
      for (const id of PARTS[name]) document.getElementById(id).style.order = at >= 0 ? at + 1 : ALL.length + 1 + i;
    });
    for (const b of picks) {
      const at = shown.indexOf(b.dataset.btn);
      b.classList.toggle('active', at >= 0);
      b.querySelector('.sa-pos').textContent = at >= 0 ? at + 1 : '–';
    }
    update(tick && tick.op);
  }
  function set(next) {
    order = next;
    try { if (order) localStorage.setItem(KEY, JSON.stringify(order)); else localStorage.removeItem(KEY); } catch (_) {}
    apply();
  }
  // A shown one is taken off; one that is off goes to the bottom.
  function toggle(name) {
    const shown = order || ALL;
    if (!shown.includes(name)) set([...shown, name]);
    else if (name !== ALWAYS) set(shown.filter(n => n !== name));
    else set([...shown.filter(n => n !== name), name]);
  }
  // Each frame: op = what is on now.
  function update(op) {
    const on = { contour: op && op.contour, manual: op && op.sectionManual, auto: op && op.sectionAuto, youturn: op && op.youturn };
    for (const name of ALL)
      document.getElementById(PARTS[name][0]).classList.toggle('rn-off', !!order && !order.includes(name) && !on[name]);
  }
  for (const b of picks) b.addEventListener('click', e => { e.stopPropagation(); toggle(b.dataset.btn); });
  document.getElementById('sa-rightdefault').addEventListener('click', e => { e.stopPropagation(); set(null); });
  apply();
  return { update };
})();
