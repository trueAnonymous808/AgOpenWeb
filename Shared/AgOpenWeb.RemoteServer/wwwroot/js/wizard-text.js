// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// The steer wizard's texts, and the host's notices and questions, come from the host in English: titles,
// descriptions, hints and results, refusals and warnings, with their figures already in them. Tools/i18n-extract.py puts every sentence of
// them in en.json, a figure or a word that varies as {0}, {1}…; here each sentence is looked up, and
// one with figures is matched to its template and filled in. A sentence not known stays in English.
// The split must be the same as sentences() in the tool.
const WZ_SENTENCE = /(?<=[^\d\s}][.!?…])\s+/;
let _wzTplDict = null, _wzTpls = [];
function wzTemplates(dict) {
  if (dict !== _wzTplDict) {
    _wzTplDict = dict;
    _wzTpls = Object.keys(dict).filter(k => k.includes('{0}') && dict[k]).map(k => ({
      key: k,
      re: new RegExp('^' + k.split(/\{\d\}/).map(s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('(.*?)') + '$'),
      order: [...k.matchAll(/\{(\d)\}/g)].map(m => +m[1]),
    })).sort((a, b) => b.key.length - a.key.length); // the most particular first
  }
  return _wzTpls;
}
function wizardText(text) {
  const dict = I18n.dict;
  if (!dict || !text) return text || '';
  // A value that is itself words ("right", "the WAS zero, the roll zero", "AutoSteer and the sections"),
  // or a reason with figures of its own.
  const value = v => {
    if (dict[v]) return dict[v];
    const words = v.split(/(, | and )/); // tr('and') tr('the sections') tr('vehicle') tr('tool') tr('Pressure') tr('Current')
    if (words.length > 1 && words.every((w, i) => i % 2 || dict[w]))
      return words.map((w, i) => (i % 2 ? (w === ', ' ? w : ' ' + (dict.and || 'and') + ' ') : dict[w])).join('');
    const whole = sentence(v);
    return whole !== v ? whole : v.split(', ').map(w => dict[w] || w).join(', ');
  };
  const sentence = s => {
    if (!s.trim()) return s;
    if (dict[s]) return dict[s];
    if (s.endsWith(':') && dict[s.slice(0, -1)]) return dict[s.slice(0, -1)] + ':';
    for (const t of wzTemplates(dict)) {
      const m = t.re.exec(s);
      if (!m) continue;
      const vals = [];
      // What stands between quotes is a name the operator gave: never translated.
      const parts = t.key.split(/\{\d\}/);
      t.order.forEach((n, i) => { vals[n] = /['"]$/.test(parts[i]) ? m[i + 1] : value(m[i + 1]); });
      return dict[t.key].replace(/\{(\d)\}/g, (all, n) => (vals[n] === undefined ? all : vals[n]));
    }
    // "What: how it is" (a sensor's name and its state).
    const c = s.indexOf(': ');
    if (c > 0 && dict[s.slice(0, c)]) {
      const dot = s.endsWith('.') ? '.' : '', rest = s.slice(c + 2, s.length - dot.length), done = value(rest);
      if (done !== rest) return dict[s.slice(0, c)] + ': ' + done + dot;
    }
    return s;
  };
  // A value may itself end a sentence ("Not tested: the WAS zero. AutoSteer…"): what is not found
  // alone is tried together with what follows it.
  const line = parts => {
    const out = [];
    for (let i = 0; i < parts.length;) {
      let n = 1, done = parts[i];
      for (; i + n <= parts.length; n++) {
        const src = parts.slice(i, i + n).join(' ');
        done = sentence(src);
        if (done !== src) break;
      }
      if (i + n > parts.length) { n = 1; done = parts[i]; }
      out.push(done);
      i += n;
    }
    return out.join(' ');
  };
  return text.split('\n').map(l => line(l.split(WZ_SENTENCE))).join('\n');
}

// A notice from the host: sentences with their values apart (js/operator-text.js), or plain English.
function hostText(msg) {
  const done = operatorText(msg);
  return done === msg ? wizardText(msg) : done;
}

// A profile's summary in the vehicle/tool picker: lines of "Label: value" from the host
// (ConfigurationService.FormatVehicle / FormatTool). The words it uses, for en.json:
//   tr('Type') tr('Wheelbase') tr('Track width') tr('Antenna height') tr('Antenna pivot') tr('Antenna offset')
//   tr('Max steer angle') tr('Width') tr('Overlap') tr('Offset') tr('Sections') tr('Min coverage') tr('Attach')
//   tr('Tractor') tr('Harvester') tr('FourWD') tr('Front fixed') tr('Rear fixed') tr('Trailing')
function profileText(text) {
  const dict = I18n.dict;
  if (!dict || !text) return text || '';
  return text.split('\n').map(l => {
    const i = l.indexOf(': ');
    return i < 0 ? l : (dict[l.slice(0, i)] || l.slice(0, i)) + ': ' + (dict[l.slice(i + 2)] || l.slice(i + 2));
  }).join('\n');
}
