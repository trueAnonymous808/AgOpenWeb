// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Field Operations (fields and jobs), AgShare.

// ---- Field Operations — field/job lifecycle. The fields and the work done on them are two lists: Fields is the
// store of what was made here or brought in, Jobs what was started, shown as the field's name and the job's. On disk
// a job stays in its field's folder (jobs/<name>/).
// Reads ride the FieldOps frame; writes are field.* commands (host-driven via the real
// StartWorkSessionDialogViewModel); deletes confirm client-side.
const JOB_STATUS = [tr('In progress'), tr('Done'), tr('Abandoned')];
let fjSelField = null;

// Field Operations fly-out: status pill + Close gating from the live scene/status.
function renderFieldOps() {
  const has = !!(scene && scene.hasField);
  const pill = document.getElementById('fo-current');
  if (has) {
    const fld = (scene && scene.fieldName) || '—';
    const job = statusBar && statusBar.jobName;
    pill.textContent = tr('Current: {name}', { name: fld + (job ? ' / ' + job : '') });
    pill.style.display = 'block';
  } else pill.style.display = 'none';
  document.getElementById('fo-close').classList.toggle('disabled', !has);
  document.getElementById('fo-roadnav').classList.toggle('disabled', has);
  document.getElementById('fo-easydrive').classList.toggle('disabled', has); // no field open, as in AgOpenGPS
}
document.getElementById('fo-fields').addEventListener('pointerdown', e => { e.stopPropagation(); openFieldsAndJobs(); });
document.getElementById('fo-resumelast').addEventListener('pointerdown', e => { e.stopPropagation(); transport.send('field.resumeLast'); lnCloseAll(); });
document.getElementById('fo-resumejob').addEventListener('pointerdown', e => { e.stopPropagation(); openJobs(); });
// Drive In (AgOpenGPS FormJob "In Field"): one field within 0.5 km opens directly;
// 2+ come back as a Drive Pick frame (#109). The host broadcasts it, so only the
// browser that just pressed Drive In shows the list.
let driveInPressedAt = -1e9;
document.getElementById('fo-drivein').addEventListener('pointerdown', e => {
  e.stopPropagation(); driveInPressedAt = performance.now(); transport.send('field.driveIn'); lnCloseAll();
});
function showDrivePick(fields) {
  if (performance.now() - driveInPressedAt > 5000) return; // someone else's Drive In
  driveInPressedAt = -1e9;
  const list = document.getElementById('dp-list'); list.innerHTML = '';
  for (const f of fields) {
    const row = document.createElement('div');
    row.className = 'dp-row';
    // A field's name is the operator's words: never translated (translate="no", Docs/TRANSLATIONS.md).
    row.innerHTML = '<span class="dp-name" translate="no"></span><span class="dp-num"></span><span class="dp-num"></span>';
    row.querySelector('.dp-name').textContent = f.name;
    const nums = row.querySelectorAll('.dp-num');
    nums[0].textContent = fmtUnit(f.distanceKm * 1000, 'm', 0);
    nums[1].textContent = fmtUnit(f.areaHa, 'ha', 1);
    row.addEventListener('pointerdown', ev => {
      ev.preventDefault(); ev.stopPropagation();
      transport.send('field.driveInOpen|' + f.name); closeDialog();
    });
    list.appendChild(row);
  }
  openDialog('dlg-drivepick');
}
document.getElementById('dp-cancel').addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); closeDialog(); });
document.getElementById('fo-close').addEventListener('pointerdown', e => { e.stopPropagation(); if (scene && scene.hasField) closeField(); });
function closeField() {
  const close = () => { transport.send('field.close'); lnCloseAll(); };
  if (fieldOps && fieldOps.easyDrive)
    showConfirm(tr('Easy Drive'), tr('Close Easy Drive? Its lines and coverage are not kept.'), close);
  else close();
}

// Easy Drive (AgOpenGPS FormEasyDrive): a width and a distance, and guidance with no field made.
document.getElementById('fo-easydrive').addEventListener('pointerdown', e => {
  e.stopPropagation();
  if (scene && scene.hasField) return;
  lnOpen('easydrive', 'ln-fieldops', () => {
    const w = document.getElementById('ed-width'), b = document.getElementById('ed-back-m');
    if (!w.value) writeUnitInput(w, 6);
    if (!b.value) writeUnitInput(b, 1);
  });
});
document.getElementById('ed-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
document.getElementById('ed-start').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const w = document.getElementById('ed-width'), b = document.getElementById('ed-back-m');
  const width = readUnitInput(w), back = readUnitInput(b);
  const bad = !(width >= 0.5 && width <= 100) ? w : !(back >= 0 && back <= 20) ? b : null;
  if (bad) { bad.focus(); return; }
  transport.send('field.easyDrive|' + width + '|' + back);
  lnCloseAll();
});

// The Fields panel.
function openFieldsAndJobs() {
  if (fieldOps && !fjSelField)
    fjSelField = fieldOps.activeField || (fieldOps.fields[0] && fieldOps.fields[0].name) || null;
  lnOpen('fieldsandjobs', 'ln-fieldops', renderFieldsAndJobs);
}
document.getElementById('fj-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
function renderFieldsAndJobs() {
  const fl = document.getElementById('fj-fieldlist'), all = fieldOps ? fieldOps.fields : [], find = document.getElementById('fj-find');
  find.hidden = all.length < 8;
  const want = find.hidden ? '' : plainName(find.value), at = fl.scrollTop;
  fl.innerHTML = all.length ? '' : '<div class="fj-empty">No fields yet.</div>';
  for (const f of all.filter(f => plainName(f.name).includes(want))) {
    const row = document.createElement('div');
    row.className = 'fj-frow' + (f.name === fjSelField ? ' sel' : '');
    row.innerHTML = '<span class="fj-fname" translate="no"></span><span class="fj-fnum"></span><span class="fj-fnum"></span>';
    row.querySelector('.fj-fname').textContent = f.name;
    const nums = row.querySelectorAll('.fj-fnum');
    nums[0].textContent = f.hasDistance ? fmtUnit(f.distanceKm, 'km', 1) : '';
    nums[1].textContent = f.areaHa > 0 ? fmtUnit(f.areaHa, 'ha', 1) : '';   // no boundary, no area
    row.addEventListener('pointerdown', ev => { ev.stopPropagation(); fjSelField = f.name; renderFieldsAndJobs(); });
    fl.appendChild(row);
  }
  fl.scrollTop = at;
  for (const id of ['fj-newjob', 'fj-openonly', 'fj-deletefield']) document.getElementById(id).disabled = !fjSelField;
}
// Found without its accents or capitals too.
const plainName = s => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim();
document.getElementById('fj-find').addEventListener('input', renderFieldsAndJobs);
function isoDate() { const d = new Date(), p = n => String(n).padStart(2, '0'); return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()); }
function isoTime() { const d = new Date(), p = n => String(n).padStart(2, '0'); return p(d.getHours()) + '-' + p(d.getMinutes()); }
// The work types the host starts with, in the operator's language; a job keeps them as the host names them.
const WORK_TYPES = { seeding: tr('Seeding'), spraying: tr('Spraying'), fertilizing: tr('Fertilizing'), cultivating: tr('Cultivating'), tillage: tr('Tillage'), harvesting: tr('Harvesting'), imported: tr('Imported') };
const workTypeName = w => WORK_TYPES[w] ? I18n.text(WORK_TYPES[w]) : w;
// A new job, from the Fields panel on the field chosen there, or from Jobs on the open or the nearest one.
let njFrom = null;
function openNewJob(field, from) {
  njFrom = from; njNamed = false;
  lnOpen('newjob', 'ln-fieldops', () => {
    const sel = document.getElementById('nj-field'), names = (fieldOps ? fieldOps.fields : []).map(f => f.name);
    fillSelect(sel, names);
    const at = [field, fieldOps && fieldOps.activeField].find(n => names.includes(n)) || names[0];
    if (at) sel.value = at;
    for (const id of ['fj-worktype', 'fj-notes']) document.getElementById(id).value = '';
    document.getElementById('nj-more').open = false;
    const box = document.getElementById('nj-types'); box.innerHTML = '';
    for (const w of (fieldOps ? fieldOps.workTypes : []).filter(w => w !== 'imported').slice(0, 9)) {
      const b = document.createElement('button');
      b.className = 'cfg-act nj-type'; b.dataset.type = w; b.textContent = workTypeName(w);
      b.addEventListener('pointerdown', ev => { ev.stopPropagation(); setWorkType(njType === w ? '' : w); });
      box.appendChild(b);
    }
    setWorkType('');
  });
}
// The type is part of the name until the operator writes one: "Seeding 2026-12-25".
let njNamed = false, njType = '';
function setWorkType(w) {
  document.getElementById('fj-worktype').value = '';
  njType = w; nameFromType();
}
function nameFromType() {
  const w = njType;
  for (const b of document.querySelectorAll('.nj-type')) b.classList.toggle('active', b.dataset.type === w);
  if (!njNamed) document.getElementById('fj-taskname').value = (w ? workTypeName(w) + ' ' : '') + isoDate();
  renderNewJobName();
}
document.getElementById('fj-worktype').addEventListener('input', e => { njType = e.target.value.trim(); nameFromType(); });
const jobLabel = (field, task) => field + ' – ' + task;
function renderNewJobName() {
  const field = document.getElementById('nj-field').value, task = document.getElementById('fj-taskname').value.trim();
  document.getElementById('nj-full').textContent = field ? jobLabel(field, task || isoDate()) : '';
  document.getElementById('fj-startjob').disabled = !field;
}
document.getElementById('nj-field').addEventListener('change', renderNewJobName);
document.getElementById('fj-taskname').addEventListener('input', e => { njNamed = !!e.target.value.trim(); renderNewJobName(); });
document.getElementById('nj-back').addEventListener('pointerdown', e => { e.stopPropagation(); (njFrom || openJobs)(); });
document.getElementById('fj-newjob').addEventListener('pointerdown', e => { e.stopPropagation(); if (fjSelField) openNewJob(fjSelField, openFieldsAndJobs); });
document.getElementById('rj-new').addEventListener('pointerdown', e => {
  e.stopPropagation();
  if (fieldOps && fieldOps.fields.length) openNewJob(null, openJobs);
  else showToast(tr('Make or bring in a field first'));
});
document.getElementById('fj-uselast').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const field = document.getElementById('nj-field').value, j = fieldOps && fieldOps.jobs.find(x => x.fieldName === field);
  if (j) document.getElementById('fj-notes').value = j.notes;
});
// Footer actions
document.getElementById('fj-openonly').addEventListener('pointerdown', e => { e.stopPropagation(); if (fjSelField) { transport.send('field.openOnly|' + fjSelField); lnCloseAll(); } });
document.getElementById('fj-deletefield').addEventListener('pointerdown', e => {
  e.stopPropagation(); if (!fjSelField) return;
  showConfirm(tr('Delete Field'), tr("Delete field '{name}' and all its jobs?", { name: fjSelField }), () => { transport.send('field.deleteField|' + fjSelField); fjSelField = null; });
});
document.getElementById('fj-startjob').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const field = document.getElementById('nj-field').value; if (!field) return;
  const wt = njType;
  const notes = document.getElementById('fj-notes').value;
  const task = document.getElementById('fj-taskname').value.trim();
  transport.send('field.startJob|' + [field, wt, notes, task].join('\t'));
  lnCloseAll();
});
// New Field chain panel (Creation column)
document.getElementById('fj-newfield').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('newfield', 'ln-fieldops', () => { document.getElementById('nf-name').value = ''; renderNewField(); }); });
document.getElementById('fj-fromexisting').addEventListener('pointerdown', e => { e.stopPropagation(); openFromExisting(); });
document.getElementById('fj-iso').addEventListener('pointerdown', e => { e.stopPropagation(); openImport('isoimport', 'iso-file', 'isoFiles'); });
document.getElementById('fj-kml').addEventListener('pointerdown', e => { e.stopPropagation(); openImport('kmlimport', 'kml-file', 'kmlFiles'); });
// Show the origin the field will be created at — the live GPS, or the host's
// no-fix fallback (40.7128, -74.0060) so the readout matches what gets written.
function renderNewField() {
  const hasFix = statusBar && (statusBar.lat || statusBar.lon);
  const lat = hasFix ? statusBar.lat : 40.7128, lon = hasFix ? statusBar.lon : -74.0060;
  document.getElementById('nf-pos').textContent = lat.toFixed(8) + ', ' + lon.toFixed(8);
  document.getElementById('nf-poshint').textContent = hasFix
    ? tr('The field is created at this position.')
    : tr('No GPS fix — a default origin will be used.');
}
// Create without a name did nothing and said nothing.
function fieldNameMissing(id) { showToast(tr('Enter a name for the field')); document.getElementById(id).focus(); }
document.getElementById('nf-back').addEventListener('pointerdown', e => { e.stopPropagation(); openFieldsAndJobs(); });
document.getElementById('nf-create').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const name = document.getElementById('nf-name').value.trim();
  if (!name) { fieldNameMissing('nf-name'); return; }
  transport.send('field.new|' + name);
  fjSelField = name;
  openFieldsAndJobs(); // back to the list; the new field appears once the frame updates
});

// Helper: fill a <select> with options from a string array (preserving the choice).
function fillSelect(sel, items) {
  const prev = sel.value;
  sel.innerHTML = '';
  // field and file names, the operator's words: never translated (translate="no")
  for (const it of items) { const o = document.createElement('option'); o.value = it; o.textContent = it; o.translate = false; sel.appendChild(o); }
  if (items.includes(prev)) sel.value = prev;
}
// The files of the Import folder: with none of them the window says where they go. The field gets the file's name till another is typed.
let importedName = '';
function fillImport(kind, files) {
  const none = !files || !files.length, $ = part => document.getElementById(kind + '-' + part);
  $('none').hidden = !none; $('form').hidden = none;
  fillSelect($('file'), files || []);
  nameFromFile(kind);
}
function nameFromFile(kind) {
  const box = document.getElementById(kind + '-name'), file = document.getElementById(kind + '-file').value;
  if (document.activeElement === box || (box.value && box.value !== importedName)) return;
  box.value = importedName = file.split(/[\\/]/).pop().replace(/\.(kml|kmz|xml|zip)$/i, '');
}
for (const kind of ['iso', 'kml']) document.getElementById(kind + '-file').addEventListener('change', () => nameFromFile(kind));

// From Existing — clone a field (source + new name + copy toggles).
document.getElementById('fe-back').addEventListener('pointerdown', e => { e.stopPropagation(); openFieldsAndJobs(); });
for (const b of document.querySelectorAll('#fromexisting .cfg-tgl'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); b.classList.toggle('active'); });
function openFromExisting() {
  lnOpen('fromexisting', 'ln-fieldops', () => {
    fillSelect(document.getElementById('fe-source'), (fieldOps ? fieldOps.fields : []).map(f => f.name));
    document.getElementById('fe-name').value = '';
    for (const b of document.querySelectorAll('#fromexisting .cfg-tgl')) b.classList.add('active'); // all copy on by default
  });
}
document.getElementById('fe-create').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const src = document.getElementById('fe-source').value;
  const name = document.getElementById('fe-name').value.trim();
  if (!src) return;
  if (!name) { fieldNameMissing('fe-name'); return; }
  const on = id => document.getElementById(id).classList.contains('active') ? '1' : '0';
  transport.send('field.fromExisting|' + [src, name, on('fe-flags'), on('fe-mapping'), on('fe-headland'), on('fe-lines')].join('\t'));
  fjSelField = name; openFieldsAndJobs();
});

// From ISO-XML / From KML — import a field from a file in the Import folder.
function openImport(panelId, selId, fileArr) {
  lnOpen(panelId, 'ln-fieldops', () => {
    const kind = panelId === 'isoimport' ? 'iso' : 'kml';
    document.getElementById(kind + '-name').value = '';
    fillImport(kind, fieldOps ? fieldOps[fileArr] : []);
  });
  scanImportFolder(); // the list comes back in the FieldOps frame (wizards.js refills it)
}
document.getElementById('iso-back').addEventListener('pointerdown', e => { e.stopPropagation(); openFieldsAndJobs(); });
document.getElementById('kml-back').addEventListener('pointerdown', e => { e.stopPropagation(); openFieldsAndJobs(); });
document.getElementById('iso-create').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const file = document.getElementById('iso-file').value, name = document.getElementById('iso-name').value.trim();
  if (!file) return;
  if (!name) { fieldNameMissing('iso-name'); return; }
  transport.send('field.fromIsoXml|' + file + '\t' + name); fjSelField = name; openFieldsAndJobs();
});
document.getElementById('kml-create').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const file = document.getElementById('kml-file').value, name = document.getElementById('kml-name').value.trim();
  if (!file) return;
  if (!name) { fieldNameMissing('kml-name'); return; }
  transport.send('field.fromKml|' + file + '\t' + name); fjSelField = name; openFieldsAndJobs();
});

// The Jobs panel: the work on every field, in the host's order (the last opened first).
function openJobs() { lnOpen('resumejob', 'ln-fieldops', renderJobs); }
document.getElementById('rj-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
function renderJobs() {
  const list = document.getElementById('rj-list'), jobs = fieldOps ? fieldOps.jobs : [];
  document.getElementById('rj-hint').hidden = !jobs.length;
  list.innerHTML = jobs.length ? '' : '<div class="fj-empty">No jobs yet.</div>';
  for (const j of jobs) {
    const row = document.createElement('div');
    row.className = 'fj-jrow wk-row';
    row.innerHTML = '<div class="wk-text"><div class="wk-name" translate="no"><span class="wk-field" translate="no"></span> – <span class="fj-jname"></span></div>'
      + '<div class="fj-jsub"><span class="fj-jst"></span> <span class="fj-jwt"></span> <span class="wk-when"></span></div></div>'
      + '<button class="wk-del" title="Delete Job" aria-label="Delete Job"><img src="/icons/Trash.png" alt=""></button>';
    row.querySelector('.wk-field').textContent = j.fieldName;
    row.querySelector('.fj-jname').textContent = j.taskName;
    row.querySelector('.fj-jwt').textContent = workTypeName(j.workType);
    row.querySelector('.fj-jst').textContent = JOB_STATUS[j.status] || '';
    row.querySelector('.wk-when').textContent = tr('Last opened: {date}', { date: j.lastOpened });
    row.addEventListener('pointerdown', ev => { ev.stopPropagation(); transport.send('field.resumeJob|' + j.fieldName + '\t' + j.taskName); lnCloseAll(); });
    row.querySelector('.wk-del').addEventListener('pointerdown', ev => {
      ev.stopPropagation();
      showConfirm(tr('Delete Job'), tr("Delete job '{job}' from field '{field}'?", { job: j.taskName, field: j.fieldName }), () => transport.send('field.deleteJob|' + j.fieldName + '\t' + j.taskName));
    });
    list.appendChild(row);
  }
}

// ---- AgShare cloud sync (Settings / Upload / Download) — chain sub-panels of Field
// Operations. Settings via config.set conn.agShare*; actions via agshare.* with results
// (status / cloud list) riding the AgShare frame. Launched from the fly-out's AgShare row.
document.getElementById('fo-agupload').addEventListener('pointerdown', e => { e.stopPropagation(); openAgUpload(); });
document.getElementById('fo-agdownload').addEventListener('pointerdown', e => { e.stopPropagation(); openAgDownload(); });
document.getElementById('fo-agapi').addEventListener('pointerdown', e => { e.stopPropagation(); openAgSettings(); });

// Settings
function openAgSettings() { lnOpen('agsettings', 'ln-fieldops', renderAgSettings); }
document.getElementById('ag-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
function renderAgSettings() {
  if (!agShare) return;
  const sv = document.getElementById('ag-server'), kv = document.getElementById('ag-key');
  if (document.activeElement !== sv) sv.value = agShare.serverUrl || '';
  if (document.activeElement !== kv) kv.value = agShare.apiKey || '';
  document.getElementById('ag-enabled').classList.toggle('active', !!agShare.enabled);
  document.getElementById('ag-teststatus').textContent = agShare.status || '';
}
document.getElementById('ag-server').addEventListener('change', () => cfgSend('conn.agShareServer', document.getElementById('ag-server').value.trim()));
// The field holds the host's mask while a key is stored; sending the mask back keeps it (#397).
document.getElementById('ag-key').addEventListener('change', () => cfgSend('conn.agShareApiKey', document.getElementById('ag-key').value.trim()));
document.getElementById('ag-enabled').addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend('conn.agShareEnabled', e.currentTarget.classList.contains('active') ? '0' : '1'); });
document.getElementById('ag-test').addEventListener('pointerdown', e => {
  e.stopPropagation();
  cfgSend('conn.agShareServer', document.getElementById('ag-server').value.trim());
  cfgSend('conn.agShareApiKey', document.getElementById('ag-key').value.trim());
  transport.send('agshare.test');
});

// Upload
let aguSel = new Set();
function openAgUpload() { aguSel = new Set(); lnOpen('agupload', 'ln-fieldops', renderAgUpload); }
document.getElementById('agu-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
function renderAgUpload() {
  const list = document.getElementById('agu-list'); list.innerHTML = '';
  for (const f of (agShare ? agShare.localFields : [])) {
    const row = document.createElement('label'); row.className = 'agu-row';
    const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = aguSel.has(f.name);
    cb.addEventListener('change', () => { if (cb.checked) aguSel.add(f.name); else aguSel.delete(f.name); });
    const nm = document.createElement('span'); nm.className = 'agu-name'; nm.translate = false; nm.textContent = f.name;
    const bd = document.createElement('span'); bd.className = 'agu-bd ' + (f.hasBoundary ? 'ok' : 'no'); bd.textContent = f.hasBoundary ? tr('Has boundary') : tr('No boundary');
    row.appendChild(cb); row.appendChild(nm); row.appendChild(bd); list.appendChild(row);
  }
  document.getElementById('agu-status').textContent = agShare ? (agShare.status || '') : '';
}
document.getElementById('agu-selall').addEventListener('pointerdown', e => { e.stopPropagation(); for (const f of (agShare ? agShare.localFields : [])) aguSel.add(f.name); renderAgUpload(); });
document.getElementById('agu-selnone').addEventListener('pointerdown', e => { e.stopPropagation(); aguSel.clear(); renderAgUpload(); });
document.getElementById('agu-public').addEventListener('pointerdown', e => { e.stopPropagation(); e.currentTarget.classList.toggle('active'); });
document.getElementById('agu-upload').addEventListener('pointerdown', e => {
  e.stopPropagation();
  if (!aguSel.size) return;
  const pub = document.getElementById('agu-public').classList.contains('active') ? '1' : '0';
  transport.send('agshare.upload|' + [pub, ...aguSel].join('\t'));
});

// Download
let agdSel = null;
function openAgDownload() { agdSel = null; lnOpen('agdownload', 'ln-fieldops', () => { transport.send('agshare.fetch'); renderAgDownload(); }); }
document.getElementById('agd-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
function renderAgDownload() {
  const list = document.getElementById('agd-list'); list.innerHTML = '';
  const cf = agShare ? agShare.cloudFields : [];
  if (!cf.length) list.innerHTML = '<div class="fj-empty">No cloud fields (Refresh to load).</div>';
  for (const f of cf) {
    const row = document.createElement('div'); row.className = 'fj-jrow' + (f.id === agdSel ? ' sel' : '');
    row.innerHTML = '<div class="fj-jtop"><span class="fj-jname" translate="no"></span><span class="fj-jwt"></span></div>';
    row.querySelector('.fj-jname').textContent = f.name;
    row.querySelector('.fj-jwt').textContent = fmtUnit(f.areaHa, 'ha');
    row.addEventListener('pointerdown', ev => { ev.stopPropagation(); agdSel = f.id; renderAgDownload(); });
    list.appendChild(row);
  }
  document.getElementById('agd-status').textContent = agShare ? (agShare.status || '') : '';
}
document.getElementById('agd-refresh').addEventListener('pointerdown', e => { e.stopPropagation(); transport.send('agshare.fetch'); });
document.getElementById('agd-download').addEventListener('pointerdown', e => { e.stopPropagation(); if (agdSel) transport.send('agshare.download|' + agdSel); });
document.getElementById('agd-force').addEventListener('pointerdown', e => { e.stopPropagation(); e.currentTarget.classList.toggle('active'); });
document.getElementById('agd-downloadall').addEventListener('pointerdown', e => { e.stopPropagation(); transport.send('agshare.downloadAll|' + (document.getElementById('agd-force').classList.contains('active') ? '1' : '0')); });
