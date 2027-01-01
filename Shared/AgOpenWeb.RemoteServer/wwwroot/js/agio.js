// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// AgIO's windows, opened from Network IO: the module configurator (firmware on the Teensy, receiver setup), the ISOBUS
// task controller, the serial ports with their monitor and the UDP monitor. The host does the work (AgIoRemote, over POST /agio); an open window asks twice a second.

const AgIo = (() => {
  const $ = id => document.getElementById(id), T = I18n.text;

  // What the host writes in its log and asks (ModuleConfigurator, TaskControllerProcess), for the translation: "text: value".
  const HOST = [tr('Downloading the list of firmwares...'), tr('Download failed - the saved list is used'), tr('Downloaded'), tr('Firmwares on this device'),
    tr('Choose a firmware first'), tr('Not downloaded yet: download the list first'), tr('Bootloader requested'), tr('Could not open'),
    tr('Write this firmware to the Teensy?'), tr('Do not unplug it or switch it off while writing.'), tr('Firmware written'), tr('Failed'),
    tr('No module answered over the network: the first time the firmware goes on over USB'), tr('On the module now'), tr('Selected'),
    tr('Note: this firmware has no network update - later ones will need USB again'), tr('This firmware seems to be for another board'),
    tr('This firmware seems to be for another board than the one on the module.'),
    tr('A firmware for another board uses other pins: the steering motor may not work or may move unexpectedly. Write it anyway?'),
    tr('Write this firmware to the module over the network?'),
    tr('The tractor must stand, autosteer off. While it installs (about 30 seconds at the end) do not switch the module off: then it can only be programmed over USB again.'),
    tr('Sent and checked; the module installs it and restarts'), tr('The module has not answered yet - if it stays silent, program it over USB'),
    tr('The module is back'), tr('The module runs the new firmware'), tr('The module runs another firmware than the one sent - the update did not take'),
    tr('Not now: stop the tractor and switch autosteer off first'), tr('Skipped'), tr('No way to the receiver: no module network'),
    tr('No answer: is the modified firmware on the Teensy?'), tr('This setting is for another receiver'), tr('The setting could not be read'),
    tr('Taken'), tr('Not confirmed'), tr('Press Save in the receiver to keep it after switching off'), tr('Saved in the receiver'), tr('Saving not confirmed'),
    tr('Not sent: the baud rate to the module must stay as it is'), tr('Sending'), tr('Writing'), tr('Making room on the module'),
    tr('Checking and installing on the module'), tr('Installing: do not switch off for 30 seconds'), tr('Done: the Teensy starts the new firmware'),
    tr('Waiting for the Teensy bootloader (press the button on the Teensy if it does not come)'), tr('No Teensy in bootloader mode found on USB'),
    tr('AOG-TaskController is not installed'), tr('The new version was not installed'), tr('Stopped: the module keeps its firmware (nothing was installed)'),
    tr('A piece was not confirmed - the module keeps its firmware'), tr('The module refused'), tr('No network to the module'),
    tr('autosteer is on or the tractor is moving - stop and switch autosteer off first (nothing was changed)')];
  function host(line) {
    const whole = T(line);
    if (whole !== line) return whole;
    const cut = /^(.+?)(: | (?=\d))([\s\S]*)$/.exec(line);
    return cut && T(cut[1]) !== cut[1] ? T(cut[1]) + cut[2] + host(cut[3]) : line;
  }
  const hostText = text => text.split('\n').map(host).join('\n');

  async function ask(what, arg) {
    try {
      const r = await fetch('/agio?' + new URLSearchParams({ client: myClientId || '', what }), { method: 'POST', body: arg == null ? '' : String(arg) });
      if (r.ok) return await r.json();
      if (r.status === 403) showToast(T(tr('View only: another screen has control')));
    } catch { /* the next look tells */ }
    return null;
  }
  const act = async (what, arg) => { await ask(what, arg); if (now) now.look(); };

  // A list of lines that grows at its end and stays at its end while the operator has not scrolled up.
  function addLines(box, lines, dated) {
    if (!lines.length) return;
    const end = box.scrollTop + box.clientHeight >= box.scrollHeight - 30;
    for (const l of lines) {
      const m = dated && /^(\d\d:\d\d:\d\d {2})([\s\S]*)$/.exec(l), row = document.createElement('div');
      row.textContent = m ? m[1] + host(m[2]) : l;
      box.append(row);
    }
    while (box.childElementCount > 1000) box.firstElementChild.remove();
    if (end) box.scrollTop = box.scrollHeight;
  }
  const options = (sel, list, keep) => {
    const key = JSON.stringify(list);
    if (sel.dataset.key === key) return;
    const old = keep || sel.value;
    sel.dataset.key = key;
    sel.replaceChildren(...list.map(([v, t]) => new Option(t, v)));
    if (list.some(([v]) => String(v) === old)) sel.value = old;
  };

  // ---- the module configurator ----
  const cfg = {
    panel: 'agiocfg', next: 0, chosen: '', listKey: '', asked: null, usb: false,
    async look() {
      const s = await ask('cfg.look', cfg.next);
      if (!s) return;
      if (s.next < cfg.next) { cfg.next = 0; $('ac-log').replaceChildren(); return; }   // the host was started again
      addLines($('ac-log'), s.log, true);
      cfg.next = s.next;
      const busy = !!s.job, key = JSON.stringify(s.firmwares);
      if (key !== cfg.listKey) { cfg.listKey = key; cfg.show(s.firmwares); }
      options($('ac-com'), s.serialPorts.map(p => [p, p]));
      options($('ac-preset'), s.presets.map(p => [p, p]));
      $('ac-usbbox').hidden = !s.usb;
      $('ac-receiver').textContent = s.receiver || '?';
      for (const b of document.querySelectorAll('#ac-port button')) b.classList.toggle('active', +b.dataset.v === s.port);
      for (const b of document.querySelectorAll('#agiocfg .ac-do')) b.disabled = busy || !iHoldControl;
      $('ac-stop').disabled = !busy || !iHoldControl;
      $('ac-bar').style.width = Math.round(s.progress * 100) + '%';
      $('ac-status').textContent = s.status ? host(s.status) : '';
      $('ac-keep').hidden = !s.writing;
      if (s.question && s.question !== cfg.asked && iHoldControl) {
        cfg.asked = s.question;
        let yes = false;
        showConfirm(tr('Module configurator'), hostText(s.question), () => { yes = true; }, () => { ask('cfg.reply', yes ? '1' : '0'); });
      }
      if (!s.question) cfg.asked = null;
    },
    show(list) {
      const box = $('ac-list');
      box.replaceChildren(...list.map(f => {
        const row = document.createElement('button'), name = document.createElement('b'), group = document.createElement('small');
        row.className = 'ac-fw' + (f.modified ? ' ours' : '') + (String(f.id) === cfg.chosen ? ' chosen' : '');
        name.textContent = (f.modified ? '★ ' : '') + f.name;
        group.textContent = f.group + (f.available ? '' : ' · ' + T(tr('not downloaded')));
        row.append(name, group);
        row.onclick = () => { cfg.chosen = String(f.id); for (const x of box.children) x.classList.toggle('chosen', x === row); };
        return row;
      }));
      if (!list.length) box.append(Object.assign(document.createElement('div'), { className: 'sa-hint', textContent: T(tr('No list yet: press "Download / update list". It needs the internet once; the files stay on this device.')) }));
    },
  };
  for (const [id, what, arg] of [['ac-refresh', 'refresh'], ['ac-net', 'net', () => cfg.chosen], ['ac-usbgo', 'usb', () => cfg.chosen + '|' + $('ac-com').value],
    ['ac-boot', 'bootloader', () => $('ac-com').value], ['ac-detect', 'detect'], ['ac-send', 'preset', () => $('ac-preset').value], ['ac-save', 'save'],
    ['ac-cmdgo', 'command', () => $('ac-cmd').value], ['ac-stop', 'stop']])
    $(id).addEventListener('pointerdown', e => { e.stopPropagation(); if (!$(id).disabled) act('cfg.' + what, arg ? arg() : ''); });
  for (const b of document.querySelectorAll('#ac-port button')) b.addEventListener('pointerdown', e => { e.stopPropagation(); if (!b.disabled) act('cfg.port', b.dataset.v); });
  for (const w of ['#agiocfg', '#agiocom']) for (const b of document.querySelectorAll(w + ' .cfg-tab')) b.addEventListener('pointerdown', e => {
    e.stopPropagation();
    for (const x of document.querySelectorAll(w + ' .cfg-tab')) { x.classList.toggle('active', x === b); $(x.dataset.page).hidden = x !== b; }
  });

  // ---- ISOBUS ----
  const iso = {
    panel: 'agioiso', next: 0, adapters: [], offer: false,
    // Each time the window is opened: is there a newer one? Then it is asked once.
    opened() { iso.offer = iHoldControl; if (iHoldControl) ask('iso.check'); },
    update(s) {
      showConfirm(tr('ISOBUS'), tr('There is a new AOG-TaskController: {newest} (here: {version}). Download and install it?', { newest: s.newest, version: s.version || '–' })
        + (s.running ? '\n' + T(tr('It stops while it is changed, and the implement\'s section control with it.')) : ''), () => act('iso.update'));
    },
    async look() {
      const s = await ask('iso.look', iso.next);
      if (!s) return;
      if (s.next < iso.next) { iso.next = 0; $('ai-log').replaceChildren(); return; }
      addLines($('ai-log'), s.log.map(l => host(l)), false);
      iso.next = s.next;
      iso.adapters = s.adapters;
      iso.last = s;
      if (iso.offer && s.isNewer && !s.update && iHoldControl) { iso.offer = false; iso.update(s); }
      $('ai-version').textContent = s.update === 'downloading' ? T(tr('Downloading...')) + ' ' + Math.round(s.progress * 100) + '%'
        : s.update === 'installing' ? tr('Installing: Windows may ask for permission on the computer itself')
        : s.updateError ? T(s.updateError) : s.version ? tr('Version {version}', { version: s.version }) : '';
      $('ai-update').hidden = !s.isNewer; $('ai-update').disabled = !!s.update || !iHoldControl;
      $('ai-get').hidden = s.installed;
      $('ai-get-text').textContent = s.supported ? tr('AOG-TaskController is not installed. Download it from:') : tr('AOG-TaskController runs on a computer, not on this device.');
      $('ai-use').hidden = !s.installed;
      options($('ai-adapter'), s.adapters.map(a => [a.name, a.name]));
      if (document.activeElement !== $('ai-adapter')) $('ai-adapter').value = s.adapter;
      const channels = (s.adapters.find(a => a.name === s.adapter) || { channels: 1 }).channels;
      options($('ai-channel'), Array.from({ length: channels }, (_, i) => [i + 1, s.adapter === 'SocketCAN' ? 'can' + i : String(i + 1)]));
      if (document.activeElement !== $('ai-channel')) $('ai-channel').value = s.channel;
      $('ai-channel-of').hidden = !channels; $('ai-address-of').hidden = !!channels;   // one on the network has an address
      if (document.activeElement !== $('ai-address')) $('ai-address').value = s.address;
      $('ai-adapter').disabled = $('ai-channel').disabled = $('ai-address').disabled = s.running || !iHoldControl;
      $('ai-start').hidden = s.running || s.again; $('ai-stop').hidden = !s.running && !s.again;
      $('ai-start').disabled = $('ai-stop').disabled = !iHoldControl;
      $('ai-dot').style.background = s.running ? (statusBar && statusBar.isobus ? '#22c55e' : '#f59e0b') : s.again ? '#ef4444' : '#6b7280';
      $('ai-state').textContent = s.again ? tr('It ended, and is started again soon') : !s.running ? tr('Stopped') : statusBar && statusBar.isobus ? tr('Running, heard on the network') : tr('Running');
      $('ai-silent').hidden = !s.busSilent;
    },
  };
  $('ai-vt').addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); Vt.open(); });
  $('ai-start').addEventListener('pointerdown', e => { e.stopPropagation(); act('iso.start'); });
  $('ai-stop').addEventListener('pointerdown', e => { e.stopPropagation(); act('iso.stop'); });
  $('ai-update').addEventListener('pointerdown', e => { e.stopPropagation(); if (iso.last && !$('ai-update').disabled) iso.update(iso.last); });
  $('ai-adapter').onchange = () => { $('ai-adapter').blur(); act('iso.choose', $('ai-adapter').value + '|1'); };
  $('ai-channel').onchange = () => { $('ai-channel').blur(); act('iso.choose', $('ai-adapter').value + '|' + $('ai-channel').value); };

  $('ai-address').onchange = () => act('iso.choose', $('ai-adapter').value + '|1|' + $('ai-address').value);

  // ---- the serial ports ----
  const LINKS = { gps: tr('GPS receiver'), steer: tr('Steer module'), machine: tr('Machine module'), imu: tr('IMU module'), rtcm: tr('Corrections out'), radio: tr('Correction radio'), terminal: tr('Implement terminal') };
  const kb = n => n < 1024 ? n + ' B' : n < 1048576 ? (n / 1024).toFixed(1) + ' kB' : (n / 1048576).toFixed(1) + ' MB';
  const com = {
    panel: 'agiocom', rows: {}, next: 0, on: false,
    row(use) {
      const box = document.createElement('div'), dot = document.createElement('span'), name = document.createElement('span');
      const port = document.createElement('select'), baud = document.createElement('select'), on = document.createElement('button'), note = document.createElement('small');
      box.className = 'am-row'; dot.className = 'nio-dot'; name.className = 'nio-mod'; name.textContent = LINKS[use];
      for (const s of [port, baud]) { s.className = 'cfg-sel'; s.setAttribute('translate', 'no'); }
      const kinds = use === 'terminal';   // the implement's: which one it is, in the place of the speed
      port.title = tr('Port'); baud.title = kinds ? tr('Implement terminal') : tr('Baud rate');
      on.className = 'cfg-act';
      box.append(dot, name, ...(kinds ? [baud, port] : [port, baud]), on, note);
      box.classList.toggle('wide', kinds);
      const set = async isOn => {
        port.blur(); baud.blur();
        const done = await ask('com.set', (kinds ? [use, port.value, 0, isOn ? 1 : 0, baud.value] : [use, port.value, baud.value || 0, isOn ? 1 : 0]).join('|'));
        if (isOn && done === false) showToast(T(port.value ? tr('Another line uses this port already') : tr('Choose a port first')));
        com.look();
      };
      const isOn = () => on.classList.contains('active');
      on.addEventListener('pointerdown', e => { e.stopPropagation(); if (!on.disabled) set(!isOn()); });
      port.onchange = baud.onchange = () => set(isOn());
      $('am-rows').append(box);
      return com.rows[use] = { box, dot, port, baud, on, note };
    },
    async look() {
      if (!$('am-mon').hidden) { com.listen(); return; }
      const s = await ask('com.look');
      if (!s) return;
      $('am-none').hidden = s.supported;
      for (const l of s.links) {
        const r = com.rows[l.use] || com.row(l.use);
        const ports = s.ports.includes(l.port) || !l.port ? s.ports : [l.port, ...s.ports];   // unplugged now
        const any = l.use === 'terminal';   // it may be looked for
        options(r.port, [any ? ['auto', T(tr('Automatic'))] : ['', '—'], ...ports.filter(p => p !== 'auto').map(p => [p, p])]);
        const speeds = [...new Set([...s.bauds, ...(l.baud ? [l.baud] : [])])].sort((a, b) => a - b).map(b => [b, String(b)]);
        options(r.baud, l.use === 'terminal' ? [['auto', T(tr('Automatic'))], ...s.terminals.map(t => [t.id, t.name + ' – ' + (t.seen ? T(tr('seen working by others')) : T(tr('not tried yet')))])] : l.use === 'rtcm' || l.use === 'radio' ? speeds : [[0, T(tr('Automatic'))], ...speeds]);
        if (document.activeElement !== r.port) r.port.value = l.port;
        if (document.activeElement !== r.baud) r.baud.value = l.use === 'terminal' ? l.terminal : l.baud;
        r.on.textContent = l.on ? tr('On') : tr('Off');
        r.on.classList.toggle('active', l.on);
        r.port.disabled = r.baud.disabled = r.on.disabled = !iHoldControl || !s.supported;
        r.dot.style.background = !l.on ? '#6b7280' : !l.open ? '#ef4444' : l.hears || l.use === 'rtcm' ? '#22c55e' : '#f59e0b';
        r.note.textContent = !l.on ? '' : any && l.port === 'auto' && !l.hears ? T(l.foundPort ? tr('Looking for the terminal') : tr('No free serial port: plug the adapter in')) + (l.foundPort ? ': ' + l.foundPort : '')
          : !l.open && !l.error ? T(tr('Opening...')) : l.error && !l.open ? T(tr('Not open')) + ': ' + l.error
          : (l.hears || l.use === 'rtcm' ? '' : T(tr('nothing understood yet')) + ' · ') + (l.foundPort ? l.foundPort + ' · ' : '') + (l.foundTerminal ? l.foundTerminal + ' · ' : '') + (l.foundBaud ? l.foundBaud + ' · ' : '') + '↓ ' + kb(l.bytesIn) + '  ↑ ' + kb(l.bytesOut);
        r.note.classList.toggle('am-bad', l.on && !l.open && !!l.error);
      }
      if (document.activeElement !== $('am-freq')) $('am-freq').value = s.frequency;
      $('am-freq').disabled = $('am-freqset').disabled = !iHoldControl || !s.supported;
      $('am-idle').hidden = !(s.radioIdle && s.links.some(l => l.use === 'radio' && l.on));
      options($('am-mport'), s.ports.map(p => [p, p]));
      options($('am-mbaud'), s.bauds.slice().sort((a, b) => a - b).map(b => [b, String(b)]), '115200');
    },
    async listen() {
      if (!com.on || !$('am-mport').value) return;
      if (!iHoldControl) { com.on = false; $('am-mon-on').classList.remove('active'); return; }
      const s = await ask('com.watch', [com.next, $('am-mport').value, $('am-mbaud').value].join('|'));
      if (!s) return;
      $('am-merror').hidden = !s.error; $('am-merror').textContent = s.error;
      if (s.next < com.next) { com.next = 0; return; }
      addLines($('am-log'), s.log, false);
      com.next = s.next;
    },
  };
  $('am-freqset').addEventListener('pointerdown', async e => {
    e.stopPropagation();
    if ($('am-freqset').disabled) return;
    const sent = await ask('com.channel', $('am-freq').value);
    $('am-freq').blur();
    if (sent != null) showToast(T(sent ? tr('Channel sent to the radio') : tr('Not sent: is the radio\'s port on, and the channel right?')));
    com.look();
  });
  $('am-mon-on').addEventListener('pointerdown', e => {
    e.stopPropagation();
    if (!iHoldControl) { showToast(T(tr('View only: another screen has control'))); return; }
    com.on = !com.on; $('am-mon-on').classList.toggle('active', com.on);
  });
  $('am-clear').addEventListener('pointerdown', e => { e.stopPropagation(); $('am-log').replaceChildren(); });

  // ---- the UDP monitor ----
  const udp = {
    panel: 'agioudp', next: 0, on: true, nmea: false,
    async look() {
      if (!udp.on) return;
      const s = await ask('udp.look', udp.next + (udp.nmea ? '|nmea' : ''));
      if (!s) return;
      if (s.next < udp.next) { udp.next = 0; return; }
      addLines($('au-log'), s.log, false);
      udp.next = s.next;
    },
  };
  const toggled = (id, on) => $(id).classList.toggle('active', on);
  $('au-on').addEventListener('pointerdown', e => { e.stopPropagation(); udp.on = !udp.on; toggled('au-on', udp.on); });
  $('au-nmea').addEventListener('pointerdown', e => { e.stopPropagation(); udp.nmea = !udp.nmea; toggled('au-nmea', udp.nmea); });
  $('au-clear').addEventListener('pointerdown', e => { e.stopPropagation(); $('au-log').replaceChildren(); });
  $('au-guide').addEventListener('pointerdown', e => { e.stopPropagation(); const g = $('au-pgns'); g.hidden = !g.hidden; toggled('au-guide', !g.hidden); });
  $('au-save').addEventListener('pointerdown', e => {
    e.stopPropagation();
    const a = document.createElement('a');
    a.href = URL.createObjectURL(new Blob([[...$('au-log').children].map(r => r.textContent).join('\n')], { type: 'text/plain' }));
    a.download = 'udp-log.txt'; a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 1000);
  });

  // ---- opening and looking ----
  let now = null, looking = false;
  function open(w) { now = w; if (w.opened) w.opened(); lnOpen(w.panel, 'ln-network', () => w.look()); }
  setInterval(async () => {
    if (!now || looking) return;
    if (!$(now.panel).classList.contains('open')) { now = null; return; }
    looking = true;
    try { await now.look(); } finally { looking = false; }
  }, 500);
  for (const [id, w] of [['nio-cfg', cfg], ['nio-iso', iso], ['nio-com', com], ['nio-udp', udp]]) $(id).addEventListener('pointerdown', e => { e.stopPropagation(); open(w); });
  for (const b of document.querySelectorAll('.agio-back')) b.addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('networkio', 'ln-network', renderNetworkIo); });
  for (const id of ['nio-net', 'nio-net-warn']) $(id).addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('agionet', 'ln-network', renderNetworkIo); });
  $('nio-ntrip').addEventListener('pointerdown', e => { e.stopPropagation(); openNtripSettings(); });
  $('nio-gpsdata').addEventListener('pointerdown', e => { e.stopPropagation(); lnOpen('systemdata', 'ln-network', renderSystemData); });
  $('nio-log').addEventListener('pointerdown', e => { e.stopPropagation(); logViewerParent = 'networkio'; lnOpen('logviewer', 'ln-network', renderLogViewer); });
  return { host, ask };
})();
