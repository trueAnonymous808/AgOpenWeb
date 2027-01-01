// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The frame: renderSkia, the frame loop and its DOM updates, start.

function renderSkia(canvas, rp) {
  canvas.clear(ckColor(ScreenColours.field()));
  canvas.save();
  canvas.scale(dpr, dpr); // work in CSS px so w2s + stroke widths match
  updateLineWidths(); // world-metre line weights × current zoom
  drawGroundTextureSk(canvas); // ground backdrop (under everything)
  drawSatelliteSk(canvas); // Bing aerial underlay while drawing a boundary on map
  drawRoadMapSk(canvas); // the street or aerial map under a road route (js/road-nav.js)
  drawImagerySk(canvas); // imagery overlays the ground where present
  drawCoverageSk(canvas);
  drawCoverageEdgeSk(canvas); // crisp vector perimeter over the raster (server-fed)
  drawDirectionMarksSk(canvas); // which way it was driven (Screen & Alerts › Direction Markers)
  drawGridSk(canvas);
  drawRoadRouteSk(canvas);
  const outOfBounds = !!(tick && tick.op && tick.op.outOfBounds); // #494
  if (scene) {
    for (let bi = 0; bi < scene.boundaries.length; bi++)
      strokeFixedPtsSk(canvas, scene.boundaries[bi], true, outOfBounds ? SKP.boundaryOut
        : (scene.boundaryInner && scene.boundaryInner[bi]) ? SKP.boundaryInner : SKP.boundary);
    // Headland line shows only when the headland is ON (the bottom-nav headland button).
    if (scene.headland && tick && tick.tools && tick.tools.headlandOn)
      strokeFixedPtsSk(canvas, scene.headland, true, SKP.headland);
    for (const l of turnLimitLines()) strokeFixedPtsSk(canvas, l, false, SKP.turnLimit);
    drawExtraGuidelinesSk(canvas); // faint adjacent passes (under the bold lines)
    for (const l of scene.recordedPaths || []) strokeFixedPtsSk(canvas, l, false, SKP.recPath);   // #110
    for (const l of scene.contourStrips || []) strokeFixedPtsSk(canvas, l, false, SKP.contourStrip);
    drawContourRefSk(canvas);
    for (const l of scene.noRtk || []) strokeFixedPtsSk(canvas, l, false, SKP.noRtk);   // driven without RTK
    // The way of the implement's ends in the planned turn, red where some of it leaves the field.
    for (const end of [scene.turnToolLeft, scene.turnToolRight])
      if (end) strokeFixedPtsSk(canvas, end, false, scene.turnToolOutside ? SKP.turnToolOut : SKP.turnTool);
    // Purple reference (extended across the field). The reference is the edge between passes
    // (PassGeometry), so pass 0 lies half a width from it; only a track driven on the line
    // itself (boundary-follow) puts the magenta guidance on top of it, and then just the one
    // line shows. Matches the host's baseTrack = (display track is the reference) ? null : track.
    drawToolBandSk(canvas); // where the tool will land, under the lines
    const _onRef = scene.guidanceLine && scene.tracks.some(t => onPolyline(scene.guidanceLine, t.points));
    if (!_onRef) for (const tr of scene.tracks)
      strokeFixedPtsSk(canvas, extendAbLine(tr.points), false, SKP.reference);
    // Magenta current pass, extended across the field. The host's DisplayLine is only ~track
    // length (a 2-point offset AB); extendAbLine spans it full-field, so an offset pass isn't a
    // short stub. Curves are >2 points and already host-extended, so they pass through unchanged.
    if (scene.guidanceLine)
      drawDrivenLineSk(canvas, extendAbLine(scene.guidanceLine), DRIVEN.now);
    // The turn and the pass after it, one unbroken way.
    if (scene.nextTrack) drawDrivenLineSk(canvas, passAfterTurn(scene.nextTrack, scene.uTurnPath), DRIVEN.next);
    if (scene.uTurnPath) drawDrivenLineSk(canvas, scene.uTurnPath, DRIVEN.turn);
    drawActiveAbPointsSk(canvas);
    drawFlagsSk(canvas, scene.flags);
  }
  drawRecordingMarkersSk(canvas); // live recorded-path dots (independent of the Scene)
  drawBoundaryRecordingSk(canvas); // live drive-around boundary line + dots
  drawSatBoundarySk(canvas); // live boundary-on-satellite polygon being drawn
  drawAbDrawPreviewSk(canvas); // #40 — A/B (orange/blue) dots for the AB/curve being drawn
  drawCurveMarksSk(canvas); // record-curve path dots (Set Point A → B)
  drawBoundaryCurvePreviewSk(canvas); // Bnd. Curve: the chosen way round (#450)
  drawDrawingSk(canvas); // live draw-on-map AB/curve preview
  drawHeadlandDrawSk(canvas); // live headland draw preview (Field Builder stage 2)
  drawHeadlandSegEditLinesSk(canvas); // headland-editor offset lines (yellow/red) while editing
  drawTramLinesSk(canvas); // generated tram lines (orange) when tram display on / editing
  drawEditHandlesSk(canvas); // stage-4 on-map edit handles (drag points to reshape)
  drawHitchSk(canvas); // implement hitch line (under the tool footprint)
  toolFootprintSk(canvas);
  if (rp) { vehicleSk(canvas, rp); svennArrowSk(canvas, rp); }
  drawGoalSk(canvas); // #95 — Pure Pursuit target (over the vehicle)
  lightbarSk(canvas); // screen-space overlay, still inside the dpr scale
  if (outOfBounds) canvas.drawRect(CK.LTRBRect(4, 4, vw - 4, vh - 4), SKP.outFrame); // #494
  canvas.restore();
}
// The single render loop. Window rAF (not surface.requestAnimationFrame) so it
// survives surface recreation on resize and runs even before CanvasKit finishes
// loading (DOM overlays update regardless; the GL map draws once skSurface exists).
// Frame cap (#408): the picture changes with the 10 Hz pose and its extrapolation at field
// speeds, so the map is drawn at 30 fps; drawing at the display's rate (60-120 Hz) only heats
// the tablet. While the operator handles it (a press, a drag or pinch, the wheel, a key) and
// shortly after, every frame is drawn, so panning and zooming stay smooth.
const FULL_RATE_AFTER_INPUT_MS = 300;
let _frameLast = 0, _fullRateUntil = 0, _inputAt = 0;
function noteInput(e) {
  if (e.type === 'pointermove' && !e.buttons) return; // a hover is not handling the map
  _inputAt = performance.now();
  _fullRateUntil = _inputAt + FULL_RATE_AFTER_INPUT_MS;
}
for (const t of ['pointerdown', 'pointermove', 'pointerup', 'wheel', 'keydown'])
  addEventListener(t, noteInput, { capture: true, passive: true });
// The map keeps to a small part of what the device can do, so that a weak or hot one stays cool and the steering's page is
// never held up. Once a second the graphics chip's time for one frame is asked; where it takes too long, or where there is
// no chip and the processor paints, the map is drawn with fewer pixels, then also less often, then without the
// ground's grain (js/ground-look.js), but never without the pattern of the work: one that turned into an even colour in the
// middle of a field looked like a fault (reported 2026-12-27). It never goes back by itself: a picture that keeps changing its look is worse than a plain one.
const MapLoad = (() => {
  const STEPS = [{ dpr: 1.5, fps: 30 }, { dpr: 1, fps: 30 }, { dpr: 1, fps: 20 }, { dpr: 0.75, fps: 15, bare: true }];
  const MOST_MS = 14, ASK_MS = 1000, ASKED = 8;
  let step = 0, gl = null, timer = null, query = null, open = false, asked = 0, times = [], last = 0, known = false;
  function lower(to) {
    step = Math.min(to, STEPS.length - 1); times = [];
    dprCap = STEPS[step].dpr; resize();
  }
  function begin(now) {
    if (!known) {
      known = true;
      gl = ckcv.getContext('webgl2');
      if (!gl) return;
      timer = gl.getExtension('EXT_disjoint_timer_query_webgl2');
      const info = gl.getExtension('WEBGL_debug_renderer_info');
      if (/llvmpipe|softpipe|swiftshader|software|basic render/i.test(info ? gl.getParameter(info.UNMASKED_RENDERER_WEBGL) : '')) lower(2);
    }
    if (!timer) return;
    if (query) {
      if (!gl.getQueryParameter(query, gl.QUERY_RESULT_AVAILABLE)) return;
      const ms = gl.getQueryParameter(query, gl.QUERY_RESULT) / 1e6, broken = gl.getParameter(timer.GPU_DISJOINT_EXT);
      gl.deleteQuery(query); query = null;
      if (!broken) times.push(ms);
      if (times.length >= ASKED) {
        last = Math.min(...times); times = [];   // the least: a wait for other programs' work, or a chip that dozes, only adds to it
        if (last > MOST_MS && step < STEPS.length - 1) { lower(step + 1); return; }
      }
    }
    if (now - asked < ASK_MS) return;
    asked = now;
    query = gl.createQuery(); gl.beginQuery(timer.TIME_ELAPSED_EXT, query); open = true;
  }
  // The processor's part. More pixels or fewer make no difference to it, so only how often is drawn follows it: never more
  // than half of its time, or the messages of the host and the operator's taps wait behind the picture. This one goes back up:
  // it does not change the look, and a processor is often busy only for a while.
  const RATES = [30, 20, 15, 10], BUSY = 0.5, EASY = 0.35, FRAMES = 20;
  let rate = 0, works = [], work = 0, twice = 0;
  function spent(ms) {
    works.push(ms);
    if (works.length < FRAMES) return;
    works.sort((a, b) => a - b); work = works[FRAMES >> 1]; works = [];
    const to = work * RATES[rate] > BUSY * 1000 ? 1 : rate && work * RATES[rate - 1] < EASY * 1000 ? -1 : 0;
    twice = to && Math.sign(twice) === to ? twice + to : to;
    if (Math.abs(twice) < 2) return;
    rate = Math.min(rate + to, RATES.length - 1); twice = 0;
  }
  function end() { if (open) { gl.endQuery(timer.TIME_ELAPSED_EXT); open = false; } }
  return { begin, end, spent, fps: () => Math.min(STEPS[step].fps, RATES[rate]), bare: () => !!STEPS[step].bare, report: () => 'step ' + step + (last ? ', ' + last.toFixed(1) + ' ms a frame on the graphics chip' : '') + (work ? ', ' + work.toFixed(1) + ' ms on the processor, ' + RATES[rate] + ' a second' : '') };
})();
// Standing, with nobody at the screen, the picture hardly changes: then the map is drawn five
// times a second, which spares the battery. Moving off, a touch, a new line or another view of the
// map is drawn at once.
const STILL_KMH = 0.3, STILL_AFTER_INPUT_MS = 2000, STILL_DRAW_MS = 200;
let _drawnAt = 0, _drawnOf = [];
function mapIsDue(now) {
  const of = [scene, config, skSurface, mapIsDay, pxPerM, pitch, cameraMode, viewTurn, vw, vh];
  const still = lastTick && Math.abs(lastTick.speed) * 3.6 < STILL_KMH && now - _inputAt > STILL_AFTER_INPUT_MS
    && of.every((v, i) => v === _drawnOf[i]);
  if (still && now - _drawnAt < STILL_DRAW_MS) return false;
  _drawnAt = now; _drawnOf = of;
  return true;
}
let _overlayError = '';
function skFrame(ts) {
  // rAF runs at the display's rate; a frame that comes too soon is skipped whole (map and DOM
  // overlays). _frameLast advances by the interval, so the average holds on any refresh rate
  // (30 on a 144 Hz screen); the 2 ms tolerance absorbs rAF jitter.
  noteRaf();
  if (typeof ts === 'number') {
    if (ts < _fullRateUntil) _frameLast = ts;
    else {
      const interval = 1000 / MapLoad.fps(), since = ts - _frameLast;
      if (since < interval - 2) { requestAnimationFrame(skFrame); return; }
      _frameLast = since > interval * 2 ? ts : _frameLast + interval;
    }
  }
  // Client render rate over a ~500 ms window (shown on the GPS-detail card).
  const _now = performance.now();
  if (_fpsT0 === 0) _fpsT0 = _now;
  else { _fpsFrames++; const dt = _now - _fpsT0; if (dt >= 500) { fps = _fpsFrames * 1000 / dt; _fpsFrames = 0; _fpsT0 = _now; } }
  noteFrameStart(_now);      // where the frame's time goes, for the bug report dump (alerts.js)
  const rp = updateCamera(_now); // follow mode + rotation + perspM, once per frame
  maybeSaveView();           // persist tilt/zoom changes (debounced) — issue #35
  sampleCurveMark();         // drop record-curve path dots as the vehicle drives
  noteCameraMs(performance.now() - _now);
  // Under a full card drawer the map isn't seen, so it isn't drawn (a tablet's battery); the
  // first frame after it opens draws from the latest state.
  const _drawn = skSurface && !CardPane.coversMap && mapIsDue(_now);
  if (_drawn) {
    const _t0 = performance.now();
    try { MapLoad.begin(_now); renderSkia(skSurface.getCanvas(), rp); skSurface.flush(); noteDrawMs(performance.now() - _t0); }
    catch (e) { ckStatus = 'render err: ' + (e && e.message || e); }
    finally { MapLoad.end(); }
  }
  // DOM overlays (independent of the GL surface). One that throws must not end the frame
  // loop (a page loaded with a field and a line open could do that before CanvasKit was up):
  // the next frame is always asked for, and an error is reported once per message.
  const _o0 = performance.now();
  try {
    CardPane.render();
    updateLightbarText();
    updateTramLights();
    updatePassHud();
    updateHeadlandHud();
    updateContourAheadHud();
    renderStatusBar();
    renderSimBar();
    renderSectionBar();
    TerminalCard.render();
    renderBottomNav();
    renderSettings();
    renderRightNav();
    renderUTurnIndicator();
    renderAbDotLabels(); // #40 — letters beside the dropped AB/curve points
    renderRoll();
    renderCampad();
    renderCharts();
    renderRollCorr();
    renderTrackGap();
    renderRollTurn();
    renderRoadNav();
    renderOffsetFix();
  } catch (e) {
    const msg = String(e && e.message || e);
    if (msg !== _overlayError) { _overlayError = msg; console.error('[frame] overlay error', e); }
  }
  noteOverlayMs(performance.now() - _o0);
  if (_drawn) MapLoad.spent(performance.now() - _now);
  requestAnimationFrame(skFrame);
}
// Start the connection and CanvasKit only now, with every script loaded: their callbacks reach into all of them.
pageLoaded = true; // and the operator's input (core.js)
transport.start();
// CanvasKit is 7 MB: the browser keeps it, by this name (the beginning of the file's SHA-256: BrokenLoadPageTests). If its loading
// breaks off, it is begun again: the map stayed black for good, with every button working.
const CK_FILE = '?v=bd669c88';
function loadCanvasKit(wait) {
  CanvasKitInit({ locateFile: f => '/vendor/' + f + CK_FILE }).then(ck => {
    CK = ck;
    buildSkPaints();
    recreateSkSurface();
    ckStatus = skSurface ? 'ready (Skia WebGL)' : 'no WebGL surface';
  }, e => {
    ckStatus = 'load error: ' + e.message;
    if (typeof WebAssembly === 'object') setTimeout(loadCanvasKit, wait, Math.min(wait * 2, 5000));
  }).catch(e => { ckStatus = 'load error: ' + e.message; });
}
if (typeof CanvasKitInit === 'function') loadCanvasKit(500);
else ckStatus = 'loader missing';
// How this browser draws (alerts.js, for the bug report dump): once the frame rate has settled,
// then every minute, so a reconnected or long-running page is current too.
setTimeout(sendClientDiag, 10000);
setInterval(sendClientDiag, 60000);
skFrame();
