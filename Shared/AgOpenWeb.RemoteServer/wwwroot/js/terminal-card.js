// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The screen of an implement's terminal on a serial cable.

// ---- The implement's own screen ----
// An ISOBUS implement brings its own screen; one on a serial cable only says numbers. This window is drawn here from what it
// says and laid out like such a screen: the implement with its sections, the rate, and the keys beside them. It is one more
// implement of the first virtual terminal (Vt in js/vt.js), so there is one window and one button for both. It shows what
// the terminal says and nothing it does not: a line it has no number for is not there, and a rate it does not take from
// outside has no keys. The same screen for each sort of implement and every terminal (Docs/IMPLEMENT_TERMINAL.md), and
// for an implement without one, whose sections this program's own machine module switches: what the program orders.
const TerminalCard = (() => {
  const $ = id => document.getElementById(id);
  const page = $('term-page'), pic = $('ct-pic');
  const EMS = [12, 14.5, 17, 21];   // by the VT card's own sizes
  // Three ways to lay it out, in ems: [name, width, height] without the header (css/terminal-card.css).
  const LAYOUTS = [['wide', 36, 31], ['tall', 26.5, 41], ['low', 54.5, 17.5]], LESS = 5.8;   // (without the rate, a row less)
  const BIG = 10, LATER = 700, TOPS = 5000, EDGE = 8;   // EDGE: the card's own rim round it
  let size = 1, fitted = null, card = null, had = '';

  const isOpen = () => !!card && card.style.display !== 'none' && card.classList.contains('vt-serial');
  const now = () => statusBar && (statusBar.terminal || plain());
  const shortName = () => { const t = now(); return !t ? '' : t.own ? profiles && profiles.activeTool || I18n.text(tr('Implement')) : t.name.replace(MAKER, '$1'); };

  // The implement on the program's own module, once that has answered (the simulator plays it too). With an ISOBUS
  // implement on the tractor there is none: that one has its own screen.
  let module = false;
  function plain() {
    const s = statusBar, iso = s.isobus, ok = s.machineOk || s.simEnabled;
    module = s.machineConf !== false && (ok || module);
    return module && !(iso && iso.sections) && !Vt.implement() && tick && tick.sections && tick.sections.length
      ? { own: true, name: '', answers: ok, sections: 0, reported: [], sort: 0 } : null;
  }

  // As large as chosen, as far as there is room; of the three the one that comes out largest.
  function lay() {
    if (!isOpen()) return;
    const hdr = (card.querySelector('.chart-hdr').offsetHeight || 36) + card.querySelector('.vt-alarm').offsetHeight + EDGE, small = innerWidth <= 560 || innerHeight <= 480;
    const right = $('rightnav').getBoundingClientRect().width / uiZoom, edge = small ? 4 : 80;
    const [w, h] = fitted || [innerWidth / uiZoom - edge - right - 8 - EDGE, innerHeight / uiZoom - Math.max(0, hudBarBottom) / uiZoom - (small ? 4 : 24) - 6];
    let best = null;
    const less = page.classList.contains('own') ? LESS : 0;
    for (const [name, ew, tall] of LAYOUTS) {
      const eh = tall - (name === 'low' ? 0 : less);
      const em = Math.min(fitted ? 40 : EMS[size], w / ew, (h - hdr) / eh);
      if (!best || em > best.em + 0.01) best = { name, em };
    }
    page.style.setProperty('--te', Math.max(6, best.em).toFixed(2) + 'px');
    for (const [name] of LAYOUTS) page.classList.toggle('ct-' + name, name === best.name);
    fit();
  }
  // Words are longer in one language than in the other: the letters of a tile or a key that holds more than it has room for
  // are made smaller. Looked at only when a text is longer or shorter than before, or the window another size.
  const boxes = [...page.querySelectorAll('.ct-tile, .ct-key')];
  let fits = '';
  function fit() {
    const key = page.className + page.style.getPropertyValue('--te') + boxes.map(b => b.textContent.length).join() + I18n.language;
    if (key === fits) return;
    fits = key;
    for (const b of boxes) {
      b.style.fontSize = '';
      for (let k = 0.95; k > 0.55 && (b.scrollWidth > b.clientWidth || b.scrollHeight > b.clientHeight); k -= 0.05) b.style.fontSize = k.toFixed(2) + 'em';
    }
  }
  addEventListener('resize', () => { if (!fitted) lay(); });
  addEventListener('uizoom', () => { if (!fitted) lay(); });

  // ---- the implement ----
  // What it is: as the terminal is known to drive, else as the implement is set here.
  const SORTS = { 1: 'spread', 2: 'seed', 3: 'spray' };
  const KINDS = { spreader: 'spread', manure: 'spread', sprayer: 'spray', slurry: 'spray', seeder: 'seed', planter: 'seed', potato: 'seed' };
  const sortOf = t => SORTS[t.sort] || KINDS[implementKind()] || 'till';
  let drawn = '';
  pic.setAttribute('viewBox', ImplementPicture.box);
  function draw(sort, n) {
    const key = sort + n;
    if (key === drawn) return;
    drawn = key;
    pic.innerHTML = ImplementPicture.draw(sort, n);
  }
  // A tap on a section does what its button under the map does.
  pic.addEventListener('pointerdown', e => {
    const g = e.target.closest('g[data-i]');
    if (!g || !usable() || zoneLayout() || +g.dataset.i >= tick.sections.length || pic.querySelectorAll('g[data-i]').length > ImplementPicture.numbered) return;
    transport.send('section.toggle|' + g.dataset.i);
  });

  // ---- the rate ----
  // One tap after the other makes one order: it goes when no more come.
  let want = null, later = null;
  const rateUnit = sort => sort === 'spray' ? 'lha' : 'kgha';
  function step(by) {
    const t = now();
    if (!t || !t.answers || !(t.rate >= 0) || !iHoldControl) return;
    const u = rateUnit(sortOf(t)), from = want !== null ? want : t.rateOrdered >= 0 ? t.rateOrdered : t.rate;
    want = Math.max(1, Math.min(TOPS, Math.round(fromDisplayUnit(Math.round(toDisplayUnit(from, u)) + by, u))));
    clearTimeout(later);
    later = setTimeout(() => { const kgHa = want; setRate(kgHa).finally(() => { if (want === kgHa) want = null; }); }, LATER);
    render();
  }
  const key = (id, tap) => $(id).addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); if (!$(id).classList.contains('off')) tap(); });
  key('ct-up', () => step(BIG));
  key('ct-down', () => step(-BIG));
  key('ct-type', () => { clearTimeout(later); want = null; openRate(now().rate); });
  key('ct-amount', openFill);
  key('ct-auto', () => transport.send('section.master'));
  key('ct-hand', () => transport.send('section.manual'));
  key('ct-stop', () => transport.send('section.off'));

  // ---- what it says ----
  const usable = () => !!(iHoldControl && scene && scene.hasField && tick && tick.sections && tick.sections.length);
  const put = (el, text) => { if (el.textContent !== text) el.textContent = text; };
  const short = (v, u, dec) => String(+toDisplayUnit(v, u).toFixed(dec));
  function tile(id, value, small) {
    const el = $(id);
    el.classList.toggle('none', value === null);
    if (value === null) return;
    put(el.children[1], value);
    put(el.children[2], small || '');
  }
  // What is in the hopper: as the terminal weighs it, else as it was filled less what went out since.
  const hopperName = () => sortOf(now()) === 'spray' ? tr('In the tank') : tr('In the hopper');
  const massOf = () => sortOf(now()) === 'spray' ? 'l' : 'kg';
  function openFill() {
    const t = now();
    if (!t || t.hopperSaid || !iHoldControl) return;
    openHopper(I18n.text(hopperName()), t.spread >= 0 ? I18n.text(tr('Put out since the field was opened')) + ': \u2248 ' + fmtUnit(t.spread, massOf(), 0) : '', massOf());
  }
  const says = text => tr('Terminal: {value}', { value: text });

  function render() {
    const t = now();
    // its name on the card and in the box of implements, and the card itself: only when they change
    const is = t ? [t.own ? shortName() : t.name, t.answers].join('|') : '';
    if (is !== had) { had = is; Vt.serial(); }
    if (!t || !isOpen()) return;
    const sort = sortOf(t), unit = rateUnit(sort), mass = massOf(), op = tick && tick.op;
    const program = tick && tick.sections || [], told = t.sections > 0, n = Math.min(64, t.sections || program.length || 1);
    page.classList.toggle('silent', !t.answers);
    if (page.classList.contains('own') !== !!t.own) { page.classList.toggle('own', !!t.own); lay(); }

    draw(sort, n);
    let wide = 0;
    const spans = scene && scene.toolSections || [];
    pic.querySelectorAll('g[data-i]').forEach((g, i) => {
      const on = told ? t.reported[i] : [1, 2, 3].includes(program[i]);
      g.classList.toggle('on', !!on);
      g.classList.toggle('guess', !told && !(t.own && t.answers));
      g.querySelector('.ip-way').style.fill = SECTION_COLORS[program[i]] || 'transparent';
      if (on && spans[i]) wide += spans[i].right - spans[i].left;
    });

    // The rate: as it is set there; ordered here and not said there yet, in yellow.
    const takes = t.rate >= 0, ordered = want !== null ? want : t.rateOrdered >= 0 ? t.rateOrdered : null;
    page.classList.toggle('norate', !takes);
    $('ct-rate').classList.toggle('waits', ordered !== null);
    put($('ct-rate-v'), takes ? String(Math.round(toDisplayUnit(ordered !== null ? ordered : t.rate, unit))) : '\u2013');
    put($('ct-rate-u'), unitLabel(unit));
    put($('ct-rate-s'), I18n.text(!t.answers ? '' : !takes ? tr('Set it at the terminal') : ordered !== null ? tr('Waiting for the terminal') : tr('Confirmed by the terminal')));
    put($('ct-rate-a'), t.actual >= 0 ? I18n.text(tr('Coming out now: {rate}', { rate: fmtUnit(t.actual, unit, 0) })) : '');

    tile('ct-speed', fmtUnit((lastTick ? lastTick.speed : 0) * 3.6, 'kmh', 1), t.speed >= 0 ? I18n.text(says(fmtUnit(t.speed * 3.6, 'kmh', 1))) : '');
    tile('ct-width', short(t.width >= 0 ? t.width : wide, 'm', 1) + ' / ' + short(toolWidthM(), 'm', 1) + ' ' + unitLabel('m'));
    const worked = scene && scene.hasField ? statusBar.workedAreaSqM || 0 : null;
    tile('ct-area', worked === null ? null : fmtUnit(worked / 10000, 'ha', 2),
      t.area >= 0 || t.way >= 0 ? I18n.text(says([t.area >= 0 ? fmtUnit(t.area / 10000, 'ha', 2) : '', t.way >= 0 ? fmtUnit(t.way / 1000, 'km', 1) : ''].filter(Boolean).join(' \u00b7 '))) : '');
    const filled = t.hopper >= 0, rate = t.actual > 0 ? t.actual : t.rate;
    $('ct-amount').classList.toggle('low', filled && t.hopperLow);
    $('ct-amount').classList.toggle('asks', !t.hopperSaid && iHoldControl);
    put($('ct-amount').children[0], I18n.text(filled ? hopperName() : tr('Put out since the field was opened')));
    tile('ct-amount', filled ? (t.hopperSaid ? '' : '\u2248 ') + fmtUnit(t.hopper, mass, 0) : t.spread >= 0 ? '\u2248 ' + fmtUnit(t.spread, mass, 0) : t.own || !takes ? null : '\u2013',
      I18n.text(!filled ? tr('How much is in it now?') : rate > 0 ? tr('Enough for {area}', { area: fmtUnit(t.hopper / rate, 'ha', 1) }) : ''));

    const mine = iHoldControl, field = usable();
    for (const id of ['ct-up', 'ct-down', 'ct-type']) $(id).classList.toggle('off', !mine || !t.answers);
    for (const id of ['ct-auto', 'ct-hand', 'ct-stop']) $(id).classList.toggle('off', !field);
    for (const id of ['ct-up-u', 'ct-down-u']) put($(id), unitLabel(unit));
    $('ct-auto').classList.toggle('on', !!(op && op.sectionAuto));
    $('ct-hand').classList.toggle('on', !!(op && op.sectionManual));
    fit();
  }

  return {
    render,
    here: () => !!now(),
    answers: () => !!(now() && now().answers),
    name: () => shortName() || I18n.text(tr('Implement terminal')),
    // The VT card it is a page of: its size, and the room it has in the pane beside the map (null: over the map).
    mount(to, body) { card = to; body.appendChild(page); },
    sized(ix) { size = ix; lay(); },
    fit(w, h) { fitted = w == null ? null : [w - EDGE, h]; lay(); },
    shown() { lay(); render(); },
    open: () => Vt.openSerial(), rateUnit: () => now() ? rateUnit(sortOf(now())) : 'kgha',
  };
})();
