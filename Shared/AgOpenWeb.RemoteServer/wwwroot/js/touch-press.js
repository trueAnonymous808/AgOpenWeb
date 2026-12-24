// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// A finger that scrolls a window does not press what it started on.

// The page acts on pointerdown, which is quick, but a finger that drags a list also begins with
// one: scrolling a window pressed the button, the switch or the value box (and so opened the
// keyboard) under the finger. In a window, and in anything that can scroll, a finger's press is
// therefore held back until the finger lifts without having moved, and forgotten when it moves or
// the browser takes the touch for scrolling. The map, the bars, the keyboard and the things that
// are dragged themselves (touch-action: none) still act at once, and so does a mouse.
(() => {
  const SLOP = 12;             // px a finger may drift and still tap
  const REPEAT_WAIT_MS = 400;  // a button that repeats while held starts after this
  const AFTER_MS = 800;        // the browser's own mouse events of a touch come within this
  const WINDOWS = '.ln-panel, .ln-scrim, .dlg-card, .wz-overlay';
  const REPEATS = '.as-nudge';
  const held = new Map();      // pointerId -> { e, target, timer }
  let blockMouse = null;       // { until, x, y }: the mouse press after this touch is not to act

  const scrolls = (size, client, how) => size > client + 1 && (how === 'auto' || how === 'scroll');
  function holdsBack(target) {
    if (!(target instanceof Element) || target.closest('#osk')) return false;
    for (let el = target; el && el !== document.body; el = el.parentElement) {
      const st = getComputedStyle(el);
      if (st.touchAction === 'none') return false;
      if (el.matches(WINDOWS) || scrolls(el.scrollHeight, el.clientHeight, st.overflowY)
        || scrolls(el.scrollWidth, el.clientWidth, st.overflowX)) return true;
    }
    return false;
  }
  // The window may have been drawn anew under the finger: then the same button in it.
  function still(h) {
    if (h.target.isConnected) return h.target;
    const t = document.elementFromPoint(h.e.clientX, h.e.clientY);
    return t && t.id === h.target.id && t.className === h.target.className && t.textContent === h.target.textContent ? t : null;
  }
  function press(h) {
    const target = still(h), e = h.e;
    if (!target) return;
    const p = new PointerEvent('pointerdown', { bubbles: true, cancelable: true, composed: true, view: window,
      pointerId: e.pointerId, pointerType: e.pointerType, isPrimary: e.isPrimary, button: 0, buttons: 1,
      clientX: e.clientX, clientY: e.clientY, screenX: e.screenX, screenY: e.screenY,
      width: e.width, height: e.height, pressure: e.pressure });
    p.heldPress = true;        // let through here and by the ghost-tap filter (map-input.js)
    // A handler that stops the press's default also stops the mouse press the browser makes of the
    // touch, which would take the focus from a field it has just opened.
    if (!target.dispatchEvent(p)) block(e);
  }
  function block(e) { blockMouse = { until: performance.now() + AFTER_MS, x: e.clientX, y: e.clientY }; }
  function drop(id) {
    const h = held.get(id);
    if (!h) return null;
    clearTimeout(h.timer); held.delete(id);
    return h;
  }

  // The browser sets a slider to where the finger lands, before it knows whether the finger slides
  // it or scrolls the window. Scrolled: the slider goes back, and its value is not sent.
  let slider = null;           // { el, id, was, scrolled }
  addEventListener('pointerdown', e => {
    const el = e.target;
    slider = e.pointerType === 'touch' && el instanceof HTMLInputElement && el.type === 'range'
      ? { el, id: e.pointerId, was: el.value, scrolled: false } : null;
  }, true);
  addEventListener('pointerup', e => { if (slider && e.pointerId === slider.id) slider = null; }, true);
  function back() {
    if (slider.el.value === slider.was) return;
    slider.el.value = slider.was;
    slider.el.dispatchEvent(new Event('input', { bubbles: true })); // the number beside it
  }
  addEventListener('pointercancel', e => { if (slider && e.pointerId === slider.id) { slider.scrolled = true; back(); } }, true);
  addEventListener('change', e => {
    if (!slider || e.target !== slider.el) return;
    e.stopImmediatePropagation();
    if (slider.scrolled) back();
  }, true);

  addEventListener('pointerdown', e => {
    if (e.heldPress || e.pointerType !== 'touch') return;
    blockMouse = null;
    if (!holdsBack(e.target)) return;
    e.stopImmediatePropagation();
    const h = { e, target: e.target, timer: 0 };
    held.set(e.pointerId, h);
    if (e.target.closest(REPEATS)) h.timer = setTimeout(() => { if (drop(e.pointerId)) press(h); }, REPEAT_WAIT_MS);
  }, true);
  addEventListener('pointermove', e => {
    const h = held.get(e.pointerId);
    if (h && Math.hypot(e.clientX - h.e.clientX, e.clientY - h.e.clientY) > SLOP) { drop(e.pointerId); block(e); }
  }, true);
  addEventListener('pointercancel', e => { if (drop(e.pointerId)) block(e); }, true);
  addEventListener('pointerup', e => {
    const h = drop(e.pointerId);
    if (h && Math.hypot(e.clientX - h.e.clientX, e.clientY - h.e.clientY) <= SLOP) press(h);
  }, true);
  addEventListener('blur', () => { for (const id of [...held.keys()]) drop(id); });
  // A slow tap must not become the browser's own menu, which would take the touch away.
  addEventListener('contextmenu', e => { if (held.size && !e.target.closest('input, textarea')) e.preventDefault(); }, true);
  addEventListener('mousedown', e => {
    if (!blockMouse || performance.now() > blockMouse.until || Math.hypot(e.clientX - blockMouse.x, e.clientY - blockMouse.y) > 30) return;
    e.preventDefault(); e.stopImmediatePropagation();
  }, true);
})();
