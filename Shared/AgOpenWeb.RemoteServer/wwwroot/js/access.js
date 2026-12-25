// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// What this screen may do: watch, or operate beside the screen in control (a phone).

// The screen in control keeps the seat, and with it the deadman: a phone with full access may go
// into a pocket and nothing stops. The host lets one in after a tap on a screen that may operate,
// and knows it again by the key kept here (ControlAuthority.cs).
const Access = (() => {
  const $ = id => document.getElementById(id);
  const read = k => { try { return localStorage.getItem(k); } catch (_) { return null; } };
  const keep = (k, v) => { try { if (v) localStorage.setItem(k, v); else localStorage.removeItem(k); } catch (_) {} };
  let way = read('access.way');           // 'watch' or 'full' as chosen here; else the host decides
  let key = read('access.key');
  if (!/^[0-9a-f]{32}$/.test(key || '')) {  // (randomUUID needs https, which a cab's network has not)
    key = [...crypto.getRandomValues(new Uint8Array(16))].map(b => b.toString(16).padStart(2, '0')).join('');
    keep('access.key', key);
  }
  const ua = navigator.userAgent;
  const kind = /iPhone|iPod|Android.*Mobi/i.test(ua) ? 'Phone'
    : /iPad|Android/i.test(ua) || (/Mac/.test(ua) && navigator.maxTouchPoints > 1) ? 'Tablet' : 'Computer';
  const nameOf = n => n === 'Phone' ? tr('Phone', {}) : n === 'Tablet' ? tr('Tablet', {}) : n === 'Computer' ? tr('Computer', {}) : tr('Screen', {});
  const send = cmd => transport.send(cmd);
  const choose = w => { way = w; keep('access.way', w); };
  let wasAsking = false, wasHolder = '';

  function introduce() {
    send('control.me|' + key + '|' + kind);
    if (way === 'full') send('control.ask|' + kind);
  }
  // A new link: who this is, or that it only watches (the first screen gets the seat by itself).
  function hello() { if (way === 'watch') send('control.watch'); else introduce(); }

  function full() {
    if (iHoldControl) return;
    choose('full'); introduce(); claimSeatIfFree(); render();
  }
  function watch() {
    const go = () => { choose('watch'); send('control.watch'); render(); };
    // The seat given up is the failsafe: say so first.
    if (iAmHolder) { close(); showConfirm(tr('Observer'), tr('AutoSteer and the sections turn off, and another screen may take control. Go on?'), go); }
    else go();
  }

  // The host said who may do what. could: this screen might operate until now.
  function changed(could) {
    const asking = lastControl.asking.some(a => a.id === myClientId);
    if (lastControl.held && !iHoldControl && connState === 'connected') {
      if (could && way !== 'watch') send('control.me|' + key + '|' + kind); // away for a moment: the place is asked back
      // Turned down, or taken back: not asked again by itself.
      if (way !== 'watch' && ((wasAsking && !asking) || (could && wasHolder === lastControl.holderId))) {
        choose(null);
        showToast(tr('This screen only watches: the screen in control did not give it full access'));
      }
    }
    wasHolder = lastControl.holderId;
    if (wasAsking && iHoldControl && !iAmHolder) { showToast(tr('This screen now has full access')); close(); }
    wasAsking = asking;
    render(); renderAsk();
  }

  function render() {
    if ($('access').hidden) return;
    const asking = lastControl.asking.some(a => a.id === myClientId);
    for (const b of document.querySelectorAll('.ax-way')) b.classList.toggle('active', (b.dataset.way === 'full') === iHoldControl);
    $('ax-state').textContent = asking ? tr('Waiting: tap Allow on the screen in control')
      : iAmHolder ? tr('This screen is in control') : '';
    const list = $('ax-others');
    list.textContent = '';
    if (iHoldControl) for (const f of lastControl.full) {
      if (f.id === myClientId) continue;
      const row = document.createElement('div'), b = document.createElement('button');
      row.className = 'ax-row'; b.className = 'dlg-btn dlg-cancel';
      row.textContent = nameOf(f.name) + ' – ' + tr('Full access', {});
      b.textContent = tr('Take back');
      b.addEventListener('click', () => send('control.refuse|' + f.id));
      row.append(b); list.append(row);
    }
  }
  function renderAsk() {
    const a = iHoldControl && lastControl.asking[0];
    $('axask').hidden = !a;
    if (!a) return;
    $('axask').dataset.id = a.id;
    $('axask-text').textContent = tr('{name} asks for full access: it could steer and switch the sections', { name: nameOf(a.name) });
  }
  function open() { $('access').hidden = false; render(); }
  function close() { $('access').hidden = true; }

  for (const id of ['access', 'axask', 'sb-role']) $(id).addEventListener('pointerdown', e => e.stopPropagation());
  $('sb-role').addEventListener('click', e => { e.stopPropagation(); open(); });
  $('access').addEventListener('click', e => { if (e.target === e.currentTarget) close(); });
  $('ax-close').addEventListener('click', close);
  for (const b of document.querySelectorAll('.ax-way')) b.addEventListener('click', () => (b.dataset.way === 'full' ? full : watch)());
  $('axask-yes').addEventListener('click', () => send('control.allow|' + $('axask').dataset.id));
  $('axask-no').addEventListener('click', () => send('control.refuse|' + $('axask').dataset.id));
  return { hello, changed, open, get watches() { return way === 'watch'; } };
})();
