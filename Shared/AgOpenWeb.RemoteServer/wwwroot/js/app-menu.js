// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The application menu: settings and tools, language, About, bug report.

// ---- File / Application Menu — settings/tools launcher. Reads ride the AppInfo
// frame + config/status; writes are config.set (App Settings) + app.* (language/reset/
// hotkeys/bug-report). Sub-panels are chain panels (replace the menu; Back reopens it).
document.getElementById('ln-filemenu').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const anyOpen = ['filemenu', 'appsettings', 'language', 'viewsettings', 'logviewer', 'hotkeys', 'help', 'progupdate', 'about', 'bugreport'].some(id => document.getElementById(id).classList.contains('open'));
  if (anyOpen) lnCloseAll(); else lnOpen('filemenu', 'ln-filemenu');
});
for (const b of document.querySelectorAll('.fm-back'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('filemenu', 'ln-filemenu'); });
document.getElementById('fm-language').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('language', 'ln-filemenu', renderLanguage); });
document.getElementById('fm-reset').addEventListener('pointerdown', e => { e.stopPropagation(); showConfirm(tr('Reset All Settings'), tr('Reset all settings to their defaults? This cannot be undone.'), () => transport.send('app.resetSettings')); });
document.getElementById('fm-appsettings').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('appsettings', 'ln-filemenu', renderAppSettings); });
document.getElementById('fm-viewsettings').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('viewsettings', 'ln-filemenu', renderViewSettings); });
document.getElementById('fm-logviewer').addEventListener('pointerdown', e => { e.stopPropagation(); logViewerParent = 'filemenu'; lnOpen('logviewer', 'ln-filemenu', renderLogViewer); });
document.getElementById('fm-hotkeys').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('hotkeys', 'ln-filemenu', renderHotkeys); });
document.getElementById('fm-simulator').addEventListener('pointerdown', e => { e.stopPropagation(); transport.send('sim.togglePanel'); lnCloseAll(); });
document.getElementById('fm-help').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('help', 'ln-filemenu'); });
document.getElementById('fm-about').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('about', 'ln-filemenu', renderAbout); });
document.getElementById('fm-bugreport').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('bugreport', 'ln-filemenu', renderBugReport); });

// (the host names its folders in English: marked here for the translation)
[tr('Settings'), tr('Fields'), tr('Vehicle profiles'), tr('NTRIP Profiles'), tr('Recordings of the drives')];

// App Settings: units (status) + device toggles (config.display) + app directories (appInfo).
function renderAppSettings() {
  const metric = isMetric();
  document.getElementById('as-metric').classList.toggle('active', metric);
  document.getElementById('as-imperial').classList.toggle('active', !metric);
  const d = config && config.display;
  if (d) for (const b of document.querySelectorAll('#appsettings .as-tgl')) b.classList.toggle('active', !!d[b.dataset.key.split('.')[1]]);
  const dl = document.getElementById('as-dirs'); dl.innerHTML = '';
  for (const dir of (appInfo ? appInfo.directories : [])) {
    const row = document.createElement('div'); row.className = 'as-dir';
    row.innerHTML = '<div class="as-dirname"></div><div class="as-dirpath"></div>';
    row.querySelector('.as-dirname').textContent = dir.exists ? I18n.text(dir.name) : tr('{name} (missing)', { name: I18n.text(dir.name) });
    row.querySelector('.as-dirpath').textContent = dir.path;
    dl.appendChild(row);
  }
}
for (const b of document.querySelectorAll('#appsettings .ln-segbtn[data-units]'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); transport.send('config.set|units:' + b.dataset.units); });
for (const b of document.querySelectorAll('#appsettings .as-tgl'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend(b.dataset.key, b.classList.contains('active') ? '0' : '1'); });

// Language picker
function renderLanguage() {
  const list = document.getElementById('lang-list'); list.innerHTML = '';
  const cur = appInfo ? appInfo.currentLanguage : 'en';
  for (const l of (appInfo ? appInfo.languages : [])) {
    const b = document.createElement('button'); b.className = 'lang-btn' + (l.code === cur ? ' active' : ''); b.textContent = l.name;
    b.addEventListener('pointerdown', e => { e.stopPropagation(); transport.send('app.setLanguage|' + l.code); });
    list.appendChild(b);
  }
}

// View All Settings — read-only tree rendered from the config frame the client already has.
function renderViewSettings() {
  const box = document.getElementById('vs-tree'); box.innerHTML = '';
  if (!config) { box.textContent = tr('Loading…'); return; }
  const groups = { Vehicle: config.vehicle, GPS: config.gps, Roll: config.roll, Tool: config.tool, 'U-Turn': config.uturn, Tram: config.tram, Machine: config.machine, Display: config.display, AutoSteer: config.autosteer };
  for (const name in groups) {
    const obj = groups[name]; if (!obj) continue;
    const sec = document.createElement('div'); sec.className = 'vs-section';
    const h = document.createElement('div'); h.className = 'vs-group'; h.textContent = name; sec.appendChild(h);
    // Nested objects and arrays (sections, pins, …) are flattened into path keys
    // ("Sections[0] · Width"); a list of plain values stays on one row (#112).
    const addRow = (k, v) => {
      const r = document.createElement('div'); r.className = 'vs-row';
      r.innerHTML = '<span class="vs-k"></span><span class="vs-v"></span>';
      r.querySelector('.vs-k').textContent = k; r.querySelector('.vs-v').textContent = v === true ? tr('Yes') : v === false ? tr('No') : String(v);
      sec.appendChild(r);
    };
    const walk = (prefix, v) => {
      if (v === null || typeof v !== 'object') { addRow(prefix, v); return; }
      if (Array.isArray(v)) {
        if (v.every(x => x === null || typeof x !== 'object')) { addRow(prefix, v.join(', ')); return; }
        v.forEach((x, i) => walk(prefix + '[' + i + ']', x));
        return;
      }
      for (const k in v) walk(prefix ? prefix + ' · ' + I18n.text(settingName(k)) : settingName(k), v[k]);
    };
    walk('', obj);
    box.appendChild(sec);
  }
}

// Log Viewer — filter + list (from AppInfo).
let logFilter = 0;
const LOG_LVL = ['Trace', 'Debug', 'Info', 'Warn', 'Error', 'Crit'];
function renderLogViewer() {
  const list = document.getElementById('log-list'); list.innerHTML = '';
  for (const e of (appInfo ? appInfo.logs : [])) {
    if (e.level < logFilter) continue;
    const r = document.createElement('div'); r.className = 'log-row lvl' + e.level;
    r.innerHTML = '<span class="log-t"></span><span class="log-l"></span><span class="log-m"></span>';
    r.querySelector('.log-t').textContent = e.time;
    r.querySelector('.log-l').textContent = LOG_LVL[e.level] || '';
    r.querySelector('.log-m').textContent = e.message;
    list.appendChild(r);
  }
  list.scrollTop = list.scrollHeight;
}
for (const b of document.querySelectorAll('#logviewer .log-filt'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); logFilter = parseInt(b.dataset.lvl); for (const x of document.querySelectorAll('#logviewer .log-filt')) x.classList.toggle('active', x === b); renderLogViewer(); });

// Hotkeys — list + click-to-capture. The host sends each action's name in English: naming them
// here puts them among the strings to translate, and i18n.js translates the text as shown.
const HK_NAMES = [tr('Auto Steer'), tr('Cycle Lines'), tr('Field Menu'), tr('Flag'), tr('Manual Section'),
  tr('Auto Section'), tr('Snap Pivot'), tr('Nudge Left'), tr('Nudge Right'), tr('Vehicle Settings'), tr('Steer Wizard')];
let hkCapture = null;
function renderHotkeys() {
  const list = document.getElementById('hk-list'); list.innerHTML = '';
  for (const hk of (appInfo ? appInfo.hotkeys : [])) {
    const r = document.createElement('div'); r.className = 'hk-row';
    r.innerHTML = '<span class="hk-label"></span><button class="hk-key"></button>';
    const section = /^Section ?(\d+)$/.exec(hk.label);
    r.querySelector('.hk-label').textContent = section ? tr('Section {n}', { n: section[1] }) : HK_NAMES.find(n => n === hk.label) || hk.label;
    const kb = r.querySelector('.hk-key');
    kb.textContent = hkCapture === hk.action ? tr('Press a key…') : (hk.key || '—');
    if (hkCapture === hk.action) kb.classList.add('capturing');
    kb.addEventListener('pointerdown', ev => { ev.stopPropagation(); hkCapture = hk.action; renderHotkeys(); });
    list.appendChild(r);
  }
}
window.addEventListener('keydown', e => {
  if (!hkCapture || !document.getElementById('hotkeys').classList.contains('open')) return;
  e.preventDefault();
  if (e.key === 'Escape') { hkCapture = null; renderHotkeys(); return; } // cancel, don't bind Escape (#111)
  const key = e.key.length === 1 ? e.key.toUpperCase() : e.key;
  transport.send('app.setHotkey|' + hkCapture + ':' + key);
  hkCapture = null;
});
document.getElementById('hk-reset').addEventListener('pointerdown', e => { e.stopPropagation(); showConfirm(tr('Reset Hotkeys'), tr('Reset all hotkeys to their defaults?'), () => transport.send('app.resetHotkeys')); });

// Help — external links open in a new tab.
// External links. Inside the desktop launcher (Photino) window.open can't leave the web view,
// so the page asks its host to open the system browser over Photino's message channel.
function openExternal(url) {
  if (window.external && typeof window.external.sendMessage === 'function') window.external.sendMessage('open|' + url);
  else window.open(url, '_blank');
}
for (const b of document.querySelectorAll('.help-link'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); openExternal(b.dataset.url); });

// About
function renderAbout() {
  document.getElementById('ab-version').textContent = appInfo ? tr('Version {version}', { version: appInfo.version }) : '';
  document.getElementById('ab-git').textContent = appInfo ? appInfo.gitHash : '';
}

// Bug Report
// The report is a zip on the host. Download fetches it through the system browser, which saves
// it to this device's Downloads: inside an app shell the web view itself can't save a file.
let brFile = null;
function renderBugReport() {
  const s = appInfo ? (appInfo.bugReportStatus || '') : '';
  document.getElementById('br-status').textContent = s.startsWith('Saved: ') ? '✓ ' + s.slice(7)
    : s.startsWith('Error: ') ? tr('Error: {0}', { 0: s.slice(7) }) : s && tr(s);
  const m = /(bugreport_[^\/\\]+\.zip)$/.exec(s);
  brFile = m ? m[1] : null;
  document.getElementById('br-download').style.display = brFile ? '' : 'none';
  brUpdate();
}
// The report goes to the program's own page on GitHub as an issue, which anybody can read. The program sends nothing: it opens
// the form there filled in, on this device or, by the QR code, on a phone, and the operator sends it in their own name. Into
// it go the title, the description and what brDetails says; no name, no place, no field: those are in the dump, which stays here.
const BR_ISSUES = 'https://github.com/trueAnonymous808/AgOpenWeb/issues/new?template=bug_report.yml';
const BR_MIN_TITLE = 15, BR_MIN_DESC = 40;    // enough to act on
const BR_MOST_URL = 4500;                     // GitHub takes some 8000, and codes it once more when it asks for the login first
const brOne = id => document.getElementById(id).value.replace(/\s+/g, ' ').trim();
const brChars = s => [...s].length;
function brMissing() {
  const t = BR_MIN_TITLE - brChars(brOne('br-title'));
  if (t > 0) return tr('Title: {n} more characters', { n: t });
  const d = BR_MIN_DESC - brChars(document.getElementById('br-desc').value.trim());
  if (d > 0) return tr('Description: {n} more characters', { n: d });
  return '';
}
// The program and the machine, in English for whoever reads it there.
function brDetails() {
  const c = config, lines = [];
  if (appInfo) lines.push('Program: ' + appInfo.version + (appInfo.gitHash ? ' (' + appInfo.gitHash + ')' : ''), 'System: ' + appInfo.system, 'Language: ' + appInfo.currentLanguage);
  lines.push('Screen: ' + innerWidth + ' x ' + innerHeight + (/Android|iPhone|iPad/.test(navigator.userAgent) ? ', phone or tablet' : ''));
  if (c) {
    const v = c.vehicle, t = c.tool, a = c.autosteer, m = x => +(x || 0).toFixed(2) + ' m';
    lines.push('Machine: ' + (['tractor', 'harvester', 'articulated tractor'][v.type] || v.type) + ', wheelbase ' + m(v.wheelbase)
        + ', antenna ' + m(v.antennaPivot) + ' ahead, ' + m(v.antennaHeight) + ' high, ' + m(v.antennaOffset) + ' aside',
      'Implement: ' + m(t.totalWidth) + ', ' + (t.isSectionsNotZones ? t.numSections + ' sections' : t.zones + ' zones') + ', offset ' + m(t.offset),
      'Steering: ' + (['Pure Pursuit', 'Stanley', 'MPC', 'LQR', 'Hybrid', 'iLQR', 'Automatic'][a.steerMethod] || a.steerMethod)
        + (a.autoTune ? ', automatic tuning' : '') + ', gain ' + a.proportionalGain + ', PWM ' + a.minPwm + ' to ' + a.maxPwm
        + ', counts per degree ' + +a.countsPerDegree.toFixed(1),
      'U-turn: radius ' + m(c.uturn.radius) + ', distance from boundary ' + m(c.uturn.distanceFromBoundary));
  }
  return lines.join('\n');
}
// The form's address, filled in, no longer than given: the description is cut where it does not fit, and then says so.
function brUrl(most) {
  const part = (name, text) => '&' + name + '=' + encodeURIComponent(text);
  const head = BR_ISSUES + part('title', [...brOne('br-title')].slice(0, 120).join('')) + part('details', brDetails());
  const all = [...document.getElementById('br-desc').value.trim()];
  const url = n => head + part('description', n < all.length ? all.slice(0, n).join('') + ' [...]' : all.join(''));
  let n = all.length;
  if (url(n).length > most) {
    let low = 0; while (low < n - 1) { const mid = (low + n) >> 1; if (url(mid).length <= most) low = mid; else n = mid; }
    n = low;
  }
  return { url: url(n), whole: n === all.length };
}
let brQrTimer = 0, brQrOf = null;
function brUpdate() {
  const need = brMissing(), box = document.getElementById('br-qrbox');
  document.getElementById('br-need').textContent = need;
  document.getElementById('br-github').disabled = !!need;
  box.style.display = need ? 'none' : '';
  if (need) return;
  const { url, whole } = brUrl(QR_MOST_BYTES);
  document.getElementById('br-qrcut').style.display = whole ? 'none' : '';
  if (url === brQrOf) return;
  clearTimeout(brQrTimer);
  brQrTimer = setTimeout(() => { brQrOf = url; box.classList.toggle('none', !drawQr(document.getElementById('br-qr'), url)); }, 250);   // not at each letter
}
for (const id of ['br-title', 'br-desc']) document.getElementById(id).addEventListener('input', brUpdate);
document.getElementById('br-github').addEventListener('click', e => {
  e.stopPropagation();
  if (!brMissing()) openExternal(brUrl(BR_MOST_URL).url);
});
document.getElementById('br-docs').addEventListener('pointerdown', e => {
  e.stopPropagation();
  openExternal('https://docs.agopenweb.org/');
});
document.getElementById('br-download').addEventListener('pointerdown', e => {
  e.stopPropagation();
  if (brFile) openExternal(location.origin + '/bugreports/' + encodeURIComponent(brFile));
});
document.getElementById('br-submit').addEventListener('pointerdown', e => {
  e.stopPropagation();
  // No title needed: the point is to capture the moment. The host names it "untitled".
  const t = document.getElementById('br-title').value.trim();
  document.getElementById('br-status').textContent = tr('Creating bug report…');
  sendClientDiag(); // this browser's GPU and frame rate as they are now, into the dump
  transport.send('app.bugReport|' + t + '\t' + document.getElementById('br-desc').value);
});
