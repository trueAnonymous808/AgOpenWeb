// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The track gap wizard (AgOpenGPS FormTrackGapWizard): an AB line driven both ways, and the gap
// between the mark of the first pass and the hitch pin of the second taken out with the antenna's
// side offset. The map stays usable beside it: the operator drives meanwhile.

const TG_MAX_CM = 100;
const TG_STEPS = [
  () => [tr('Preparation'), tr('Flat, even ground. Choose an AB line and switch AutoSteer on; let the tractor settle on the line at working speed.')],
  () => [tr('First pass'), tr('Drive at least 30 m on the line with AutoSteer, then stop. Put a mark on the ground right under the hitch pin.')],
  () => [tr('Back on the same line'), tr('Turn round and come back on the same AB line with AutoSteer. Stop with the hitch pin level with the mark.')],
  () => [tr('Measure'), tr('Measure from the mark to the middle of the hitch pin, across the line. Left and right as you sit in the cab.')],
];
let tgStep = 0, tgMarkLeft = null;

// The antenna offset (m, right of the middle is positive) that takes the gap out. The tractor runs
// beside the line by half of it, to the right when the mark is on the left on the way back; the
// position moves right as the offset gets smaller.
function trackGapOffset(offsetM, gapCm, markLeft) {
  const half = Math.abs(gapCm) / 200;
  return Math.round((offsetM + (markLeft ? -half : half)) * 1000) / 1000;
}

// tr() alone leaves a whole text to the page's translator; one put together with figures is translated here.
const tgTr = text => I18n.text(text);
const tgEl = id => document.getElementById(id);
function tgGapCm() {
  const v = readUnitInput(tgEl('tg-gap'));
  return v > 0 && v <= TG_MAX_CM ? v : 0;
}
function tgOffsetNow() { return +cfgGet('vehicle.antennaOffset') || 0; }

function openTrackGap() { tgStep = 0; tgMarkLeft = null; tgEl('tg-gap').value = ''; lnOpen('trackgap', 'ln-tools', tgShow); }
function tgShow() {
  const measuring = tgStep === TG_STEPS.length - 1, [title, text] = TG_STEPS[tgStep]();
  tgEl('tg-title').textContent = (tgStep + 1) + ' / ' + TG_STEPS.length + '   ' + tgTr(title);
  tgEl('tg-text').textContent = text;
  for (const g of tgEl('tg-pic').querySelectorAll('[data-step]')) g.style.display = +g.dataset.step === tgStep ? '' : 'none';
  tgEl('tg-live').hidden = measuring;
  tgEl('tg-measure').hidden = !measuring;
  tgEl('tg-prev').disabled = tgStep === 0;
  tgEl('tg-next').textContent = measuring ? tr('Apply') : tr('Next');
  tgEl('tg-left').classList.toggle('active', tgMarkLeft === true);
  tgEl('tg-right').classList.toggle('active', tgMarkLeft === false);
  renderTrackGap();
}
// Each frame while open: what the operator needs while driving, and what Apply will set.
function renderTrackGap() {
  if (!tgEl('trackgap').classList.contains('open')) return;
  if (tgStep < TG_STEPS.length - 1) {
    const on = !!(tick && tick.op && tick.op.autoSteer), line = !!(tick && tick.guidanceActive);
    const cm = Math.abs((tick && tick.crossTrackError) || 0) * 100, live = tgEl('tg-live');
    live.textContent = tgTr(on ? tr('AutoSteer on') : tr('AutoSteer off')) + (line ? ' · ' + tgTr(tr('off the line')) + ': ' + fmtUnit(cm, 'cm', 1) : '');
    live.classList.toggle('good', on && line && cm <= 3);
    tgEl('tg-next').disabled = false;
    return;
  }
  const gap = tgGapCm(), now = tgOffsetNow(), ready = gap > 0 && tgMarkLeft !== null;
  tgEl('tg-preview').textContent = tgTr(tr('Antenna offset')) + ': ' + fmtUnit(now * 100, 'cm', 1)
    + (ready ? ' → ' + fmtUnit(trackGapOffset(now, gap, tgMarkLeft) * 100, 'cm', 1) : '');
  tgEl('tg-next').disabled = !ready;
}
function tgNext() {
  if (tgStep < TG_STEPS.length - 1) { tgStep++; tgShow(); return; }
  const gap = tgGapCm();
  if (!gap || tgMarkLeft === null) return;
  if (!iHoldControl) { showToast(tr('View only: another screen has control')); return; }
  const offset = trackGapOffset(tgOffsetNow(), gap, tgMarkLeft);
  cfgSend('vehicle.antennaOffset', offset);
  saveProfile();
  lnCloseAll();
  showToast(tgTr(tr('Antenna offset')) + ': ' + fmtUnit(offset * 100, 'cm', 1));
}

function wireTrackGap() {
  const on = (id, act) => tgEl(id).addEventListener('pointerdown', e => { e.stopPropagation(); act(); });
  on('tl-trackgap', openTrackGap);
  on('tg-back', () => lnOpen('tools', 'ln-tools', renderToolsPanel));
  on('tg-prev', () => { if (tgStep > 0) { tgStep--; tgShow(); } });
  on('tg-next', tgNext);
  on('tg-left', () => { tgMarkLeft = true; tgShow(); });
  on('tg-right', () => { tgMarkLeft = false; tgShow(); });
}
if (typeof document !== 'undefined') wireTrackGap();
