// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Tool configuration, AutoSteer, Smart WAS calibration.

// ---- Tool config panel ----
const tcPanel = document.getElementById('toolcfg'), tcName = document.getElementById('tc-name');
const tcHitchSel = tcPanel.querySelector('.cfg-sel[data-key="tool.hitchType"]');
HITCH_OPTS.forEach((label, i) => { const o = document.createElement('option'); o.value = i - 1; o.textContent = label; tcHitchSel.appendChild(o); });
const tcSingleColor = document.getElementById('tc-singlecolor');
wireCfgControls(tcPanel);
wireTabStrip(tcPanel, 'tc-top');
wireTabStrip(tcPanel, 'tc-sub');
wireTabStrip(tcPanel, 'tc-mac');
tcHitchSel.addEventListener('change', () => cfgSend('tool.hitchType', tcHitchSel.value));
tcSingleColor.addEventListener('change', () => cfgSend('tool.singleCoverageColor', tcSingleColor.value.slice(1)));
document.getElementById('tc-resetpins').addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend('machine.resetPins', '1'); });
document.getElementById('tc-save').addEventListener('pointerdown', e => { e.stopPropagation(); saveProfile(); });
// PinFunction enum labels, in the host's order (PinFunction).
const PIN_FUNCS = [tr('None'), ...Array.from({ length: 16 }, (_, i) => i + 1),
  tr('Hydraulics up'), tr('Hydraulics down'), tr('Tram right'), tr('Tram left'), tr('Geo Stop')];
const pinName = f => typeof f === 'number' ? tr('Section {n}', { n: f }) : f;
const _tcBuilt = { sw: -1, ze: -1, sc: false, pins: false };
function tcDynInput(parent, idx, label, type, onChange, unit, step) {
  const c = document.createElement('div'); c.className = 'tc-cell';
  const sp = document.createElement('span'); sp.textContent = label;
  const inp = document.createElement(type === 'pin' ? 'select' : 'input');
  if (type === 'pin') PIN_FUNCS.forEach((l, fi) => { const o = document.createElement('option'); o.value = fi; o.textContent = pinName(l); inp.appendChild(o); });
  else { inp.type = type; if (type === 'number') inp.step = step || '1'; }
  if (unit) inp.dataset.unit = unit;   // stored-unit tag → applyUnits() re-steps it
  inp.dataset.idx = idx;
  inp.addEventListener('change', () => onChange(inp));
  c.appendChild(sp); c.appendChild(inp); parent.appendChild(c);
}
function tcShow(name, on) { for (const el of tcPanel.querySelectorAll('[data-show="' + name + '"]')) el.hidden = !on; }
function hex6(v) { return '#' + ((v >>> 0) & 0xFFFFFF).toString(16).padStart(6, '0'); }
function populateToolCfg(force) {
  // Harvester: front-mounted tool only, like AgOpenGPS ConfigTool (#111).
  const harvester = (cfgGet('vehicle.type') | 0) === 1;
  for (const b of document.querySelectorAll('.cfg-typebtn[data-key="tool.type"]'))
    b.hidden = harvester && b.dataset.val !== 'front';
  if (!config || !config.tool) return;
  const t = config.tool;
  tcName.textContent = tr('Tool: {name}', { name: profiles ? profiles.activeTool : '—' });
  populateCfgControls(tcPanel, force);
  if (document.activeElement !== tcHitchSel) tcHitchSel.value = t.hitchType;
  const hi = document.getElementById('tc-img-hitch');
  // A fixed tool is measured from the tractor's lower-link pins (the vehicle has the pins' distance
  // from the rear axle, #547); a trailed one from the drawbar pin to its wheels.
  const hp = '/icons/' + (['ToolHitch3ptFront', 'ToolHitch3ptRear', 'ToolHitchPageTBT', 'ToolHitchPageTrailing'][t.type] || 'ToolHitch3ptRear') + '.png';
  if (!hi.src.endsWith(hp)) hi.src = hp;
  // The pivot picture shows the choice, as AgOpenGPS's buttons do: the tool ahead of its wheels,
  // or behind them (also for Zero).
  const pi = document.getElementById('tc-img-pivot');
  const pp = '/icons/ToolHitchPivotOffset' + (cfgGet('tool.pivotSide') === 'ahead' ? 'Pos' : 'Neg') + '.png';
  if (!pi.src.endsWith(pp)) pi.src = pp;
  // Conditional visibility by tool type (0 front, 1 rear, 2 TBT, 3 trailing).
  const trailing = t.type === 3, tbt = t.type === 2, trailtbt = trailing || tbt;
  tcShow('turnsover', Machines.implement === 'plough' || t.isReversible); tcShow('reversible', t.isReversible);
  tcShow('rigid', !trailtbt); tcShow('trailtbt', trailtbt); tcShow('tbt', tbt); tcShow('notrailtbt', !trailtbt);
  // A fixed tool hangs on the tractor's 3-point hitch (the vehicle's): the sum says where its
  // working point is from the rear axle (#547).
  if (!trailtbt) {
    const front = t.type === 0;
    const hitch = (front ? cfgGet('vehicle.frontHitchLength') : cfgGet('vehicle.threePointHitchLength')) || 0;
    const total = hitch + (t.workingPointFromHitch || 0);
    const from = measuredFrom(cfgGet('vehicle.type'));   // not the rear axle: a combine, an articulated tractor
    document.getElementById('tc-hitchsum').textContent = from
      ? fmtUnit(hitch, 'm', 2) + ' + ' + fmtUnit(t.workingPointFromHitch || 0, 'm', 2) + ' = ' + fmtUnit(total, 'm', 2) + '. ' + I18n.text(from)
      : front
      ? tr('Front hitch {h} (vehicle) + {d} = {t} ahead of the rear axle', { h: fmtUnit(hitch, 'm', 2), d: fmtUnit(t.workingPointFromHitch || 0, 'm', 2), t: fmtUnit(total, 'm', 2) })
      : tr('Rear 3-point hitch {h} (vehicle) + {d} = {t} behind the rear axle', { h: fmtUnit(hitch, 'm', 2), d: fmtUnit(t.workingPointFromHitch || 0, 'm', 2), t: fmtUnit(total, 'm', 2) });
    // Often only the hitch was measured, not the implement: what is wider than the tractor can't work between its tyres (as large
    // as js/machines.js draws them), and the sections would switch on and off too early by what is missing.
    const wheel = 0.345 * (cfgGet('vehicle.wheelbase') || 0) + 0.05;
    document.getElementById('tc-hitchnear').textContent = !front && cfgGet('vehicle.type') === 0 && t.totalWidth > cfgGet('vehicle.trackWidth') && total < wheel
      ? '⚠ ' + tr("That is between the tractor's rear wheels: measure from the rear axle to where the implement works the ground.") : '';
  }
  tcShow('individual', t.isSectionsNotZones); tcShow('zones', !t.isSectionsNotZones);
  tcShow('multicolor', t.isMultiColoredSections); tcShow('singlecolor', !t.isMultiColoredSections);
  tcShow('worksw', t.isWorkSwitchEnabled); tcShow('steersw', t.isSteerSwitchEnabled);
  const wsi = document.getElementById('tc-img-worksw');
  wsi.src = '/icons/' + (t.isWorkSwitchActiveLow ? 'SwitchActiveClosed' : 'SwitchActiveOpen') + '.png';
  // Dynamic lists — rebuild on count change, fill values (skip the focused control).
  const nSec = Math.max(1, Math.min(64, t.numSections)); // ToolConfig.MaxSections — backend supports 64
  if (_tcBuilt.sw !== nSec) {
    const g = document.getElementById('tc-sectionwidths'); g.innerHTML = '';
    for (let i = 0; i < nSec; i++) tcDynInput(g, i, 'S' + (i + 1), 'number', inp => { const v = readUnitInput(inp); if (Number.isFinite(v)) cfgSend('tool.sectionWidth', i + ',' + v); }, 'cm', '0.1');  // 0.1 cm: 30" = 76.2 cm (issue #89)
    _tcBuilt.sw = nSec;
    applyUnits();   // freshly built boxes need the active unit's step
  }
  for (const inp of document.querySelectorAll('#tc-sectionwidths input')) if (force || document.activeElement !== inp) writeUnitInput(inp, t.sectionWidths[+inp.dataset.idx]);
  const nZone = Math.max(1, Math.min(8, t.zones));
  if (_tcBuilt.ze !== nZone) {
    const g = document.getElementById('tc-zoneends'); g.innerHTML = '';
    for (let i = 1; i <= nZone; i++) tcDynInput(g, i, tr('Zone {n}', { n: i }), 'number', inp => { const v = parseInt(inp.value); if (Number.isFinite(v)) cfgSend('tool.zoneEnd', i + ',' + v); });
    _tcBuilt.ze = nZone;
  }
  for (const inp of document.querySelectorAll('#tc-zoneends input')) if (force || document.activeElement !== inp) inp.value = t.zoneRanges[+inp.dataset.idx];
  if (_tcBuilt.sc !== nSec) { // rebuild on count change; one swatch per section (was capped at 16)
    const g = document.getElementById('tc-sectioncolors'); g.innerHTML = '';
    for (let i = 0; i < nSec; i++) tcDynInput(g, i, 'S' + (i + 1), 'color', inp => cfgSend('tool.sectionColor', i + ',' + inp.value.slice(1)));
    _tcBuilt.sc = nSec;
  }
  for (const inp of document.querySelectorAll('#tc-sectioncolors input')) if (document.activeElement !== inp) inp.value = hex6(t.sectionColors[+inp.dataset.idx]);
  if (document.activeElement !== tcSingleColor) tcSingleColor.value = hex6(t.singleCoverageColor);
  if (!_tcBuilt.pins) {
    const g = document.getElementById('tc-pins'); g.innerHTML = '';
    for (let i = 0; i < 24; i++) tcDynInput(g, i, tr('Pin {n}', { n: i + 1 }), 'pin', sel => cfgSend('machine.pin', i + ',' + sel.value));
    _tcBuilt.pins = true;
  }
  for (const sel of document.querySelectorAll('#tc-pins select')) if (document.activeElement !== sel) sel.value = config.machine.pinAssignments[+sel.dataset.idx];
  document.getElementById('tc-totalwidth').textContent = tr('Total width: {width}', { width: fmtUnit(t.totalWidth || 0, 'm') });
}

// ---- AutoSteer config panel — 9 tabs + live Test Mode ----
// Field edits ride the generic config bridge (config.set|autosteer.*). Hardware-push
// actions (Send&Save / Zero-WAS / Reset / free-drive) are gated autosteer.* commands —
// routed through AutoSteerConfigViewModel host-side so PGN/free-drive logic isn't dupd.
const asPanel = document.getElementById('autosteercfg');
const asResetConfirm = document.getElementById('as-resetconfirm');
wireCfgControls(asPanel);
wireTabStrip(asPanel, 'as-left');   // left pane: 5 tabs
// AgOpenGPS's button by its name; the same as the tab with the wand.
document.getElementById('as-smartopen').addEventListener('pointerdown', e => {
  e.stopPropagation();
  asPanel.querySelector('.cfg-tab[data-tab="as-smart"]').dispatchEvent(new PointerEvent('pointerdown'));
});
wireTabStrip(asPanel, 'as-right');  // right pane: 5 tabs
function hideAsResetConfirm() { asResetConfirm.hidden = true; }
// Generic gated action buttons (Send&Save, OK, free-drive) → send only while
// we hold control; the host re-checks (IsRestrictedCommand).
for (const b of asPanel.querySelectorAll('.rn-gated[data-cmd]'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); rnSend(b.dataset.cmd); });
// Zero WAS, here and in the steer wizard: asked first on a click, as the roll zeros are (askRollZero in js/left-nav.js). At
// a touch, a finger that scrolled the tab or slipped took the angle of that moment as straight ahead.
function askZeroWas(e, send) {
  e.stopPropagation();
  if (!iHoldControl) return;
  const angle = statusBar && Number.isFinite(statusBar.actualSteerAngle) ? statusBar.actualSteerAngle : 0;
  showConfirm(tr('Zero the wheel angle sensor?'),
    tr('Only with the front wheels straight ahead: the angle they read now, {v}°, becomes 0°.', { v: angle.toFixed(1) }), send);
}
document.getElementById('as-zerowas').addEventListener('click', e => askZeroWas(e, () => rnSend('autosteer.zeroWas')));
// OK (green check) = Send&Save then close the panel.
document.getElementById('as-apply').addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); });
document.getElementById('as-close').addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); });
// Expand / collapse: collapsed = left pane only.
document.getElementById('as-expand').addEventListener('pointerdown', e => {
  e.stopPropagation();
  const exp = asPanel.classList.toggle('expanded');
  e.currentTarget.textContent = exp ? tr('◀ Less') : tr('▶ Full');
});
// Reset → inline confirm bar.
document.getElementById('as-reset').addEventListener('pointerdown', e => { e.stopPropagation(); asResetConfirm.hidden = false; });
document.getElementById('as-reset-no').addEventListener('pointerdown', e => { e.stopPropagation(); hideAsResetConfirm(); });
document.getElementById('as-reset-yes').addEventListener('pointerdown', e => { e.stopPropagation(); hideAsResetConfirm(); rnSend('autosteer.reset'); });
// Algorithm mode switch: one button on the Algorithm tab, each tap the next method
// (Pure Pursuit, Stanley, MPC, LQR, Hybrid, iLQR, Automatic); the Smart steering tab has them side by side.
document.getElementById('as-modeswitch').addEventListener('pointerdown', e => {
  e.stopPropagation();
  if (config && config.autosteer) cfgSend('autosteer.steerMethod', String((config.autosteer.steerMethod + 1) % 7));
});
// What the steering learnt forgotten, to be learnt again (another tractor, a repaired steering).
document.getElementById('as-learnt-forget').addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend('autosteer.smartForget', '1'); });
// What was learnt on the open field forgotten.
document.getElementById('as-field-forget').addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend('autosteer.fieldForget', '1'); });
// Satellite-dialog launchers — defined by their own sub-phases (Smart-WAS / Wizard).
document.getElementById('as-smartwas').addEventListener('pointerdown', e => { e.stopPropagation(); if (typeof openSmartWas === 'function') openSmartWas(); });
document.getElementById('as-wizard').addEventListener('pointerdown', e => { e.stopPropagation(); if (typeof openSteerWizard === 'function') openSteerWizard(); });

// The automatic tuner: back to the values from when it was switched on, or today's as the new start.
document.getElementById('as-tune-restore').addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend('autosteer.tuneRestore', '1'); });
document.getElementById('as-tune-baseline').addEventListener('pointerdown', e => { e.stopPropagation(); cfgSend('autosteer.tuneBaseline', '1'); });

// The tuner's state, what its limits hold back and its log (newest first); the tractor check's lines. Text only, never HTML.
function asFillLines(id, title, lines) {
  const box = document.getElementById(id);
  if (!box) return;
  box.hidden = !lines.length;
  box.replaceChildren();
  if (!lines.length) return;
  const head = document.createElement('div');
  head.className = 'as-cardtitle';
  head.textContent = title;
  box.append(head);
  for (const [text, cls] of lines) {
    const row = document.createElement('div');
    row.className = 'as-tunerow' + (cls ? ' ' + cls : '');
    row.textContent = text;
    box.append(row);
  }
}
// The setup status (AgOpenGPS's Status page): what the kit has and has learnt, and what is still missing.
const SETUP_MARK = ['…', '✓', '!', '✕'];
function renderSetupStatus() {
  if (!config || !config.autosteer || !statusBar) return;
  const a = config.autosteer, s = statusBar, T = I18n.text, rows = [];
  const add = (state, name, detail) => rows.push([state, T(name), detail]);
  const sim = s.simEnabled, LEARN = 0, OK = 1, LOOK = 2, BAD = 3;
  if (sim) add(OK, tr('Steer module'), T(tr('simulator')));
  else add(s.autoSteerOk ? OK : BAD, tr('Steer module'), T(s.autoSteerOk ? tr('answers') : tr('not answering')));
  if (sim) add(OK, 'RTK', T(tr('simulator')));
  else if (s.gpsOk && s.fixQuality === 4) add(s.age <= 5 ? OK : LOOK, 'RTK', T(s.age <= 5 ? tr('fix') : tr('corrections old')) + ', ' + s.age.toFixed(1) + ' s');
  else add(s.gpsOk && s.fixQuality === 5 ? LOOK : BAD, 'RTK', T(s.gpsOk && s.fixQuality === 5 ? tr('float') : tr('no RTK')));
  add(sim || s.imuOk ? OK : LEARN, 'IMU', T(sim ? tr('simulator') : s.imuOk ? tr('answers') : tr('none (optional)')));
  if (a.learntOffset) add(Math.abs(a.learntOffset) < 0.3 ? OK : LOOK, tr('Steer angle sensor zero'), T(tr('off by')) + ' ' + a.learntOffset.toFixed(2) + '°');
  else add(LEARN, tr('Steer angle sensor zero'), T(tr('learning')));
  if (a.learntDeadTime) add(OK, tr('Steering gear'), T(tr('dead time')) + ' ' + a.learntDeadTime.toFixed(2) + ' s');
  else add(LEARN, tr('Steering gear'), T(tr('learning')));
  const checks = a.tractorChecks ? a.tractorChecks.split('\n').map(l => l.split('\t')) : [];
  if (!sim && checks.length) {
    const learns = checks.some(c => c[0] === '0' && !c[3]);   // (one that asks for something to be driven is no waiting)
    const worst = checks.reduce((x, y) => +y[0] > +x[0] ? y : x);
    add(+worst[0] >= LOOK ? +worst[0] : learns ? LEARN : OK, tr('Tractor check'),
      +worst[0] >= LOOK ? T(operatorText(worst[1])) + ': ' + T(operatorText(worst[2])) : T(learns ? tr('learning') : tr('ready')));
  }
  add(a.autoTune ? OK : LOOK, tr('Automatic tuning'), a.autoTune ? (a.tuneStatus ? T(operatorText(a.tuneStatus)) : T(tr('On'))) : T(tr('Off')));
  asFillLines('as-setup', T(tr('Setup status')) + ': ' + T(tr('{n} of {m} ready', { n: rows.filter(r => r[0] === OK).length, m: rows.length })),
    rows.map(([state, name, detail]) => [SETUP_MARK[state] + ' ' + name + ': ' + detail, 'st' + state]));
}
setInterval(() => { if (!document.getElementById('as-smart').hidden && asPanel.classList.contains('open')) renderSetupStatus(); }, 1000);
function renderSmartReports(a) {
  renderSetupStatus();
  const split = s => s ? s.split('\n') : [];
  asSetText('as-tune-status', a.tuneStatus ? operatorText(a.tuneStatus) : '');
  asFillLines('as-tune-held', tr('Waiting or at the limit'), split(a.tuneHeld).map(t => [operatorText(t)]));
  asFillLines('as-tune-log', tr('Changes'), split(a.tuneLog).map(l => {
    const tab = l.indexOf('\t');
    return [l.slice(0, tab) + '  ' + I18n.text(operatorText(l.slice(tab + 1)))];
  }));
  asFillLines('as-checks', tr('Tractor check'), split(a.tractorChecks).map(l => {
    const [state, name, detail, advice] = l.split('\t');
    const mark = SETUP_MARK[+state] || '', T = I18n.text;
    return [mark + ' ' + T(operatorText(name)) + ': ' + T(operatorText(detail)) + (advice ? '. ' + T(operatorText(advice)) : ''), 'st' + state];
  }));
  const side = split(a.tractorChecks).map(l => l.split('\t')).find(l => l[1] === 'Antenna to the side' && l[0] === '2');
  if (side) {
    const set = document.createElement('button');
    set.className = 'cfg-act cfg-actwide rn-gated' + (iHoldControl ? '' : ' disabled');
    set.textContent = I18n.text(tr('Set the measured antenna offset'));
    set.addEventListener('pointerdown', e => { e.stopPropagation(); if (iHoldControl) { cfgSend('vehicle.antennaOffsetFound', '1'); saveProfile(); } });
    document.getElementById('as-checks').append(set);
  }
}

function asSetText(id, t) { const el = document.getElementById(id); if (el) el.textContent = t; }
// Dim/disable gated controls when this browser doesn't hold control.
function updateAsGated() {
  for (const el of asPanel.querySelectorAll('.rn-gated')) el.classList.toggle('disabled', !iHoldControl);
}
function populateAutoSteer(force) {
  if (!config || !config.autosteer) return;
  const a = config.autosteer;
  populateCfgControls(asPanel, force);
  // Mode title + tab icon track Pure Pursuit / Stanley.
  const method = [tr('Pure Pursuit'), tr('Stanley'), 'MPC', 'LQR', tr('Hybrid'), 'iLQR', tr('Automatic')][a.steerMethod] || tr('Pure Pursuit');
  const methodIcon = '/icons/' + (['ModePurePursuit', 'ModeStanley', 'ModeMpc', 'ModeLqr', 'ModeHybrid', 'ModeIlqr', 'ModeAuto'][a.steerMethod] || 'ModePurePursuit') + '.png';
  asSetText('as-modetitle', method);
  renderSmartReports(a);
  asSetText('as-learnt-centre', a.learntCentreCm ? a.learntCentreCm.toFixed(1) + ' cm' : '—');
  asSetText('as-learnt-offset', a.learntOffset ? a.learntOffset.toFixed(1) + '°' : '—');
  asSetText('as-learnt-dead', a.learntDeadTime ? a.learntDeadTime.toFixed(2) + ' s' : '—');
  asSetText('as-learnt-rate', a.learntTurnRate ? a.learntTurnRate.toFixed(0) + '°/s' : '—');
  asSetText('as-field-places', a.fieldPlaces ? String(a.fieldPlaces) : '—');
  asSetText('as-tool-tunes', a.toolTunes ? String(a.toolTunes) : '—');
  const modeIc = document.getElementById('as-modetab-ic');
  if (modeIc) modeIc.src = a.steerMethod === 0 && a.adaptiveLookAhead ? '/icons/ModeAdaptive.png' : methodIcon;
  const msw = document.getElementById('as-modeswitch');
  if (msw) { msw.textContent = method; msw.classList.toggle('stanley', a.isStanleyMode); }
  // Conditional sections (data-show): shown or enabled by another setting.
  const show = (name, on) => { for (const el of asPanel.querySelectorAll('[data-show="' + name + '"]')) el.style.display = on ? '' : 'none'; };
  show('purepursuit', !a.isStanleyMode);
  show('stanley', a.isStanleyMode);
  show('modelsteer', a.steerMethod >= 2);
  show('mpchorizon', a.steerMethod === 2 || a.steerMethod >= 4);
  show('autosteers', a.steerMethod === 6);
  show('adaptivepp', a.steerMethod === 0);
  show('autotune', a.autoTune);
  show('fieldlearn', a.fieldLearning);
  show('pertool', a.perTool);
  show('rtkbridge', a.rtkBridge);
  show('trailed', config.tool.type === 2 || config.tool.type === 3);
  show('keeponline', config.tool.keepOnLine);
  show('turnsensor', a.turnSensorEnabled);
  show('pressuresensor', a.pressureSensorEnabled);
  show('currentsensor', a.currentSensorEnabled);
  updateAsGated();
}
// The steering button's plate shows the wanted angle over the measured one, as AgOpenGPS's.
function renderSteerButton() {
  asSetText('ln-as-set', (statusBar.setSteerAngle || 0).toFixed(1));
  asSetText('ln-as-act', (statusBar.actualSteerAngle || 0).toFixed(1));
}
// Live steer telemetry — the status bar (Set/Act/Err) + Test-mode angle + free-drive
// button state. Refreshed every status frame.
function renderAutoSteerLive() {
  if (!statusBar) return;
  const set = statusBar.setSteerAngle || 0, act = statusBar.actualSteerAngle || 0;
  asSetText('as-stat-set', set.toFixed(1) + '°');
  asSetText('as-stat-act', act.toFixed(1) + '°');
  asSetText('as-stat-err', (set - act).toFixed(1) + '°');
  asSetText('as-live-angle', act.toFixed(1) + '°');
  const fdBtn = document.getElementById('as-fd-toggle'), fdIc = document.getElementById('as-fd-ic');
  if (fdBtn) {
    const on = !!statusBar.steerFreeDrive;
    fdBtn.classList.toggle('on', on);
    if (fdIc) fdIc.src = on ? '/icons/SteerDriveOn.png' : '/icons/SteerDriveOff.png';
  }
}

// ---- Smart WAS Calibration — chain sub-panel of AutoSteer (watch-the-tractor; no
// scrim, map stays interactive). Live stats ride the Status frame; Start/Stop/Reset/
// Apply are gated smartwas.* cmds. Opening REPLACES AutoSteer; ← Back reopens it
// (sw-back), ✕ → map (sw-x carries .ln-closex → generic close).
const swPanel = document.getElementById('smartwas');
function openSmartWas() { lnOpen('smartwas', 'ln-autosteer', populateSmartWas); }
document.getElementById('sw-back').addEventListener('pointerdown', e => {
  e.stopPropagation();
  lnOpen('autosteercfg', 'ln-autosteer', () => populateAutoSteer(true));
});
for (const b of swPanel.querySelectorAll('.rn-gated[data-cmd]'))
  b.addEventListener('pointerdown', e => { e.stopPropagation(); rnSend(b.dataset.cmd); });
function populateSmartWas() {
  if (!statusBar) return;
  const collecting = !!statusBar.swCollecting;
  asSetText('sw-status', collecting ? tr('Collecting') : tr('Stopped'));
  asSetText('sw-samples', tr('{n} / 200 min', { n: statusBar.swSamples || 0 }));
  asSetText('sw-mean', (statusBar.swMean || 0).toFixed(2) + '°');
  asSetText('sw-median', (statusBar.swMedian || 0).toFixed(2) + '°');
  asSetText('sw-stddev', (statusBar.swStdDev || 0).toFixed(2) + '°');
  const cpd = (config && config.autosteer && config.autosteer.countsPerDegree) || 0;
  const counts = Math.round((statusBar.swOffsetDeg || 0) * cpd);
  asSetText('sw-offset', tr('{deg}° ({n} counts)', { deg: (statusBar.swOffsetDeg || 0).toFixed(2), n: counts }));
  asSetText('sw-confidence', Math.round(statusBar.swConfidence || 0) + '%');
  // Button enable: gated by control + per-button state (start when stopped, stop when
  // collecting, apply when a valid calibration exists).
  const gate = (id, ok) => { const el = document.getElementById(id); if (el) el.classList.toggle('disabled', !(iHoldControl && ok)); };
  gate('sw-reset', true);
  gate('sw-start', !collecting);
  gate('sw-stop', collecting);
  gate('sw-apply', !!statusBar.swValid);
}
