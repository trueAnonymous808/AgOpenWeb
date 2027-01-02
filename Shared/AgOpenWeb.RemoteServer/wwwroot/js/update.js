// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The program's own update (Help > Check for Updates). The host does the work (ProgramUpdate); the new version is put in
// place when the program is started the next time, never while it works.

(() => {
  const $ = id => document.getElementById(id), T = I18n.text;
  const STATE = { checking: tr('Looking for a new version...'), downloading: tr('Downloading...'), unpacking: tr('Unpacking...') };
  const ERRORS = [tr('No answer from the internet'), tr('The download is damaged: nothing was changed'), tr('No update package on a USB stick'),
    tr('This is not a package of this program'), tr('The package is not newer than this program')];
  const put = (el, text) => { if (el.textContent !== text) el.textContent = text; };
  let looking = false, wasReady = null;

  async function look() {
    const s = await AgIo.ask('upd.look');
    if (!s) return;
    const busy = !!s.state, may = iHoldControl && !busy;
    $('pu-here').textContent = s.version;
    $('pu-new').textContent = s.newest || '–';
    $('pu-bar').style.width = Math.round((s.state === 'downloading' ? s.progress : 0) * 100) + '%';
    $('pu-state').textContent = busy ? T(STATE[s.state])
      : s.error ? (ERRORS.includes(s.error) ? T(s.error) : s.error)
      : s.ready ? tr('Version {version} is ready: it is put in place when the program is closed and started again.', { version: s.ready })
      : !s.can ? T(tr('This program is not updated from here: its system or installer does it.'))
      : s.newest ? T(s.isNewer ? tr('There is a newer version.') : tr('This is the newest version.')) : '';
    $('pu-check').disabled = !may;
    $('pu-get').hidden = !s.can || !s.isNewer || s.ready === s.newest; $('pu-get').disabled = !may;
    $('pu-stick').hidden = !s.can; $('pu-stick').disabled = !may;
    // The version before is kept on this computer: no internet is needed to go back to it.
    $('pu-back').hidden = !s.before || !!s.ready; $('pu-back').disabled = !may;
    put($('pu-back'), s.before ? tr('Back to version {version}', { version: s.before }) : '');
    $('pu-drop').hidden = !s.ready; $('pu-drop').disabled = !may;
    $('pu-notes').hidden = !s.notes || !s.isNewer;
    if ($('pu-notes').textContent !== (s.notes || '')) $('pu-notes').textContent = s.notes || '';
    if (s.ready && wasReady === '') showToast(tr('Version {version} is ready: it is put in place when the program is closed and started again.', { version: s.ready }));
    wasReady = s.ready || '';
  }
  for (const [id, what] of [['pu-check', 'upd.check'], ['pu-get', 'upd.get'], ['pu-stick', 'upd.stick'], ['pu-back', 'upd.back'], ['pu-drop', 'upd.drop']])
    $(id).addEventListener('pointerdown', async e => { e.stopPropagation(); if (!$(id).disabled) { await AgIo.ask(what); look(); } });
  $('help-update').addEventListener('pointerdown', e => {
    e.stopPropagation();
    lnOpen('progupdate', 'ln-filemenu', look);
    if (iHoldControl) AgIo.ask('upd.check').then(look);
  });
  setInterval(async () => {
    if (looking || !$('progupdate').classList.contains('open')) return;
    looking = true;
    try { await look(); } finally { looking = false; }
  }, 500);
})();
