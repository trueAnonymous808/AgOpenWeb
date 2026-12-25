// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Road navigation (AgOpenGPS FormNavMenu, FormGPS.Navigation): the panel that picks where to go, the bar
// with the next turn, the route on the map and the street or aerial map under it. The host plans and
// follows (RoadNavigationService); nothing of it shows while a field is open.

let roadNav = { phase: 'idle' };
let roadLine = [];         // the whole route, local metres
let roadAhead = null;      // the part still ahead, made again as the tractor passes its points
let nvPicking = false;     // tapping the destination on the map
let nvListFields = false;  // the list shows the saved fields, not the addresses found

const NV_TURNS = {
  Straight: () => tr('Straight on'), SlightLeft: () => tr('Bear left'), Left: () => tr('Turn left'), SharpLeft: () => tr('Sharp left'),
  SlightRight: () => tr('Bear right'), Right: () => tr('Turn right'), SharpRight: () => tr('Sharp right'), Arrive: () => tr('Destination'),
};
const NV_ANGLE = { Straight: 0, SlightLeft: -40, Left: -90, SharpLeft: -135, SlightRight: 40, Right: 90, SharpRight: 135 };
const NV_BLOCKS = {
  TooFast: () => tr('faster than 15 km/h'), OffRoute: () => tr('too far from the route'), Reversing: () => tr('reversing'),
  NearArrival: () => tr('almost there'), NoRtk: () => tr('no RTK fix'), NoRoute: () => tr('no route'),
};

// ---- figures ----
function nvDistance(m, metric) {
  if (!metric) return m / 1609.344 >= 0.2 ? (m / 1609.344).toFixed(1) + ' mi' : Math.floor(m * 3.28084 / 10) * 10 + ' ft';
  return m >= 1000 ? (m / 1000).toFixed(1) + ' km' : Math.floor(m / 10) * 10 + ' m';
}
function nvMinutes(seconds) {
  const min = Math.ceil(Math.max(0, seconds) / 60);
  return min < 60 ? min + ' min' : Math.floor(min / 60) + ' h ' + min % 60 + ' min';
}

// ---- where the map's metres are on the globe: the host's LocalPlane, so a map 20 km from the origin still lies right ----
function nvMetresPerLat(originLatDeg) {
  const r = originLatDeg * Math.PI / 180;
  return 111132.92 - 559.82 * Math.cos(2 * r) + 1.175 * Math.cos(4 * r) - 0.0023 * Math.cos(6 * r);
}
function nvMetresPerLon(latDeg) {
  const r = latDeg * Math.PI / 180;
  return 111412.84 * Math.cos(r) - 93.5 * Math.cos(3 * r) + 0.118 * Math.cos(5 * r);
}

// ---- the map under the route ----
const nvTiles = new Map(); // the street map's tiles: "z/x/y" -> { img, skImg, retryAt }
function nvStreetTile(x, y, z) {
  const key = z + '/' + x + '/' + y;
  let t = nvTiles.get(key);
  if (!t || (t.retryAt && performance.now() >= t.retryAt)) {
    t = { img: null, skImg: null, retryAt: 0 };
    nvTiles.set(key, t);
    const im = new Image();
    im.onload = () => { t.img = im; };
    im.onerror = () => { t.retryAt = performance.now() + SAT_RETRY_MS; };
    im.src = '/streettile/' + key;
    if (nvTiles.size > 300) {
      const old = nvTiles.keys().next().value, ev = nvTiles.get(old);
      if (ev.skImg) ev.skImg.delete();
      nvTiles.delete(old);
    }
  }
  if (t.img && !t.skImg) { t.skImg = CK.MakeImageFromCanvasImageSource(t.img); t.img = null; }
  return t;
}
function nvMapKind() {
  if (roadNav.free === false || satEnabled) return 'none';
  return nvPicking && roadNav.map === 'none' ? 'street' : nvPicking || roadNav.phase !== 'idle' ? roadNav.map || 'street' : 'none';
}
function drawRoadMapSk(canvas) {
  const kind = nvMapKind();
  if (kind === 'none' || (!originLat && !originLon)) return;
  const tile = kind === 'street' ? nvStreetTile : getSatTile;
  const z = Math.min(kind === 'street' ? 19 : 20, satZoom());
  let halfW = Math.max((vw / 2) / pxPerM, 50), halfH = Math.max((vh / 2) / pxPerM, 50);
  if (mapRotation !== 0) halfW = halfH = Math.hypot(halfW, halfH);
  const perLat = nvMetresPerLat(originLat);
  const latAt = n => originLat + n / perLat, lonAt = (e, lat) => originLon + e / nvMetresPerLon(lat);
  const midLat = latAt(camN);
  const xMin = lonToTileX(lonAt(camE - halfW, midLat), z), xMax = lonToTileX(lonAt(camE + halfW, midLat), z);
  const yMin = latToTileY(latAt(camN + halfH), z), yMax = latToTileY(latAt(camN - halfH), z);
  if (xMax - xMin > 40 || yMax - yMin > 40 || xMax < xMin || yMax < yMin) return;
  const cache = kind === 'street' ? nvTiles : satTiles, fill = new Map(), ready = [];
  for (let x = xMin; x <= xMax; x++) for (let y = yMin; y <= yMax; y++) {
    const t = tile(x, y, z);
    if (t.skImg) { ready.push([t.skImg, x, y, z]); continue; }
    for (let up = 1; up <= SAT_FILL_LEVELS && z - up >= 1; up++) { // a coarser one stands in while it loads
      const px = x >> up, py = y >> up, pz = z - up, key = pz + '/' + px + '/' + py;
      const p = t.none ? tile(px, py, pz) : cache.get(key);
      if (p && p.skImg) { fill.set(key, [p.skImg, px, py, pz]); break; }
      if (t.none && !p.none) break;
    }
  }
  for (const [img, x, y, tz] of [...[...fill.values()].sort((a, b) => a[3] - b[3]), ...ready]) {
    const north = tileYToLat(y, tz), south = tileYToLat(y + 1, tz), perLon = nvMetresPerLon((north + south) / 2);
    drawImageWorldSk(canvas, img, (tileXToLon(x, tz) - originLon) * perLon, (south - originLat) * perLat,
      (tileXToLon(x + 1, tz) - originLon) * perLon, (north - originLat) * perLat, CK.FilterMode.Linear);
  }
}
// The route still ahead, from the point of it nearest the tractor: what was driven goes.
function nvAhead(line, state) {
  if (!state.on || !line.length) return line;
  return [{ e: state.on[0], n: state.on[1] }, ...line.slice(state.seg + 1)];
}
function drawRoadRouteSk(canvas) {
  if (roadNav.phase !== 'drive' || roadLine.length < 2) return;
  if (!roadAhead) roadAhead = nvAhead(roadLine, roadNav);
  strokeFixedPtsSk(canvas, roadAhead, false, SKP.roadRoute);
}

// ---- the bar ----
const nvEl = id => document.getElementById(id);
function nvArrow(turn) {
  if (turn === 'Arrive') return '<circle cx="24" cy="24" r="15" fill="none" stroke="currentColor" stroke-width="6"/><circle cx="24" cy="24" r="6" fill="currentColor"/>';
  const a = (NV_ANGLE[turn] || 0) * Math.PI / 180, hx = Math.sin(a), hy = -Math.cos(a), ex = 24 + 12 * hx, ey = 24 + 12 * hy;
  const p = (x, y) => x.toFixed(1) + ',' + y.toFixed(1);
  return '<path fill="none" stroke="currentColor" stroke-width="6" stroke-linejoin="round" stroke-linecap="round" d="M24,44 V24 L' + p(ex, ey) + '"/>'
    + '<path fill="currentColor" d="M' + p(ex + hx * 11, ey + hy * 11) + ' L' + p(ex - hy * 9, ey + hx * 9) + ' L' + p(ex + hy * 9, ey - hx * 9) + 'Z"/>';
}
let _nvBarKey = '';
function renderRoadNav() {
  const s = roadNav, shown = s.phase !== 'idle' && s.free !== false, drive = s.phase === 'drive';
  let line1 = '', line2 = s.to || '', line3 = '';
  if (drive) {
    line1 = nvDistance(s.turnM || 0, isMetric()) + '  ' + I18n.text((NV_TURNS[s.turn] || NV_TURNS.Straight)()) + (s.road && s.turn !== 'Arrive' ? ' – ' + s.road : '');
    const at = new Date(Date.now() + (s.leftS || 0) * 1000);
    line2 = nvDistance(s.leftM || 0, isMetric()) + '   ' + nvMinutes(s.leftS || 0) + '   ' + I18n.text(tr('Arrival')) + ': '
      + at.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false });
    if (s.steer) line3 = nvSteering() ? I18n.text(tr('AutoSteer follows the route (experimental)'))
      : s.steer === 'None' ? I18n.text(tr('AutoSteer can follow the route: switch it on'))
        : I18n.text(tr('AutoSteer cannot follow the route now')) + ': ' + I18n.text((NV_BLOCKS[s.steer] || NV_BLOCKS.NoRoute)());
  } else if (s.phase === 'ask') line1 = I18n.text(tr('The road map does not cover this trip'));
  else line1 = s.mb != null ? nvDownloadText() : I18n.text(tr('Planning the route…'));
  const kind = nvMapKind(), key = [shown, line1, line2, line3, nvSteering(), s.turn, drive, kind].join('|');
  if (key === _nvBarKey) return;
  _nvBarKey = key;
  nvEl('roadbar').classList.toggle('show', shown);
  nvEl('rb-arrow').innerHTML = drive ? nvArrow(s.turn) : '';
  nvEl('rb-arrow').style.display = drive ? '' : 'none';
  nvEl('rb-1').textContent = line1;
  nvEl('rb-2').textContent = line2;
  nvEl('rb-3').textContent = line3;
  nvEl('rb-3').classList.toggle('on', nvSteering());
  nvEl('map-credit').textContent = kind === 'street' ? '© OpenStreetMap' : kind === 'satellite' ? '© Microsoft Bing' : '';
}
function roadSteerAllowed() { return roadNav.phase === 'drive' && !!roadNav.steer && !(scene && scene.hasField); }
function nvSteering() { return !!roadNav.steer && roadNav.steer === 'None' && !!(tick && tick.op && tick.op.autoSteer); }
function nvDownloadText() {
  return roadNav.mb ? I18n.text(tr('Downloading the road map')) + ': ' + roadNav.mb + ' MB' : I18n.text(tr('Waiting for the map server…'));
}

// ---- the panel ----
function openRoadNav() {
  nvListFields = false;
  transport.send('nav.open');
  lnOpen('roadnav', 'ln-fieldops', renderRoadNavPanel);
}
let _nvAsked = '';
function onRoadNavFrame(route, data) {
  roadAhead = null;
  if (route) { roadLine = data.map(p => ({ e: p[0], n: p[1] })); return; }
  const found = data.found && !roadNav.found;
  roadNav = data;
  if (found) nvListFields = false;
  if (data.phase !== 'ask') _nvAsked = '';
  else if (iAmHolder && _nvAsked !== data.to) { // once for a trip; the panel has the button too
    _nvAsked = data.to;
    nvAskMap();
  }
  if (nvEl('roadnav').classList.contains('open')) renderRoadNavPanel();
}
function nvAskMap() {
  showConfirm(tr('Road navigation'), tr('The road map does not cover this trip. Download it now? The area of the trip is sent to the OpenStreetMap server.'),
    () => transport.send('nav.getMap'), () => transport.send('nav.stop'));
}
function nvRow(list, name, distance, act) {
  const row = document.createElement('div');
  row.className = 'fj-frow nv-row';
  row.innerHTML = '<span class="fj-fname" translate="no"></span><span class="fj-fnum"></span>';
  row.firstChild.textContent = name;
  row.lastChild.textContent = distance;
  row.addEventListener('click', act);
  list.appendChild(row);
}
let _nvListKey = '', _nvPhase = '';
function renderRoadNavPanel() {
  const s = roadNav, free = s.free !== false, going = s.phase !== 'idle';
  nvEl('nv-closed').hidden = free;
  nvEl('nv-body').hidden = !free;
  nvEl('nv-stop').hidden = !going;
  nvEl('nv-find').disabled = !!s.searching;
  nvEl('nv-find').textContent = s.searching ? tr('Searching…') : tr('Search');
  nvEl('nv-fields').classList.toggle('active', nvListFields);
  for (const b of nvEl('nv-map').children) b.classList.toggle('active', b.dataset.map === (s.map || 'street'));
  nvEl('nv-roads').textContent = s.mb != null ? nvDownloadText()
    : s.roadsKm ? I18n.text(tr('Road map')) + ': ' + fmtUnit(s.roadsKm, 'km', 0) + ' – ' + I18n.text(s.roadsHere ? tr('covers this place') : tr('does not cover this place'))
      : I18n.text(tr('No road map yet'));
  nvEl('nv-getmap').disabled = s.mb != null;
  const steer = nvEl('nv-steering');
  steer.disabled = s.phase !== 'drive';
  if (_nvPhase !== s.phase) { _nvPhase = s.phase; nvEl('nv-more').open = s.phase === 'drive'; } // can be allowed only on the way
  steer.classList.toggle('on', !!s.steer);
  steer.textContent = s.steer ? tr('On') : tr('Off');
  for (const [id, v] of [['nv-roadoff', s.roadOffset], ['nv-trackoff', s.trackOffset]])
    if (document.activeElement !== nvEl(id)) nvEl(id).value = toDisplayUnit(v || 0, 'm').toFixed(2);

  const fields = nvListFields ? ((fieldOps && fieldOps.fields) || []).filter(f => f.hasDistance) : null;
  const key = JSON.stringify([fields && fields.map(f => [f.name, f.distanceKm.toFixed(1)]), !fields && s.found, isMetric()]);
  if (key === _nvListKey) return;
  _nvListKey = key;
  const list = nvEl('nv-list');
  list.innerHTML = '';
  list.hidden = !(fields || (s.found && s.found.length));
  const go = cmd => { if (!iHoldControl) { showToast(tr('View only: another screen has control')); return; } transport.send(cmd); lnCloseAll(); };
  if (fields) for (const f of fields) nvRow(list, f.name, fmtUnit(f.distanceKm, 'km', 1), () => go('nav.field|' + f.name));
  else for (const d of s.found || [])
    nvRow(list, d.name + (d.approx ? ' (' + I18n.text(tr('only the street')) + ')' : ''), d.km != null ? fmtUnit(d.km, 'km', 1) : '',
      () => go('nav.go|' + d.lat + ',' + d.lon + ',' + d.name));
}
function nvSearch() {
  const text = nvEl('nv-text').value.trim();
  if (text) { nvListFields = false; transport.send('nav.search|' + (I18n.language || 'en') + '|' + text); }
}
function nvPick() {
  lnCloseAll();
  nvPicking = true;
  startMapTap({ hint: tr('Tap the destination on the map'), onTap: (e, n) => {
    endMapTap();
    transport.send('nav.goMap|' + e.toFixed(1) + ',' + n.toFixed(1) + ',' + I18n.text(tr('Point on the map')));
  } });
}
function wireRoadNav() {
  const on = (id, act) => nvEl(id).addEventListener('click', e => { e.stopPropagation(); act(); });
  nvEl('fo-roadnav').addEventListener('pointerdown', e => { e.stopPropagation(); openRoadNav(); });
  nvEl('nv-back').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('fieldops', 'ln-fieldops', renderFieldOps); });
  on('roadbar', openRoadNav);
  on('nv-find', nvSearch);
  nvEl('nv-text').addEventListener('keydown', e => { if (e.key === 'Enter') nvSearch(); });
  on('nv-fields', () => { nvListFields = !nvListFields; renderRoadNavPanel(); });
  on('nv-point', nvPick);
  on('nv-stop', () => { transport.send('nav.stop'); lnCloseAll(); });
  on('nv-getmap', () => {
    if (roadNav.phase === 'ask') { nvAskMap(); return; }
    showConfirm(tr('Road navigation'), tr('Download the road map round the tractor (20 km)? The area is sent to the OpenStreetMap server.'),
      () => transport.send('nav.getMapHere'));
  });
  on('nv-steering', () => {
    if (roadNav.steer) { transport.send('nav.steer|0'); return; }
    showConfirm(tr('AutoSteer on the route (experimental)'),
      tr('Experimental. Once you switch AutoSteer on, it steers along the route in the right-hand lane, up to 15 km/h, and stops before the destination. The map is only accurate to a few metres and it does not see traffic: speed and brakes stay with you, keep watching the road and take the wheel at any time. Allow it for this trip?'),
      () => transport.send('nav.steer|1'));
  });
  for (const b of nvEl('nv-map').children) b.addEventListener('click', () => transport.send('nav.map|' + b.dataset.map));
  for (const [id, cmd] of [['nv-roadoff', 'nav.roadOffset'], ['nv-trackoff', 'nav.trackOffset']])
    nvEl(id).addEventListener('change', () => { const v = readUnitInput(nvEl(id)); if (Number.isFinite(v)) transport.send(cmd + '|' + v); });
}
if (typeof document !== 'undefined') wireRoadNav();
