// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Fields, vehicles and tools to a USB stick in the host computer and back (StickTransfer on the host, over POST /stick/…).
// What is here already is never written over: a field stays as it is, a vehicle or tool with other settings comes beside it.

const Stick = (() => {
  const $ = id => document.getElementById(id), T = I18n.text;
  const KINDS = { Fields: tr('Fields'), Vehicles: tr('Vehicles'), Tools: tr('Implements') };
  let way = 'to', list = null, busy = false;
  const chosen = new Set();      // "kind/name" of the list on the screen

  async function ask(what, query, body) {
    const q = new URLSearchParams({ client: myClientId || '', ...query });
    try {
      const r = await fetch('/stick/' + what + '?' + q, { method: 'POST', body });
      if (r.ok) return await r.json();
      say(r.status === 403 ? tr('View only: another screen has control') : r.status === 409 ? tr('The stick is in use: try again') : tr('Could not read or write the stick'));
    } catch { say(tr('Could not read or write the stick')); }
    return null;
  }
  const say = text => { $('stk-status').textContent = text; };
  const source = () => way === 'from' && list && list.sources && list.sources.find(s => s.id === $('stk-source').value);
  const items = () => !list ? [] : way === 'to' ? list.here : (source() || { items: [] }).items;
  const key = i => i.kind + '/' + i.name;
  const size = bytes => bytes < 1e6 ? Math.max(1, Math.round(bytes / 1e3)) + ' kB' : (bytes / 1e6).toFixed(bytes < 1e7 ? 1 : 0) + ' MB';

  async function look(keep) {
    if (busy) return;
    busy = true; show(); if (!keep) say(tr('Looking for a stick…'));
    const reply = await ask('list', { drive: $('stk-drive').value });
    busy = false; list = reply;
    if (reply) {
      const drive = $('stk-drive'), from = $('stk-source'), old = from.value;
      drive.replaceChildren(...reply.drives.map(d => new Option(d.label + ' · ' + size(d.free), d.path)));
      drive.value = reply.drive || '';
      from.replaceChildren(...(reply.sources || []).map(s => new Option(title(s), s.id)));
      from.value = (reply.sources || []).some(s => s.id === old) ? old : reply.sources && reply.sources.length ? reply.sources[0].id : '';
      if (!reply.drive) say('');
      else if (way === 'from' && !reply.sources.length) say(tr('Nothing on the stick that can be copied'));
      else if (!keep) say('');
    }
    chosen.clear(); show();
  }
  // An export by its time, a copied folder by its name.
  const title = s => (/_(\d{4}-\d\d-\d\d)_(\d\d)-(\d\d)/.exec(s.id) || []).slice(1).join(' ').replace(/ (\d\d)$/, ':$1') || s.id || T(tr('The stick itself'));

  function show() {
    for (const b of document.querySelectorAll('#stick .cfg-tab')) b.classList.toggle('active', b.dataset.way === way);
    const none = !!list && !list.drive && !busy;
    $('stk-none').hidden = !none; $('stk-lists').hidden = !list || none; $('stk-copy').hidden = !list || none;
    $('stk-drive').hidden = !list || list.drives.length < 2;
    $('stk-source').hidden = way === 'to' || !list || !list.sources || !list.sources.length;
    $('stk-lists').replaceChildren(...Object.keys(KINDS).map(kind => {
      const col = document.createElement('div'), all = document.createElement('button'), box = document.createElement('div');
      const mine = items().filter(i => i.kind === kind), free = mine.filter(i => way === 'to' || !i.here);
      all.className = 'stk-all'; all.textContent = T(KINDS[kind]) + ' (' + mine.length + ')'; all.setAttribute('translate', 'no');
      all.onclick = () => { const add = free.some(i => !chosen.has(key(i))); for (const i of free) add ? chosen.add(key(i)) : chosen.delete(key(i)); show(); };
      box.className = 'stk-list';
      for (const i of mine) {
        const row = document.createElement('label'), tick = document.createElement('input'), name = document.createElement('span'), more = document.createElement('small');
        tick.type = 'checkbox'; tick.checked = chosen.has(key(i)); tick.disabled = busy || !free.includes(i);
        tick.onchange = () => { tick.checked ? chosen.add(key(i)) : chosen.delete(key(i)); button(); };
        name.textContent = i.name; name.setAttribute('translate', 'no');
        more.textContent = free.includes(i) ? new Date(i.time).toLocaleDateString(I18n.language) + ' · ' + size(i.bytes) : tr('already here');
        row.classList.toggle('off', tick.disabled); row.append(tick, name, more); box.append(row);
      }
      col.append(all, box); return col;
    }));
    button();
  }
  const button = () => { $('stk-copy').disabled = busy || !chosen.size || !list || !list.drive; };

  async function copy() {
    const wanted = items().filter(i => chosen.has(key(i))).map(({ kind, name }) => ({ kind, name }));
    if (busy || !wanted.length) return;
    const s = source();
    busy = true; show(); say(tr('Copying… do not pull out the stick'));
    const r = await ask('copy', { way, drive: list.drive, source: s ? s.id : '' }, JSON.stringify(wanted));
    busy = false;
    if (!r) { show(); return; }
    const why = { 'no-stick': tr('The stick is not there any more'), 'stick-full': tr('There is not enough room on the stick'), error: tr('Could not read or write the stick') };
    // "Fendt" here with other settings: the one that came is "Fendt (2)", and that has to be said.
    const renamed = r.done.filter(n => !wanted.some(w => w.name === n));
    say([r.problem && T(why[r.problem]), r.done.length && tr('Copied: {n}', { n: r.done.length }), renamed.length && tr('Came with a new name: {names}', { names: renamed.join(', ') }),
      r.bad.length && tr('Could not be copied: {names}', { names: r.bad.join(', ') }), way === 'to' && !r.problem && T(tr('The stick can be pulled out.'))].filter(Boolean).join('  '));
    look(true);
  }

  function open(e) { e.stopPropagation(); $('stk-status').textContent = ''; way = e.currentTarget.dataset.way || 'to'; lnOpen('stick', '', () => look()); }
  for (const b of document.querySelectorAll('.stk-open')) b.addEventListener('pointerdown', open);
  for (const b of document.querySelectorAll('#stick .cfg-tab')) b.addEventListener('pointerdown', e => { e.stopPropagation(); if (busy || way === b.dataset.way) return; way = b.dataset.way; look(); });
  $('stk-again').addEventListener('pointerdown', e => { e.stopPropagation(); look(); });
  $('stk-copy').addEventListener('pointerdown', e => { e.stopPropagation(); if (!$('stk-copy').disabled) copy(); });
  $('stk-drive').onchange = () => look();
  $('stk-source').onchange = () => { chosen.clear(); show(); };
  return { look };
})();
