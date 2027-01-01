// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The window of an implement's terminal on a serial cable.

// ---- The implement's own window ----
// An ISOBUS implement brings its own screen; one on a serial cable only says numbers. This window is drawn here from what it
// says and laid out like such a screen: the implement with its sections, the rate, and the keys beside them. It shows what
// the terminal says and nothing it does not: a line it has no number for is not there, and a rate it does not take from
// outside has no keys. The same window for each sort of implement and every terminal (Docs/IMPLEMENT_TERMINAL.md).
const TerminalCard = (() => {
  const $ = id => document.getElementById(id);
  const card = $('term-card'), navBtn = $('ln-term'), pic = $('ct-pic');
  const EMS = [12, 14.5, 17, 21], KEY = 'term.size';
  // Three ways to lay it out, in ems: [name, width, height] without the header (css/terminal-card.css).
  const LAYOUTS = [['wide', 36, 29.5], ['tall', 26.5, 39.5], ['low', 54.5, 17.5]];
  const BIG = 10, NUMBERED = 16, LATER = 700, TOPS = 5000;
  let size = 1, fitted = null;
  try { const k = EMS.indexOf(+localStorage.getItem(KEY)); if (k >= 0) size = k; } catch (_) {}

  wireCardDrag(card);
  const pane = CardPane.track(card, { name: () => shortName() || tr('Implement terminal'), isOpen: () => isOpen(), fit(w, h) { fitted = w == null ? null : [w, h]; lay(); } });
  const isOpen = () => card.style.display !== 'none';
  const now = () => statusBar && statusBar.terminal;
  const shortName = () => { const t = now(); return t ? t.name.replace(MAKER, '$1') : ''; };

  // As large as chosen, as far as there is room; of the three the one that comes out largest.
  function lay() {
    if (!isOpen()) return;
    const hdr = card.querySelector('.chart-hdr').offsetHeight || 36, small = innerWidth <= 560 || innerHeight <= 480;
    const right = $('rightnav').getBoundingClientRect().width / uiZoom, edge = small ? 4 : 80;
    const [w, h] = fitted || [innerWidth / uiZoom - edge - right - 8, innerHeight / uiZoom - Math.max(0, hudBarBottom) / uiZoom - (small ? 4 : 24) - 6];
    let best = null;
    for (const [name, ew, eh] of LAYOUTS) {
      const em = Math.min(fitted ? 40 : EMS[size], w / ew, (h - hdr) / eh);
      if (!best || em > best.em + 0.01) best = { name, em };
    }
    card.style.setProperty('--te', Math.max(6, best.em).toFixed(2) + 'px');
    for (const [name] of LAYOUTS) card.classList.toggle('ct-' + name, name === best.name);
    fit();
  }
  // Words are longer in one language than in the other: the letters of a tile or a key that holds more than it has room for
  // are made smaller. Looked at only when a text is longer or shorter than before, or the window another size.
  const boxes = [...card.querySelectorAll('.ct-tile, .ct-key')];
  let fits = '';
  function fit() {
    const key = card.className + card.style.getPropertyValue('--te') + boxes.map(b => b.textContent.length).join() + I18n.language;
    if (key === fits) return;
    fits = key;
    for (const b of boxes) {
      b.style.fontSize = '';
      for (let k = 0.95; k > 0.55 && (b.scrollWidth > b.clientWidth || b.scrollHeight > b.clientHeight); k -= 0.05) b.style.fontSize = k.toFixed(2) + 'em';
    }
  }
  addEventListener('resize', () => { if (!fitted) lay(); });
  addEventListener('uizoom', () => { if (!fitted) lay(); });

  function setOpen(on) {
    card.style.display = on ? '' : 'none';
    navBtn.classList.toggle('active', on);
    CardPane.shown(pane, on);
    if (on) { lay(); render(); }
  }
  navBtn.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); setOpen(!isOpen()); });
  $('ct-x').addEventListener('pointerdown', e => { e.stopPropagation(); setOpen(false); });
  $('ct-size').addEventListener('pointerdown', e => {
    e.stopPropagation();
    size = (size + 1) % EMS.length;
    try { localStorage.setItem(KEY, EMS[size]); } catch (_) {}
    lay();
  });

  // ---- the implement ----
  // What it is: as the terminal is known to drive, else as the implement is set here.
  const SORTS = { 1: 'spread', 2: 'seed', 3: 'spray' };
  const KINDS = { spreader: 'spread', manure: 'spread', sprayer: 'spray', slurry: 'spray', seeder: 'seed', planter: 'seed', potato: 'seed' };
  const sortOf = t => SORTS[t.sort] || KINDS[implementKind()] || 'till';
  const WIDE = 520, TOP = 150, STRIP = 40, MID = WIDE / 2;
  const TIPS = { spread: 92, spray: 84, seed: 84, till: 96 };   // where a section's part begins
  const BODY = {
    spread: '<path class="ct-in" d="M176 20 Q260 -6 344 20Z"/><path class="ct-body" d="M160 20H360L318 72H202Z"/><path class="ct-frame" d="M222 72v10M298 72v10"/><ellipse class="ct-disc" cx="222" cy="86" rx="30" ry="7"/><ellipse class="ct-disc" cx="298" cy="86" rx="30" ry="7"/>',
    spray: '<rect class="ct-body" x="190" y="6" width="140" height="52" rx="18"/><path class="ct-in" d="M200 34H320V44Q320 50 312 50H208Q200 50 200 44Z"/><path class="ct-frame" d="M260 58V76M16 76H504"/>',
    seed: '<path class="ct-in" d="M120 12Q260 -4 400 12Z"/><path class="ct-body" d="M104 12H416L392 50H128Z"/><path class="ct-frame" d="M16 76H504M150 50V76M370 50V76"/>',
    till: '<path class="ct-frame" d="M248 8H272L300 46H220ZM220 46V60M300 46V60"/><circle class="ct-disc" cx="260" cy="9" r="6"/><circle class="ct-disc" cx="220" cy="46" r="6"/><circle class="ct-disc" cx="300" cy="46" r="6"/><rect class="ct-body" x="8" y="56" width="504" height="18" rx="4"/>',
  };
  // A cultivator's legs over a section, each with its share.
  function tines(a, b) {
    const many = Math.max(1, Math.min(3, Math.round((b - a) / 30))), apart = (b - a) / many, w = Math.min(9, apart / 3);
    let s = '';
    for (let i = 0; i < many; i++) {
      const x = a + (i + 0.5) * apart;
      s += `<path class="ct-tine" d="M${x} 74V88C${x} 100 ${x + w} 100 ${x + w} 112S${x} 124 ${x} ${TOP - 20}"/><path class="ct-foot" d="M${x - w} ${TOP - 20}H${x + w}L${x} ${TOP - 3}Z"/>`;
    }
    return s;
  }
  let drawn = '';
  function draw(sort, n) {
    const key = sort + n;
    if (key === drawn) return;
    drawn = key;
    let s = '';
    for (let i = 0; i < n; i++) {
      const a = 8 + i * (WIDE - 16) / n, b = 8 + (i + 1) * (WIDE - 16) / n - (n > 32 ? 1 : 3), m = (a + b) / 2, y = TIPS[sort];
      const tip = x => sort === 'spread' ? MID + (x - MID) * 0.28 : x;
      const part = sort === 'spray' ? `<path class="ct-part" d="M${m - 2} ${y}H${m + 2}L${b} ${TOP}H${a}Z"/>`
        : sort === 'spread' ? `<path class="ct-part" d="M${tip(a)} ${y + 4}H${tip(b)}L${b} ${TOP}H${a}Z"/>`
        : sort === 'seed' ? `<path class="ct-tine" d="M${m} ${y - 8}V${TOP - 14}"/><circle class="ct-foot" cx="${m}" cy="${TOP - 12}" r="${Math.min(9, (b - a) / 3)}"/>`
        : tines(a, b);
      s += `<g data-i="${i}">${part}<rect class="ct-sec" x="${a}" y="${TOP}" width="${b - a}" height="${STRIP}" rx="${Math.min(4, (b - a) / 4)}"/>`
        + `<rect class="ct-way" x="${a}" y="${TOP + STRIP + 3}" width="${b - a}" height="6"/>`
        + (n <= NUMBERED ? `<text x="${m}" y="${TOP + 27}">${i + 1}</text>` : '') + '</g>';
    }
    pic.innerHTML = BODY[sort] + s;
  }
  // A tap on a section does what its button under the map does.
  pic.addEventListener('pointerdown', e => {
    const g = e.target.closest('g');
    if (!g || !usable() || zoneLayout() || +g.dataset.i >= tick.sections.length || pic.querySelectorAll('g').length > NUMBERED) return;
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
  const says = text => tr('Terminal: {value}', { value: text });

  function render() {
    const t = now();
    navBtn.style.display = t ? '' : 'none';
    if (!isOpen()) return;
    if (!t) { setOpen(false); return; }
    const sort = sortOf(t), unit = rateUnit(sort), mass = sort === 'spray' ? 'l' : 'kg', op = tick && tick.op;
    const program = tick && tick.sections || [], told = t.sections > 0, n = Math.min(64, t.sections || program.length || 1);
    put($('ct-name'), t.name || I18n.text(tr('Implement terminal')));
    put($('ct-state'), t.answers ? '' : I18n.text(tr('not answering')));
    $('ct-dot').className = 'vt-dot ' + (t.answers ? 'ok' : 'bad');
    card.classList.toggle('silent', !t.answers);

    draw(sort, n);
    let wide = 0;
    const spans = scene && scene.toolSections || [];
    pic.querySelectorAll('g').forEach((g, i) => {
      const on = told ? t.reported[i] : [1, 2, 3].includes(program[i]);
      g.classList.toggle('on', !!on);
      g.classList.toggle('guess', !told);
      g.querySelector('.ct-way').style.fill = SECTION_COLORS[program[i]] || 'transparent';
      if (on && spans[i]) wide += spans[i].right - spans[i].left;
    });

    // The rate: as it is set there; ordered here and not said there yet, in yellow.
    const takes = t.rate >= 0, ordered = want !== null ? want : t.rateOrdered >= 0 ? t.rateOrdered : null;
    card.classList.toggle('norate', !takes);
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
    tile('ct-amount', t.spread >= 0 ? '\u2248 ' + fmtUnit(t.spread, mass, 0) : null);

    const mine = iHoldControl, field = usable();
    for (const id of ['ct-up', 'ct-down', 'ct-type']) $(id).classList.toggle('off', !mine || !t.answers);
    for (const id of ['ct-auto', 'ct-hand', 'ct-stop']) $(id).classList.toggle('off', !field);
    for (const id of ['ct-up-u', 'ct-down-u']) put($(id), unitLabel(unit));
    $('ct-auto').classList.toggle('on', !!(op && op.sectionAuto));
    $('ct-hand').classList.toggle('on', !!(op && op.sectionManual));
    fit();
  }

  return { render, open: () => setOpen(true), rateUnit: () => now() ? rateUnit(sortOf(now())) : 'kgha' };
})();
