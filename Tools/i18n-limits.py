#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Keep translated labels inside the English layout: character limits for Weblate, and a
pixel check for CI.

Opens every panel, tab, dialog and flyout of the running web client in English. For each
text that is a key in i18n/en.json and shows as a label (one line, at most 40
characters), it puts other text in its place and sees whether that still fits: the label
stays on one line inside its box, and nothing else on the screen moves up or down,
changes height, is squeezed narrower or pushed off the screen (sliding sideways is fine,
as is a panel growing within the screen, and so are the few pixels up or down that the
taller fonts of Chinese, Japanese or Tamil add to a line). Sentences (several lines, or
longer than 40 characters) are left out: their boxes grow. Text the sweep can't reach (toasts, list
rows, later wizard steps) is left out too.

  (default)   measure: sample text of growing length gives each label's room in
              characters, never less than the English; written to Tools/i18n-limits.json
  --push      give each English source string on Weblate the flag max-length:<limit> from
              that file (and take it off strings without one). The check warns translators;
              don't add it to the component's enforced checks: characters are too rough for
              short words, and every translation over its limit would lose its approval.
              CI pushes after each merge to develop (.github/workflows/i18n-limits.yml).
              Token: $WEBLATE_TOKEN or ~/.weblate-token.
  --check     every language with translations: each label's translation must fit, in
              pixels. Translations listed in Tools/i18n-fit-baseline.json (known, waiting
              for the translator) are reported but don't fail; a listed one that fits now
              gets a warning to take it out. CI runs this with Roboto as the system font
              (the Android tablets'), so make the baseline there or in the same setup
              (see the translations-fit job): --write-baseline rewrites it.
  --overflow  every screen wholly in every language, at a screen's, a small tablet's and a
              phone's size: no text is cut off, runs over its button or its window, or lies
              on another. A label that only takes a second line is no fault here, and there
              is no list of known ones. CI runs this too.

Characters only approximate width, so a translation within its limit can still fail
--check; the limits were measured with macOS's wider system font, which keeps that rare.

Needs the app running (headless, a scratch data dir) and Playwright:
  AGOPENWEB_DATA=/tmp/aow Platforms/AgOpenWeb.Desktop/bin/Debug/net10.0/AgOpenWeb.Desktop --headless
  pip install playwright && playwright install chromium

Usage:
  Tools/i18n-limits.py [--url http://localhost:5174/] [--size 1280x800] [--out FILE]
  Tools/i18n-limits.py --push [FILE]
  Tools/i18n-limits.py --check | --write-baseline | --overflow
"""
import argparse
import json
import os
import re
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
I18N = ROOT / "Shared/AgOpenWeb.RemoteServer/wwwroot/i18n"
LIMITS = ROOT / "Tools/i18n-limits.json"            # what --push sends to Weblate
BASELINE = ROOT / "Tools/i18n-fit-baseline.json"   # translations known not to fit
WEBLATE = "https://hosted.weblate.org/api/"
SOURCE_UNITS = WEBLATE + "translations/agopengps/agopenweb/en/units/"
LABEL_MAX = 40      # longer English text is a sentence
MARGIN = 0          # characters kept spare: none, the sample measures about as wide as German
SAMPLE = ("Lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor "
          "incididunt ut labore et dolore magna aliqua Ut enim ad minim veniam quis nostrud "
          "exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat")

# Every screen to measure: [name, js that shows it, root selector or null].
# A tab is pressed as a finger presses it, down then up: a pointer pressed again with no release
# between is a ghost press to the page (js/map-input.js), which dropped every second tab. A tab
# inside another tab's page (Tool's Type ... Switches, Machine's Module and Pin Config) has that
# tab pressed first, and AutoSteer's right-hand tabs show only with the panel at Full width. A tab
# that is still not on the screen fails the run, rather than measuring the page shown before it.
# AgIO's windows name a tab's page in data-page; the USB stick's two tabs turn the same list round
# and name none, so there the window itself has to be on the screen.
PRESS_TAB_JS = r"""
function pressTab(b) {
  const panel = b.closest('.ln-panel'), body = b.parentElement.closest('.cfg-body');
  if (body && body.id) pressTab(panel.querySelector(`.cfg-tab[data-tab="${body.id}"]`));
  if (b.closest('.as-right')) panel.classList.add('expanded');
  for (const type of ['pointerdown', 'pointerup']) b.dispatchEvent(new PointerEvent(type, {bubbles: true}));
  const id = b.dataset.tab || b.dataset.page, page = id ? document.getElementById(id) : panel;
  if (!b.classList.contains('active') || !page || page.hidden || !page.getClientRects().length)
    throw new Error(`tab not shown: ${panel.id} / ${b.title || b.textContent.trim()}`);
}"""

SURFACES_JS = r"""
() => {
  const out = [['main screen', 'lnCloseAll(); closeDialog();', null]];
  for (const p of LN_NAV_PANELS) {
    const open = `closeDialog(); lnCloseAll(); document.getElementById('${p}').classList.remove('expanded');`
      + ` document.getElementById('${p}').classList.add('open');`;
    out.push([p, open, '#' + p]);
    document.querySelectorAll(`#${p} .cfg-tab`).forEach((b, i) => out.push([`${p} / ${b.title || b.textContent.trim()}`,
      open + `pressTab(document.querySelectorAll('#${p} .cfg-tab')[${i}]);`, '#' + p]));
  }
  for (const c of document.querySelectorAll('#dialoghost .dlg-card[id]'))
    out.push([c.id, `lnCloseAll(); openDialog('${c.id}');`, '#' + c.id]);
  out.push(['steer wizard', 'lnCloseAll(); closeDialog(); openSteerWizard();', '#wizard-overlay']);
  for (const f of document.querySelectorAll('.bn-flyout[id]'))
    out.push([f.id, `lnCloseAll(); closeDialog(); document.getElementById('${f.id}').classList.add('open');`, '#' + f.id]);
  return out;
}"""

# The settings panels are measured with the text index.html gives them ("Off" on every switch):
# shown by their class, as above, they aren't filled in from the settings. A Config frame that came
# while one was open filled it in all the same, and the app sends one a minute after its start when
# the automatic day/night changes the theme, so whether a run measured "On" or "Off" went by the
# screen that was open at that moment. The page keeps the text for the whole run instead.
KEEP_TEXT_JS = r"""
() => {
  for (const f of ['populateVehicleCfg', 'populateToolCfg', 'populateScreenAlerts', 'populateAutoSteer', 'renderViewSettings']) {
    if (typeof window[f] !== 'function') throw new Error(`${f} is gone: what fills the panel in from a Config frame now (renderSettings)?`);
    window[f] = () => {};
  }
}"""

MEASURE_JS = r"""
([rootSel, keys, sample, labelMax, trans]) => {
  const root = rootSel ? document.querySelector(rootSel) : document.body;
  const keySet = new Set(keys);
  const norm = s => s.replace(/\s+/g, ' ').trim();
  const visible = el => { for (let e = el; e; e = e.parentElement) { const cs = getComputedStyle(e);
      if (cs.display === 'none' || cs.visibility === 'hidden') return false; }
    const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const lines = node => { const r = document.createRange(); r.selectNodeContents(node); const tops = new Set();
    let right = -Infinity; for (const q of r.getClientRects()) if (q.width > 0) { tops.add(Math.round(q.top / 4)); right = Math.max(right, q.right); }
    return { n: tops.size, right }; };
  const all = [...root.querySelectorAll('*')].filter(e => e.getBoundingClientRect().width > 0);
  const out = [];
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  const nodes = []; for (let n = walker.nextNode(); n; n = walker.nextNode()) nodes.push(n);
  for (const node of nodes) {
    const el = node.parentElement;
    if (!el || el.closest('[translate="no"]') || ['SCRIPT', 'STYLE', 'OPTION', 'TEXTAREA'].includes(el.tagName)) continue;
    const src = node.nodeValue;
    const tail = src.match(/\s*\(?\s*$/)[0];
    const key = norm(src.slice(0, src.length - tail.length));
    if (!keySet.has(key) || !visible(el)) continue;
    const before = lines(node);
    if (before.n !== 1 || key.length > labelMax) { out.push({ key, label: false }); continue; }
    let box = el; while (getComputedStyle(box).display === 'inline') box = box.parentElement;
    // Everything but the label itself; its own containers may resize sideways with it, and
    // empty spacers may shrink, but nothing may move up or down or change height.
    const others = all.filter(e => e !== el && !el.contains(e));
    const sideways = others.map(e => e.contains(el) || (!e.textContent.trim() && !e.querySelector('img, input, select, canvas')));
    const snap = others.map(e => e.getBoundingClientRect());
    const box0 = box.getBoundingClientRect();
    const lead = src.match(/^\s*/)[0];
    const VTOL = 6;   // px, under half a line
    const fitsText = text => {
      node.nodeValue = lead + text + tail;
      const l = lines(node), b = box.getBoundingClientRect(), cs = getComputedStyle(box);
      if (l.n > 1 || l.right > b.right - parseFloat(cs.paddingRight) - parseFloat(cs.borderRightWidth) + 1) return false;
      if (box.scrollWidth > box.clientWidth + 1 && cs.overflowX !== 'visible') return false;
      // Something narrower counts only when the label's box grew: a shorter label may narrow a
      // neighbour kept at its width (two buttons sharing a row equally) without squeezing it.
      const grew = b.width > box0.width + 0.5;
      // Up and down by a few pixels is the script's font, not the text's length: Chinese,
      // Japanese, Tamil and Gujarati fonts have taller lines than Roboto, so even one
      // character moves its row a little. A wrap moves things a whole line and still fails.
      for (let i = 0; i < others.length; i++) { const r = others[i].getBoundingClientRect(), s = snap[i];
        if (Math.abs(r.top - s.top) > VTOL || Math.abs(r.height - s.height) > VTOL || (grew && !sideways[i] && r.width < s.width - 0.5)
            || (r.right > innerWidth + 0.5 && r.right > s.right + 0.5)) return false; }
      return true;
    };
    const where = el.id ? '#' + el.id : el.tagName.toLowerCase() + (el.classList[0] ? '.' + el.classList[0] : '');
    if (trans) {     // --check: does the translation itself fit?
      if (trans[key]) out.push({ key, label: true, fits: fitsText(trans[key]), where });
      node.nodeValue = src;
      continue;
    }
    let lo = 1, hi = sample.length;
    while (lo < hi) { const mid = (lo + hi + 1) >> 1; if (fitsText(sample.slice(0, mid))) lo = mid; else hi = mid - 1; }
    node.nodeValue = src;
    out.push({ key, label: true, fit: lo, english: key.length, where });
  }
  return out;
}"""


# The texts of a screen that are not wholly to be seen, each with what is wrong and its words.
# Left out: what scrolls up and down, what gives way with "…" by its style (names), and the line of
# the bar that changes every few seconds and is made to fit as it changes (js/overlays.js).
OVERFLOW_JS = r"""
(rootSel) => {
  const root = rootSel ? document.querySelector(rootSel) : document.body, R = root.getBoundingClientRect(), out = {}, texts = [];
  const path = el => { const a = [];
    for (let e = el; e && e !== document.body && a.length < 4; e = e.parentElement) {
      a.unshift(e.id ? '#' + e.id : e.tagName.toLowerCase() + (e.classList[0] ? '.' + e.classList[0] : '') + ':' + [...e.parentElement.children].indexOf(e));
      if (e.id) break; }
    return a.join(' > '); };
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  for (let n = walker.nextNode(); n; n = walker.nextNode()) {
    const el = n.parentElement, words = n.nodeValue.trim();
    if (!words || !el || ['SCRIPT', 'STYLE', 'OPTION', 'TEXTAREA'].includes(el.tagName) || el.closest('.alert, #sb-rot')) continue;
    if (!el.checkVisibility({ opacityProperty: true, visibilityProperty: true }) || parseFloat(getComputedStyle(el).fontSize) < 2) continue;
    const range = document.createRange(); range.selectNodeContents(n);
    const lines = [...range.getClientRects()].filter(q => q.width > 1 && q.height > 1);
    if (!lines.length) continue;
    const l = Math.min(...lines.map(q => q.left)), r = Math.max(...lines.map(q => q.right));
    const t = Math.min(...lines.map(q => q.top)), b = Math.max(...lines.map(q => q.bottom));
    let why = '', scrolls = false, gives = false;
    for (let e = el; e && e !== document.documentElement; e = e.parentElement) {
      const cs = getComputedStyle(e), q = e.getBoundingClientRect();
      if (cs.display === 'inline' || cs.display === 'contents') continue;   // no box of its own
      const beside = r > q.right + 1.5 || l < q.left - 1.5, above = b > q.bottom + 3 || t < q.top - 3;
      if (cs.overflowX !== 'visible' && beside) { if (cs.textOverflow === 'ellipsis') gives = true; else why ||= 'cut off at the side'; }
      if (cs.overflowY === 'hidden' && above) why ||= 'cut off in height';
      if (/auto|scroll/.test(cs.overflowY) && (b > q.bottom || t < q.top)) { scrolls = true; break; }
      if (e.tagName === 'BUTTON' && beside) why ||= 'runs over its button';
      if (e.tagName === 'BUTTON' && above) why ||= 'taller than its button';
    }
    if (gives) continue;
    if (!scrolls && rootSel && (r > R.right + 1.5 || l < R.left - 1.5)) why ||= 'runs over the window';
    if (r > innerWidth + 1.5 || l < -1.5) why ||= 'runs off the screen';
    if (why) out[`${path(el)}: ${why}`] = words.slice(0, 60);
    if (!scrolls) texts.push({ el, lines, words });
  }
  if (rootSel) for (let i = 0; i < texts.length; i++) for (let j = i + 1; j < texts.length; j++) {
    const a = texts[i], b = texts[j];
    if (a.el.contains(b.el) || b.el.contains(a.el)) continue;
    if (a.lines.some(p => b.lines.some(q => Math.min(p.right, q.right) - Math.max(p.left, q.left) > 3 && Math.min(p.bottom, q.bottom) - Math.max(p.top, q.top) > 5)))
      out[`${path(a.el)}: lies on ${path(b.el)}`] = a.words.slice(0, 30) + ' / ' + b.words.slice(0, 30);
  }
  return out;
}"""

# All screens in one language, one after the other, and what is wrong on each. The language files are
# kept: the page reads them anew at every change. The app may set its own language in between (a
# Config frame), so it is set again until it holds. The page puts a new text into its language just
# after it was written: that is waited for.
OVERFLOW_ALL_JS = r"""
async ([screens, code, wait]) => {
  if (!window.i18nFiles) {
    const files = window.i18nFiles = new Map(), get = window.fetch;
    window.fetch = async (url, how) => {
      if (!String(url).includes('/i18n/')) return get(url, how);
      if (!files.has(url)) files.set(url, await (await get(url, how)).text());
      return new Response(files.get(url));
    };
  }
  const out = [];
  for (const [name, js, rootSel] of screens) {
    for (let i = 0; ; i++) {   // the USB stick's tabs don't change while its list is being read
      try { (0, eval)(js); break; } catch (e) { if (i === 20) throw e; await new Promise(done => setTimeout(done, 100)); }
    }
    await new Promise(done => setTimeout(done, wait));
    for (let i = 0; I18n.language !== code; i++) {
      if (i === 5) throw new Error('the language does not hold: ' + code);
      await I18n.setLanguage(code);
    }
    for (const [what, words] of Object.entries(overflow(rootSel))) out.push([name, what, words]);
  }
  return out;
}"""


def weblate(url, token, data=None):
    req = urllib.request.Request(url, method="PATCH" if data is not None else "GET",
                                 data=json.dumps(data).encode() if data is not None else None,
                                 headers={"Authorization": "Token " + token,
                                          "Content-Type": "application/json"})
    with urllib.request.urlopen(req) as r:
        return json.load(r)


def push(path):
    token = os.environ.get("WEBLATE_TOKEN") or Path("~/.weblate-token").expanduser().read_text().strip()
    limits = json.loads(Path(path).read_text(encoding="utf-8"))
    units, url = [], SOURCE_UNITS
    while url:
        page = weblate(url, token)
        units += page["results"]
        url = page["next"]
    changed = 0
    for u in units:
        flags = [f for f in re.split(r"\s*,\s*", u["extra_flags"]) if f and not f.startswith("max-length:")]
        if u["context"] in limits:
            flags.append(f"max-length:{limits[u['context']]['limit']}")
        new = ", ".join(flags)
        if new != u["extra_flags"]:
            weblate(u["url"], token, {"extra_flags": new})
            changed += 1
            time.sleep(0.2)
    missing = [k for k in limits if k not in {u["context"] for u in units}]
    print(f"{len(units)} source strings on Weblate, {changed} updated"
          + (f"; not on Weblate yet: {missing}" if missing else ""))
    return 0


def sweep(url, size, keys, trans=None):
    """Open every screen once and measure it: with no translations, each label's room in
    sample text; with {language: translations}, whether each language's translation fits.
    The page stays in English and a translation is put in place and taken out again, so one
    pass over the screens serves every language (opening a screen is most of the time)."""
    from playwright.sync_api import sync_playwright
    w, h = (int(v) for v in size.split("x"))
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={"width": w, "height": h})
        page.goto(url)
        page.wait_for_function("typeof iHoldControl!=='undefined' && iHoldControl===true", timeout=30000)
        page.evaluate("transport.send('app.setLanguage|en')")
        page.wait_for_function("I18n.language === 'en'")
        page.wait_for_timeout(1000)
        page.evaluate(KEEP_TEXT_JS)
        page.add_script_tag(content=PRESS_TAB_JS)
        for name, js, root in page.evaluate(SURFACES_JS):
            page.evaluate(js)
            page.wait_for_timeout(300)
            if trans is None:
                for r in page.evaluate(MEASURE_JS, [root, keys, SAMPLE, LABEL_MAX, None]):
                    yield None, name, r
            else:
                for lang, tr in trans.items():
                    for r in page.evaluate(MEASURE_JS, [root, keys, SAMPLE, LABEL_MAX, tr]):
                        yield lang, name, r
        page.evaluate("lnCloseAll(); closeDialog();")
        browser.close()


def overflow(a):
    """What of the texts can't be read, in any language, at the size asked for (or at all three)."""
    from playwright.sync_api import sync_playwright
    langs = [f.stem for f in sorted(I18N.glob("*.json"))
             if f.stem != "en" and any(json.loads(f.read_text(encoding="utf-8")).values())]
    annotate = os.environ.get("GITHUB_ACTIONS") == "true"
    bad = 0
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        for size in [a.size] if a.size else ["1280x800", "1024x600", "390x780"]:
            w, h = (int(v) for v in size.split("x"))
            page = browser.new_page(viewport={"width": w, "height": h})
            page.goto(a.url)
            page.wait_for_function("typeof I18n !== 'undefined' && typeof config !== 'undefined' && !!config", timeout=30000)
            page.wait_for_timeout(1000)
            page.evaluate("I18n.setLanguage('en')")
            page.add_script_tag(content=PRESS_TAB_JS + "\nwindow.overflow = " + OVERFLOW_JS)
            found, screens = {}, page.evaluate(SURFACES_JS)
            # The first time a screen may still be filled in after it is opened. What is so in English too is the layout's.
            english = {(name, what) for name, what, _ in page.evaluate(OVERFLOW_ALL_JS, [screens, "en", 200])}
            for lang in langs:
                for name, what, words in page.evaluate(OVERFLOW_ALL_JS, [screens, lang, 0]):
                    if (name, what) not in english:
                        found.setdefault(what, (name, []))[1].append(f"{lang} \"{words}\"")
            page.close()
            print(f"{size}: {len(screens)} screens in {len(langs)} languages, {len(found)} places with text that can't be read")
            for what, (name, where) in found.items():
                print(("::error::" if annotate else "  ") + f"{size}, {name}: {what} in {', '.join(where[:6])}"
                      + (f" and {len(where) - 6} more" if len(where) > 6 else ""))
            bad += len(found)
        browser.close()
    return 1 if bad else 0


def measure(a, keys):
    found = {}   # key -> {"limit", "fit", "places"} or {"label": False}
    for _, name, r in sweep(a.url, a.size, keys):
        cur = found.get(r["key"])
        if not r["label"]:
            found[r["key"]] = {"label": False}      # a sentence anywhere: no limit
            continue
        if cur is not None and not cur.get("label", True):
            continue
        limit = max(r["fit"] - MARGIN, r["english"])
        place = f"{name} {r['where']}"
        if cur is None or limit < cur["limit"]:   # the tightest place comes first
            found[r["key"]] = {"limit": limit, "fit": r["fit"], "places": [place] + (cur or {}).get("places", [])}
        else:
            cur["places"].append(place)

    limits = {k: v for k, v in found.items() if v.get("label", True)}
    # A label still in en.json that the sweep didn't reach keeps the limit it was measured with;
    # dropping it would take its max-length flag off Weblate. A label now read as a sentence loses it.
    kept = {k: v for k, v in (json.loads(LIMITS.read_text(encoding="utf-8")) if LIMITS.exists() else {}).items()
            if k in keys and k not in found}
    limits.update(kept)
    limits = dict(sorted(limits.items()))
    Path(a.out).write_text(json.dumps(limits, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")

    sentences = sum(1 for v in found.values() if not v.get("label", True))
    print(f"en.json keys: {len(keys)}  reached on screen: {len(found)}  "
          f"labels with a limit: {len(limits)}  sentences (no limit): {sentences}  "
          f"not reached: {len(keys) - len(found)}  kept from before (not reached): {len(kept)}")
    tight = sum(1 for k, v in limits.items() if v["limit"] == len(k))
    print(f"labels whose limit is the English length (no room to spare): {tight}")
    for f in sorted(I18N.glob("*.json")):
        if f.stem == "en":
            continue
        tr = {k: v for k, v in json.loads(f.read_text(encoding="utf-8")).items() if v}
        over = [k for k, v in limits.items() if k in tr and len(tr[k]) > v["limit"]]
        if tr:
            print(f"  {f.stem}: {len(tr)} translated, {sum(1 for k in limits if k in tr)} with a limit, {len(over)} over it")
    return 0


def check(a, keys):
    """Each language's labels in the English layout: a translation that doesn't fit fails,
    unless it is in the baseline (known, waiting for the translator)."""
    limits = json.loads(LIMITS.read_text(encoding="utf-8")) if LIMITS.exists() else {}
    baseline = json.loads(BASELINE.read_text(encoding="utf-8")) if BASELINE.exists() else {}
    annotate = os.environ.get("GITHUB_ACTIONS") == "true"
    new_baseline, bad = {}, 0
    langs = {}
    for f in sorted(I18N.glob("*.json")):
        trans = {k: v for k, v in json.loads(f.read_text(encoding="utf-8")).items() if v}
        if f.stem != "en" and trans:
            langs[f.stem] = trans
    checked_by = {lang: set() for lang in langs}
    failed_by = {lang: {} for lang in langs}
    for lang, name, r in sweep(a.url, a.size, keys, langs):
        if not r["label"]:
            continue        # a sentence: its box grows
        checked_by[lang].add(r["key"])
        if not r["fits"]:
            failed_by[lang].setdefault(r["key"], []).append(f"{name} {r['where']}")
    for lang, trans in langs.items():
        checked, failed = checked_by[lang], failed_by[lang]
        known = set(baseline.get(lang, []))
        new = sorted(set(failed) - known)
        fixed = sorted(k for k in known & checked if k not in failed)
        print(f"{lang}: {len(checked)} labels checked, {len(failed)} don't fit "
              f"({len(failed) - len(new)} known, {len(new)} new), {len(fixed)} known now fit")
        for k in new:
            lim = limits.get(k, {}).get("limit")
            msg = (f"{lang}: \"{trans[k]}\" (for \"{k}\") doesn't fit on {failed[k][0]}"
                   + (f"; at most {lim} characters" if lim else ""))
            print(("::error::" if annotate else "  NEW ") + msg)
        for k in fixed:
            msg = f"{lang}: \"{k}\" fits now; take it out of {BASELINE.relative_to(ROOT)}"
            print(("::warning::" if annotate else "  FIXED ") + msg)
        bad += len(new)
        if failed:
            new_baseline[lang] = sorted(failed)
    if a.write_baseline:
        BASELINE.write_text(json.dumps(new_baseline, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print(f"wrote {BASELINE.relative_to(ROOT)}")
        return 0
    if bad:
        print(f"\n{bad} translation(s) change the layout. Shorten them on Weblate (Docs/TRANSLATIONS.md).")
        return 1
    return 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--url", default="http://localhost:5174/")
    ap.add_argument("--size", help="1280x800; with --overflow also 1024x600 and 390x780")
    ap.add_argument("--out", default=str(LIMITS))
    ap.add_argument("--push", metavar="LIMITS_JSON", nargs="?", const=str(LIMITS))
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--write-baseline", action="store_true")
    ap.add_argument("--overflow", action="store_true")
    a = ap.parse_args()
    if a.push:
        return push(a.push)
    if a.overflow:
        return overflow(a)
    a.size = a.size or "1280x800"
    keys = list(json.loads((I18N / "en.json").read_text(encoding="utf-8")))
    return check(a, keys) if a.check or a.write_baseline else measure(a, keys)


if __name__ == "__main__":
    sys.exit(main())
