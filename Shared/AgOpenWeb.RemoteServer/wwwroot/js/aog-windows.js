// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The AgOpenGPS look's windows: what css/look-agopengps-windows.css needs beside the page itself.

// One configuration window as AgOpenGPS's FormConfig (vehicle, tool, display in one column of
// pictures), its menus under the gears and the screen picture, and pictures on the switches. All of
// it only shows with body.look-aog; the controls are the page's own ones.
const AogWindows = (() => {
  const $ = id => document.getElementById(id);
  const icon = n => '/icons/' + n + '.png';
  // Presses another button of the page; the cancel after it lifts the finger again, or the ghost-tap
  // filter (js/map-input.js) would swallow the next press.
  const press = el => {
    el.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    el.dispatchEvent(new PointerEvent('pointercancel'));
  };
  const onPress = (el, fn) => el.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); fn(); });
  const make = (tag, cls, parent) => { const e = document.createElement(tag); e.className = cls; if (parent) parent.append(e); return e; };

  // ---- The configuration window ----
  // The column: AgOpenGPS's groups and pages in its order. tabs = the panel's own tabs to press.
  const GROUPS = [
    { name: tr('Vehicle'), icon: 'Con_VehicleMenu', pages: [
      { name: tr('Vehicle type'), icon: 'ConS_VehicleConfig', panel: 'vehiclecfg', tabs: ['vc-tab-vehicle'], part: 'type' },
      { name: tr('Hitch / Wheelbase / Track'), icon: 'ConS_ImplementHitch', panel: 'vehiclecfg', tabs: ['vc-tab-vehicle'], part: 'dimensions' },
      { name: tr('Antenna'), icon: 'ConS_ImplementAntenna', panel: 'vehiclecfg', tabs: ['vc-tab-vehicle'], part: 'antenna' }] },
    { name: tr('Tool'), icon: 'Con_ImplementMenu', pages: [
      { name: tr('Type'), icon: 'ConS_ImplementConfig', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-type'] },
      { name: tr('Hitch'), icon: 'ConS_ImplementHitch', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-hitch'] },
      { name: tr('Timing'), icon: 'ConS_ImplementSettings', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-timing'] },
      { name: tr('Offset'), icon: 'ConS_ImplementOffset', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-offset'] },
      { name: tr('Pivot'), icon: 'ConS_ImplementPivot', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-pivot'] },
      { name: tr('Sections'), icon: 'ConS_ImplementSection', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-sections'] },
      { name: tr('Switches'), icon: 'ConS_ImplementSwitch', panel: 'toolcfg', tabs: ['tc-tool', 'tcs-switches'] }] },
    { name: tr('GPS'), icon: 'Con_SourcesMenu', pages: [
      { name: tr('Heading'), icon: 'ConS_SourcesHeading', panel: 'vehiclecfg', tabs: ['vc-tab-gps'] },
      { name: tr('Roll'), icon: 'ConS_SourcesRoll', panel: 'vehiclecfg', tabs: ['vc-tab-roll'] }] },
    { name: tr('U-Turn'), icon: 'Con_UTurnMenu', pages: [{ panel: 'toolcfg', tabs: ['tc-uturn'] }] },
    { name: tr('Machine'), icon: 'Con_ModulesMenu', pages: [
      { name: tr('Module'), icon: 'ConS_ModulesMachine', panel: 'toolcfg', tabs: ['tc-machine', 'tcm-module'] },
      { name: tr('Pin Config'), icon: 'ConS_Pins', panel: 'toolcfg', tabs: ['tc-machine', 'tcm-pins'] }] },
    { name: tr('Tram'), icon: 'Con_TramMenu', pages: [{ panel: 'toolcfg', tabs: ['tc-tram'] }] },
    { name: tr('Buttons & Sounds'), icon: 'Con_FeatureMenu', pages: [{ panel: 'screenalerts', part: 'buttons' }] },
    { name: tr('Display'), icon: 'Con_Display', pages: [{ panel: 'screenalerts', part: 'display' }] },
  ];
  const PANELS = {
    vehiclecfg: { nav: 'ln-vehicle', fill: () => populateVehicleCfg(true) },
    toolcfg: { nav: 'ln-vehicle', fill: () => populateToolCfg(true) },
    screenalerts: { nav: 'ln-screenalerts', fill: () => populateScreenAlerts() },
  };
  let current = GROUPS[0].pages[0];
  const groupOf = page => GROUPS.find(g => g.pages.includes(page));
  const isOpen = id => $(id).classList.contains('open');

  function mark() {
    const group = groupOf(current);
    for (const id in PANELS) {
      const panel = $(id);
      panel.dataset.part = current.panel === id && current.part || '';
      for (const b of panel.querySelectorAll('.aog-navbtn')) {
        const g = GROUPS[+b.dataset.group], p = b.dataset.page && g.pages[+b.dataset.page];
        if (p) b.hidden = g !== group;
        b.classList.toggle('active', p ? p === current : g === group);
      }
      panel.querySelector('.aog-cfgtitle').textContent = I18n.text(group.name) + (current.name ? ' – ' + I18n.text(current.name) : '');
    }
  }
  function openPage(page) {
    current = page;
    const p = PANELS[page.panel];
    if (!isOpen(page.panel)) lnOpen(page.panel, p.nav, p.fill);
    for (const t of page.tabs || []) press($(page.panel).querySelector('.cfg-tab[data-tab="' + t + '"]'));
    mark(); footer();
  }
  function footer() {
    const v = profiles && profiles.activeVehicle || '—', t = profiles && profiles.activeTool || '—';
    const metric = !statusBar || statusBar.isMetric !== false;
    for (const f of document.querySelectorAll('.aog-cfgfoot')) {
      f.querySelector('.cf-names').textContent = v + '\n' + t;
      f.querySelector('.cf-units').textContent = metric ? tr('Metric') : tr('Imperial');
      f.querySelector('.cf-width').textContent = config && config.tool ? fmtUnit(config.tool.totalWidth || 0, 'm') : '—';
    }
  }
  function buildPanel(id) {
    const panel = $(id), hdr = panel.querySelector('.ln-hdr');
    const title = document.createElement('span');
    title.className = 'ln-hdr-title aog-cfgtitle aog-only'; title.translate = false;
    hdr.querySelector('.ln-hdr-title').after(title);
    const nav = document.createElement('div');
    nav.className = 'aog-cfgnav aog-only';
    GROUPS.forEach((g, gi) => {
      const add = (o, cls, pi) => {
        const b = make('button', 'aog-navbtn ' + cls, nav), i = make('img', '', b);
        b.dataset.group = gi; if (pi !== undefined) b.dataset.page = pi;
        b.title = o.name; i.src = icon(o.icon); i.alt = o.name;
        onPress(b, () => openPage(pi === undefined ? g.pages[0] : g.pages[pi]));
      };
      add(g, 'top');
      if (g.pages.length > 1) g.pages.forEach((p, pi) => add(p, 'sub', pi));
    });
    hdr.after(nav);
    const foot = document.createElement('div');
    foot.className = 'aog-cfgfoot aog-only';
    make('div', 'cf-names', foot).translate = false;
    for (const [cls, text] of [['cf-units', tr('Units')], ['cf-width', tr('Tool width')]]) {
      const c = make('div', 'cf-item', foot);
      make('span', 'cf-lbl', c).textContent = text; make('b', cls, c);
    }
    panel.append(foot);
  }
  // Screen & Alerts has no pages of its own: its sections are the two of AgOpenGPS (tabBtns, tabDisplay).
  function buildScreenPages() {
    const panel = $('screenalerts'), body = document.createElement('div');
    body.className = 'sa-body';
    let part = 'display';
    for (const el of [...panel.children].slice(1)) {
      // The page marks the labels: their text is already translated here.
      if (el.classList.contains('cfg-label')) part = el.dataset.part || 'display';
      el.dataset.part = part; body.append(el);
    }
    panel.append(body);
  }
  function buildConfig() {
    buildScreenPages();
    const v = $('vc-tab-vehicle');
    for (const el of v.children) if (!el.classList.contains('vc-2col')) el.dataset.part = 'type';
    const two = v.querySelector('.vc-2col');
    two.children[0].dataset.part = 'dimensions'; two.children[1].dataset.part = 'antenna';
    for (const id in PANELS) buildPanel(id);
    // The tick: saves and closes, as FormConfig's. (saveProfile runs first: its listener is older.)
    for (const id of ['vc-save', 'tc-save']) $(id).addEventListener('pointerdown', () => { if (Look.name === 'aog') lnCloseAll(); });
    const ok = make('button', 'ln-savebtn aog-only', $('screenalerts'));
    ok.title = tr('Close'); onPress(ok, lnCloseAll);
    mark();
  }
  // Opened from elsewhere (the hub's buttons, a test): show that panel's page.
  function sync() {
    const id = Object.keys(PANELS).find(isOpen);
    if (!id || current.panel === id) return;
    const page = GROUPS.flatMap(g => g.pages).find(p => p.panel === id && (id !== 'screenalerts' || p.part === 'display'));
    if (Look.name === 'aog') openPage(page); else { current = page; mark(); }
  }
  // A tab pressed by hand in the other look leaves the column where the tab is.
  function follow(e) {
    if (Look.name === 'aog') return;
    const t = e.target.closest('.cfg-tab');
    const page = t && GROUPS.flatMap(g => g.pages).find(p => p.tabs && p.tabs[p.tabs.length - 1] === t.dataset.tab);
    if (page) { current = page; mark(); }
  }

  // ---- Pictures on the switches ----
  const TOGGLE_PICS = {
    'gps.isDualGps': 'Con_SourcesGPSDual', 'gps.rtkLostAlarm': 'Con_SourcesRTKAlarm', 'gps.rtkLostAction': 'AutoSteerOff',
    'roll.isRollInvert': 'ConDa_InvertRoll', 'gps.reverseDetection': 'ConV_RevSteer',
    'tool.isSectionOffWhenOut': 'SectionOffBoundary', 'tool.isHeadlandSectionControl': 'HeadlandSectionOn',
    'tool.isMultiColoredSections': 'SectionMapping', 'tool.isWorkSwitchEnabled': 'HydraulicLiftOff', 'tool.isSteerSwitchEnabled': 'AutoSteerOff',
    'machine.hydraulicLiftEnabled': 'SwitchOn', 'machine.invertRelay': 'ConSt_InvertRelay',
    'tram.display': 'ConT_TramOverrideDisplay', 'tram.outerInverted': 'ConT_TramOverride',
    'autosteer.steerInReverse': 'ConV_RevSteer',
  };
  const CHOICE_PICS = {
    'vehicle.antennaSide:left': 'AntennaLeftOffset', 'vehicle.antennaSide:center': 'AntennaNoOffset', 'vehicle.antennaSide:right': 'AntennaRightOffset',
    'tool.offsetSide:left': 'ToolOffsetNegativeLeft', 'tool.offsetSide:zero': 'SteerZero', 'tool.offsetSide:right': 'ToolOffsetPositiveRight',
    'tool.overlapSide:overlap': 'ToolOverlap', 'tool.overlapSide:zero': 'SteerZero', 'tool.overlapSide:gap': 'ToolGap',
    'tool.pivotSide:ahead': 'ToolHitchPivotOffsetPos', 'tool.pivotSide:zero': 'SteerZero', 'tool.pivotSide:behind': 'ToolHitchPivotOffsetNeg',
    'tool.isWorkSwitchActiveLow:1': 'SwitchActiveClosed', 'tool.isWorkSwitchActiveLow:0': 'SwitchActiveOpen',
    'tool.isWorkSwitchManualSections:0': 'SectionMasterOff', 'tool.isWorkSwitchManualSections:1': 'ManualOff',
    'tool.isSteerSwitchManualSections:0': 'SectionMasterOff', 'tool.isSteerSwitchManualSections:1': 'ManualOff',
    'roll.setZero:1': 'ConDa_RemoveOffset',
  };
  const QUICK_PICS = { boundaryEdge: 'BoundaryMakeLine', boundaryCurve: 'BoundaryCurveLine', latLonHeading: 'ABLatLonHeading',
    latLonAB: 'ABLatLonLatLon', recordPivot: 'ABPivot', latLonPivot: 'ABPivotCircle' };
  function setPic(el, src) { el.classList.add('aog-pic'); el.style.setProperty('--pic', 'url(' + src + ')'); }
  function buildPictures() {
    const panels = ['vehiclecfg', 'toolcfg', 'autosteercfg'].map($);
    for (const panel of panels) {
      for (const b of panel.querySelectorAll('.cfg-tgl[data-key]')) {
        const card = b.closest('.as-togcard, .vc-diagrow'), own = card && card.querySelector('img');
        const src = TOGGLE_PICS[b.dataset.key] ? icon(TOGGLE_PICS[b.dataset.key]) : own && own.getAttribute('src');
        if (!src) continue;
        setPic(b, src);
        if (own) own.classList.add('aog-hide');
      }
      for (const b of panel.querySelectorAll('[data-key][data-val]')) {
        const n = CHOICE_PICS[b.dataset.key + ':' + b.dataset.val];
        if (!n) continue;
        setPic(b, icon(n));
        const row = b.closest('.vc-diagrow');
        if (row && b.dataset.key !== 'vehicle.antennaSide') row.querySelector('img').classList.add('aog-hide');
      }
      // A label and its box belong together: over one another, side by side with the next pair.
      for (const box of panel.querySelectorAll('.cfg-grid, .vc-fieldcol'))
        for (const l of box.querySelectorAll(':scope > label')) {
          const c = l.nextElementSibling;
          if (!c) continue;
          const cell = document.createElement('div'); cell.className = 'aog-cell';
          l.before(cell); cell.append(l, c);
        }
    }
    setPic($('vc-rollzero'), icon('ConDa_RollSetZero'));
    for (const b of document.querySelectorAll('.dlg-mode[data-qab]'))
      if (QUICK_PICS[b.dataset.qab]) {
        const i = document.createElement('img'); i.className = 'aog-ic'; i.alt = ''; i.src = icon(QUICK_PICS[b.dataset.qab]);
        b.querySelector('.dlg-bigtxt, img').classList.add('aog-hide'); b.prepend(i);
      }
    for (const b of document.querySelectorAll('#vehtoolhub .hub-cbtn')) b.title = b.textContent;
  }

  // ---- The menus under the pictures at the left ----
  function wireMenus() {
    onPress($('vm-tiltdown'), () => { pitch = Math.min(MAX_PITCH, pitch + PITCH_STEP); });
    onPress($('vm-tiltup'), () => { pitch = Math.max(0, pitch - PITCH_STEP); });
    const view = (mode, tilt) => () => {
      cameraMode = mode; pitch = tilt; viewTurn = 0;
      const rp = renderPose(); if (rp) { camE = rp.e; camN = rp.n; }
      renderCampad();
    };
    onPress($('vm-3d'), view(1, MAX_PITCH)); onPress($('vm-2d'), view(1, 0)); onPress($('vm-n2d'), view(0, 0));
    onPress($('vm-daynight'), () => transport.send('display.toggleTheme'));
    onPress($('vm-grid'), () => cfgSend('display.gridVisible', cfgGet('display.gridVisible') ? '0' : '1'));
    onPress($('vm-display'), () => openPage(GROUPS[GROUPS.length - 1].pages[0]));
    const hub = () => lnOpen('vehtoolhub', 'ln-vehicle', refreshHub);
    onPress($('st-config'), () => openPage(GROUPS[0].pages[0]));
    onPress($('st-steer'), () => press($('ln-autosteer')));
    onPress($('st-hub'), hub); onPress($('fm-hub'), hub);
    onPress($('st-viewsettings'), () => press($('fm-viewsettings')));
    onPress($('st-hotkeys'), () => press($('fm-hotkeys')));
    onPress($('st-gpsdata'), () => { lnCloseAll(); press($('sb-fixbtn')); });
    onPress($('vth-cancel'), lnCloseAll);
    for (const [from, to] of [['fo-iso', 'fj-iso'], ['fo-kml', 'fj-kml'], ['fo-existing', 'fj-fromexisting'], ['fo-new', 'fj-newfield']])
      onPress($(from), () => press($(to)));
    // The date and the time added to a new field's name (FormFieldDir).
    for (const row of document.querySelectorAll('.aog-stamps')) {
      const input = $(row.dataset.for);
      for (const [n, text, value] of [['JobNameCalendar', tr('Add the date to the name'), isoDate], ['JobNameTime', tr('Add the time to the name'), isoTime]]) {
        const b = make('button', 'aog-stamp', row), i = make('img', '', b);
        b.title = text; i.src = icon(n); i.alt = text;
        onPress(b, () => { input.value = (input.value ? input.value + ' ' : '') + value(); });
      }
    }
  }

  // A narrow screen, or a big UI size on a usual one: the windows' halves go under one another.
  function fit() { document.body.classList.toggle('aog-narrow', innerWidth / uiZoom < 900); }

  buildConfig(); buildPictures(); wireMenus(); fit();
  addEventListener('resize', fit);
  for (const id in PANELS) {
    $(id).addEventListener('pointerdown', follow, true);
    new MutationObserver(() => { if (isOpen(id)) { sync(); footer(); } }).observe($(id), { attributes: true, attributeFilter: ['class'] });
  }
  return { refresh() { fit(); if (Object.keys(PANELS).some(isOpen)) footer(); } };
})();
