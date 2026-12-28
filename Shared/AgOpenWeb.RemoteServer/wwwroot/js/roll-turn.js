// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The roll zero without level ground: the roll is read standing still, then once more turned round on the same
// spot. What the sensor is mounted out by reads the same both ways, the ground's slope with opposite signs: the
// zero is the mean of the two. The antenna's place comes out of the same two stands: set wrong, the tractor is seen on the
// other side of the spot once it is turned, by twice as much. The map stays usable beside the card: the operator turns the
// tractor meanwhile.

const RT = {
  seconds: 10, least: 50,        // one way: so long, and at least so many readings
  stillKmh: 0.5, moveM: 0.10,    // standing
  spreadDeg: 0.3,                // the readings' own spread: more is an engine shaking it, or wind on a boom
  turnDeg: 5,                    // off half a turn: the slope along the first way gets into the zero
  acrossM: 0.15, alongM: 0.25,   // seen off the first spot by no more: on it, as far as the program can tell
  mostAcrossM: 0.6, mostAlongM: 1,   // more is not the antenna's place set wrong (that counts twice): another spot
  besideCm: 30,                  // the wheels beside their marks, at most
  mostDeg: 20, waitMs: 30 * 60 * 1000,
};
const rtRad = d => d * Math.PI / 180;

// One way from its readings {t (ms), raw (the roll before the zero), silent (no sensor behind it), e, n, h (rad), kmh, fix}: {roll, e, n, h, fixed, t} or {why}.
function rollWay(readings) {
  if (readings.length < RT.least) return { why: 'few' };
  const mean = f => readings.reduce((a, r) => a + f(r), 0) / readings.length;
  if (readings.every(r => r.silent)) return { why: 'none' };
  const e = mean(r => r.e), n = mean(r => r.n), roll = mean(r => r.raw);
  if (readings.some(r => Math.abs(r.kmh) > RT.stillKmh) || Math.max(...readings.map(r => Math.hypot(r.e - e, r.n - n))) > 3 * RT.moveM) return { why: 'moved' };
  if (Math.sqrt(mean(r => (r.raw - roll) ** 2)) > RT.spreadDeg) return { why: 'shaky' };
  return { roll, e, n, h: Math.atan2(mean(r => Math.sin(r.h)), mean(r => Math.cos(r.h))), fixed: readings.every(r => r.fix === 4), t: readings[readings.length - 1].t };
}

// Where a second way stands against the first: turned (degrees off half a turn), and beside the first spot, across and
// along the way it stood (m, + right and ahead). The place itself leans on the zero still in use (antenna height x sine of the
// roll): what the two ways together say of that is taken out, or a zero three degrees out never found the spot again.
function rollSpot(first, now, zeroInUse, antennaHeightM) {
  const turned = (now.h - first.h) * 180 / Math.PI, off = ((turned % 360) + 360) % 360 - 180;
  const lean = antennaHeightM * Math.sin(rtRad((first.roll + now.roll) / 2 - zeroInUse));
  const at = p => ({ e: p.e + Math.cos(p.h) * lean, n: p.n - Math.sin(p.h) * lean });
  const a = at(first), b = at(now), de = b.e - a.e, dn = b.n - a.n;
  return { off, de, dn, across: de * Math.cos(first.h) - dn * Math.sin(first.h), along: de * Math.sin(first.h) + dn * Math.cos(first.h) };
}

// How far right and ahead of where it is set the antenna stands (m), from the spot seen twice. besideM: so far right of their
// marks the wheels stand now, as the driver sits. What the tractor always leans is in it too: that also moves the antenna.
function antennaOfTurn(first, now, spot, besideM) {
  const de = spot.de - besideM * Math.cos(now.h), dn = spot.dn + besideM * Math.sin(now.h);
  const c = Math.cos(now.h) - Math.cos(first.h), s = Math.sin(now.h) - Math.sin(first.h), l = c * c + s * s;
  return { right: (de * c - dn * s) / l, ahead: (de * s + dn * c) / l };
}

// Both ways: {zero, slope (degrees, as the first way stood), checked (the spot was)} or {why}.
function rollZeroOfTurn(first, second, zeroInUse, antennaHeightM) {
  if (first.why || second.why) return { why: first.why || second.why };
  const spot = rollSpot(first, second, zeroInUse, antennaHeightM), checked = first.fixed && second.fixed;
  if (second.t - first.t > RT.waitMs) return { why: 'late' };
  if (Math.abs(spot.off) > RT.turnDeg) return { why: 'turn' };
  if (checked && (Math.abs(spot.across) > RT.mostAcrossM || Math.abs(spot.along) > RT.mostAlongM)) return { why: 'spot' };
  const zero = Math.round((first.roll + second.roll) * 50) / 100;
  if (Math.abs(zero) > RT.mostDeg) return { why: 'most' };
  return { zero, slope: (first.roll - second.roll) / 2, checked, antenna: besideM => antennaOfTurn(first, second, spot, besideM) };
}

// ---- the card ----

const RT_WHY = {
  few: () => tr('Too few readings came in. Press again.'),
  none: () => tr('No roll reading: the IMU is not reporting.'),
  moved: () => tr('The tractor moved while it was measured. Stand still and press again.'),
  shaky: () => tr('The roll was not steady. Lower the engine speed and press again.'),
  late: () => tr('The first way was measured more than half an hour ago. Start again.'),
  turn: () => tr('Not turned half round yet. Line the tractor up and press again.'),
  spot: () => rtCombine() ? tr('Not on the same spot. Put the front wheels on the marks and press again.') : tr('Not on the same spot. Put the rear wheels on the marks and press again.'),
  most: () => tr('The sensor reads far off level: check how it is mounted.'),
};
let rtFirst = null, rtResult = null, rtReadings = null, rtLast = null, rtWhy = null, rtBack = null, rtInvert = false;
let rtBeside = null;   // cm the wheels stand right of their marks; null: not measured, and the antenna's place is left alone
const rtEl = id => document.getElementById(id);
const rtTr = text => I18n.text(text);
const rtHeight = () => +cfgGet('vehicle.antennaHeight') || 0;
const rtZero = () => +cfgGet('roll.rollZero') || 0;
// The axle the place is reckoned from does not steer: a combine's front one. An articulated tractor bends between its axles.
const rtCombine = () => (cfgGet('vehicle.type') | 0) === 1;
const rtPlaceKnown = () => !!rtResult && rtResult.checked && (cfgGet('vehicle.type') | 0) !== 2;
// What the antenna's place will be: {offset, pivot} (m), or null while the wheels are not measured against the marks.
function rtPlace() {
  if (!rtPlaceKnown() || rtBeside === null) return null;
  const by = rtResult.antenna(rtBeside / 100), cm = v => Math.round(v * 100) / 100;
  return { offset: cm((+cfgGet('vehicle.antennaOffset') || 0) + by.right), pivot: cm((+cfgGet('vehicle.antennaPivot') || 0) + by.ahead) };
}
function rtStepBeside(cm) {
  rtBeside = cm === 0 ? (rtBeside === 0 ? null : 0) : Math.max(-RT.besideCm, Math.min(RT.besideCm, (rtBeside || 0) + cm));
  renderRollTurn();
}

function rtReading() {
  const p = tick && tick.pose;
  if (!p || typeof tick.roll !== 'number') return null;
  return { t: Date.now(), raw: tick.roll + rtZero(), silent: tick.roll === 0 && !Number.isFinite(tick.chartImuHeading), e: p.e, n: p.n, h: p.heading, kmh: p.speed * 3.6, fix: tick.fix };
}
// From Roll Correction or from the vehicle's Roll page; Back returns there. A first way measured is kept while the card is closed.
function openRollTurn(back) {
  rtBack = back;
  rtReadings = null;
  rtWhy = null;
  if (rtResult || (rtFirst && (Date.now() - rtFirst.t > RT.waitMs || rtInvert !== !!cfgGet('roll.isRollInvert')))) rtFirst = rtResult = null;
  lnOpen('rollturn', null, renderRollTurn);
}
function rtAgain() { rtFirst = rtResult = rtReadings = rtWhy = rtBeside = null; renderRollTurn(); }
function rtNext() {
  if (rtReadings) return;
  if (rtResult) {
    if (!iHoldControl) { showToast(tr('View only: another screen has control')); return; }
    const place = rtPlace();
    cfgSend('roll.turnedZero', rtResult.zero);
    if (place) {
      cfgSend('vehicle.antennaOffset', place.offset);
      cfgSend('vehicle.antennaPivot', place.pivot);
    }
    saveProfile();
    showToast(rtTr(tr('Roll zero')) + ': ' + rtResult.zero.toFixed(2) + '°' + (place ? '   ' + rtTr(tr('Antenna offset')) + ': ' + fmtUnit(place.offset, 'm', 2) : ''));
    rtAgain();
    lnCloseAll();
    return;
  }
  rtWhy = null;
  rtInvert = !!cfgGet('roll.isRollInvert');
  rtReadings = [];
}
function rtMeasured() {
  const way = rollWay(rtReadings);
  rtReadings = null;
  if (way.why) { rtWhy = way.why; return; }
  if (!rtFirst) { rtFirst = way; return; }
  const both = rollZeroOfTurn(rtFirst, way, rtZero(), rtHeight());
  if (both.why === 'late') rtFirst = null;
  if (both.why) rtWhy = both.why; else rtResult = both;
}
// Each frame while open.
function renderRollTurn() {
  const open = rtEl('rollturn').classList.contains('open');
  if (!open) { rtReadings = null; return; }
  const now = rtReading();
  if (rtReadings && now && tick !== rtLast) {
    rtLast = tick;
    rtReadings.push(now);
    if (Math.abs(now.kmh) > RT.stillKmh || now.t - rtReadings[0].t >= RT.seconds * 1000) rtMeasured();
  }
  const step = rtResult ? 2 : rtFirst ? 1 : 0;
  rtEl('rt-title').textContent = (step + 1) + ' / 3   ' + rtTr([tr('First way'), tr('Turned round'), tr('Result')][step]);
  rtEl('rt-text').textContent = [
    rtCombine() ? tr('Stand still on firm ground, level or not. Mark where the two front wheels stand, then press Measure.')
      : tr('Stand still on firm ground, level or not. Mark where the two rear wheels stand, then press Measure.'),
    rtCombine() ? tr('Turn round and put the front wheels back on the marks, each on the other one\'s. Stand still and press Measure.')
      : tr('Turn round and put the rear wheels back on the marks, each on the other one\'s. Stand still and press Measure.'),
    tr('The zero is the mean of the two ways; the ground\'s slope has dropped out.')][step];
  for (const g of rtEl('rt-pic').querySelectorAll('[data-step]')) g.style.display = +g.dataset.step === Math.min(step, 1) ? '' : 'none';
  rtEl('rt-now').textContent = now ? (now.raw - rtZero()).toFixed(1) + '°' : '—';
  rtEl('rt-rollrow').hidden = step !== 0;
  rtEl('rt-spot').hidden = step !== 1;
  if (step === 1 && now) {
    const s = rollSpot(rtFirst, { ...now, roll: now.raw }, rtZero(), rtHeight()), sure = rtFirst.fixed && now.fix === 4;
    const show = (id, text, good) => { const el = rtEl(id); el.textContent = text; el.classList.toggle('good', good); };
    show('rt-turned', (180 - Math.abs(s.off)).toFixed(0) + '° / 180°', Math.abs(s.off) <= RT.turnDeg);
    show('rt-across', sure ? fmtUnit(Math.abs(s.across) * 100, 'cm', 0) : '—', sure && Math.abs(s.across) <= RT.acrossM);
    show('rt-along', sure ? fmtUnit(Math.abs(s.along) * 100, 'cm', 0) : '—', sure && Math.abs(s.along) <= RT.alongM);
    rtEl('rt-nofix').hidden = sure;
    rtEl('rt-offspot').hidden = !sure || Math.abs(s.off) > RT.turnDeg || (Math.abs(s.across) <= RT.acrossM && Math.abs(s.along) <= RT.alongM);
    if ((rtWhy === 'turn' && Math.abs(s.off) <= RT.turnDeg) || (rtWhy === 'spot' && Math.abs(s.across) <= RT.mostAcrossM && Math.abs(s.along) <= RT.mostAlongM)) rtWhy = null;
  }
  // (it shows a tractor's rear wheels; the result and the longer hint need its room on a small screen)
  rtEl('rt-pic').style.display = rtCombine() || rtPlaceKnown() || (step === 1 && !rtEl('rt-offspot').hidden) ? 'none' : '';
  rtEl('rt-place').hidden = !rtPlaceKnown();
  if (rtPlaceKnown()) {
    const place = rtPlace(), row = (id, key, to) => { rtEl(id).textContent = (place ? toDisplayUnit(+cfgGet(key) || 0, 'm').toFixed(2) + ' → ' : '') + fmtUnit(place ? to : +cfgGet(key) || 0, 'm', 2); };
    row('rt-offset', 'vehicle.antennaOffset', place && place.offset);
    row('rt-pivot', 'vehicle.antennaPivot', place && place.pivot);
    const on = rtEl('rt-on');
    on.textContent = rtBeside === null ? '—' : (rtBeside < 0 ? '◄ ' : '') + fmtUnit(Math.abs(rtBeside), 'cm', isMetric() ? 0 : 1) + (rtBeside > 0 ? ' ►' : '');
    on.classList.toggle('active', rtBeside !== null);
  }
  const live = rtEl('rt-live');
  live.textContent = rtReadings ? rtTr(tr('Measuring: stand still')) + '  ' + Math.max(0, RT.seconds - (rtReadings.length ? (Date.now() - rtReadings[0].t) / 1000 : 0)).toFixed(0) + ' s'
    : rtWhy ? rtTr(RT_WHY[rtWhy]())
    : rtResult ? rtTr(tr('Roll zero')) + ': ' + rtZero().toFixed(2) + '° → ' + rtResult.zero.toFixed(2) + '°   ·   ' + rtTr(tr('Slope of the ground')) + ': ' + Math.abs(rtResult.slope).toFixed(1) + '°' : '';
  live.classList.toggle('good', !!rtResult);
  rtEl('rt-again').disabled = step === 0;
  rtEl('rt-next').disabled = !!rtReadings || (!now && !rtResult);
  rtEl('rt-next').textContent = rtResult ? tr('Apply') : tr('Measure');
}

function wireRollTurn() {
  const on = (id, act) => rtEl(id).addEventListener('click', e => { e.stopPropagation(); act(); });
  on('rc-turn', () => openRollTurn(() => lnOpen('rollcorr', 'ln-tools', renderRollCorr)));
  for (const id of ['vc-rollturn', 'vc-antturn']) on(id, () => openRollTurn(() => lnOpen('vehiclecfg', 'ln-vehicle', () => populateVehicleCfg(true))));
  on('rt-back', () => rtBack && rtBack());
  on('rt-again', rtAgain);
  on('rt-next', rtNext);
  on('rt-left', () => rtStepBeside(-1));
  on('rt-on', () => rtStepBeside(0));
  on('rt-right', () => rtStepBeside(1));
}
if (typeof document !== 'undefined') wireRollTurn();
