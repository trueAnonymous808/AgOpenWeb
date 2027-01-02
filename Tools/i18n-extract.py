#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0

"""Regenerate the web client's English source strings (wwwroot/i18n/en.json).

The key of every entry is the English text itself (see Docs/TRANSLATIONS.md). Strings
come from:
  * index.html — text and title / placeholder / aria-label attributes, outside
    <script>, <style> and translate="no" elements;
  * js/*.js — tr('…') calls, and text inside HTML that the script builds (">text<");
  * the host's notices and questions (ReportFailure, ShowErrorDialog and what is handed to them) — the same way
  * the steer wizard's steps (Wizards/**/*.cs) — every sentence they show, a figure in it as {0}
    (js/wizard-text.js matches them again);
  * Shared/**/*.cs — what the host tells the operator in words the page translates:
    the literal templates of OperatorText.Say("…") and .ThenSay("…").

Usage:
  Tools/i18n-extract.py           rewrite en.json
  Tools/i18n-extract.py --check   exit 1 if en.json is out of date (CI / tests)
"""
import json
import re
import sys
from html.parser import HTMLParser
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WWW = ROOT / "Shared/AgOpenWeb.RemoteServer/wwwroot"
OUT = WWW / "i18n/en.json"
ATTRS = ("title", "placeholder", "aria-label")
VOID = {"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta",
        "source", "track", "wbr"}


def norm(s):
    """As the loader does: collapse whitespace; "Wheelbase (" before a unit label is "Wheelbase",
    the label "Speed:" is "Speed"."""
    return re.sub(r"\s+", " ", re.sub(r"\s*[(:]?\s*$", "", s)).strip()


def translatable(s):
    """Two letters in a row somewhere, so "—", "0.0" and "✕" are left alone."""
    return re.search(r"[^\W\d_]{2}", s) is not None


class HtmlStrings(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.found = set()
        self.skip = []      # open tags inside which text is not collected

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        skipping = bool(self.skip)
        if tag in ("script", "style") or a.get("translate") == "no" or skipping:
            if tag not in VOID:
                self.skip.append(tag)
            if skipping or a.get("translate") == "no":
                return
        for name in ATTRS:
            if a.get(name):
                self.add(a[name])

    def handle_endtag(self, tag):
        if self.skip and self.skip[-1] == tag:
            self.skip.pop()

    def handle_data(self, data):
        if not self.skip:
            self.add(data)

    def add(self, s):
        s = norm(s)
        if translatable(s):
            self.found.add(s)


STR = r"""'((?:[^'\\\n]|\\.)*)'|"((?:[^"\\\n]|\\.)*)"|`((?:[^`\\]|\\.)*)`"""


def unescape_js(s):
    return re.sub(r"\\(.)", lambda m: {"n": "\n", "t": "\t"}.get(m.group(1), m.group(1)), s)


def js_strings(src):
    found = set()

    def add(s):
        s = norm(unescape_js(s))
        if translatable(s) and "${" not in s:
            found.add(s)

    # tr('…') — explicit, may carry {placeholders}.
    for m in re.finditer(r"(?<![\w.$])tr\(\s*(?:" + STR + ")", src):
        add(next(g for g in m.groups() if g is not None))

    # ">text<" inside any string literal (HTML the script builds).
    for m in re.finditer(STR, src):
        lit = next(g for g in m.groups() if g is not None)
        if re.search(r"</?[a-zA-Z]", lit):
            for text in re.findall(r">([^<>]+)<", lit):
                add(text)
            for name in ATTRS:
                for text in re.findall(name + r'="([^"]+)"', lit):
                    add(text)

    return found


# OperatorText.Say("…") / .ThenSay("…"): a plain C# string literal as the first argument.
HOST_TEXT = re.compile(r'(?:OperatorText\.Say|\.ThenSay)\(\s*"((?:[^"\\\n]|\\.)*)"')


def host_strings():
    """The templates of what the host tells the operator (OperatorText)."""
    found = set()
    for cs in sorted((ROOT / "Shared").rglob("*.cs")):
        if "/bin/" in cs.as_posix() or "/obj/" in cs.as_posix():
            continue
        for lit in HOST_TEXT.findall(cs.read_text(encoding="utf-8")):
            found.add(lit.replace('\\"', '"').replace("\\\\", "\\"))
    return found


WIZARDS = ROOT / "Shared/AgOpenWeb.ViewModels/Wizards"
# The end of a sentence; not after a figure ("1. Point the wheels"). As WZ_SENTENCE in js/wizard-text.js.
SENTENCE = re.compile(r"(?<=[^\d\s}][.!?…])\s+")


def cs_literal(src, i):
    """The C# string literal whose opening quote is at src[i], a value in it as {}, the strings
    inside its values, and where it ends."""
    interpolated = i > 0 and src[i - 1] == "$"
    out, inner, i = "", [], i + 1
    while src[i] != '"':
        if src[i] == "\\":
            out += {"n": "\n", "t": "\t"}.get(src[i + 1], src[i + 1])
            i += 2
        elif interpolated and src[i] == "{" and src[i + 1] != "{":
            depth, i = 1, i + 1
            while depth:
                if src[i] == '"':
                    text, more, i = cs_literal(src, i)
                    inner += [text] + more
                    continue
                depth += {"{": 1, "}": -1}.get(src[i], 0)
                i += 1
            out += "{}"
        else:
            out += src[i]
            i += 1
    return out, inner, i + 1


def sentences(text):
    """A host text's sentences, the values in them as {0}, {1}…"""
    text = re.sub(r"\{\d:[^{}]*\}", "{}", text)   # string.Format's {0:0.0}
    for line in text.split("\n"):
        for s in SENTENCE.split(re.sub(r"^\{\} (?=[A-Z])", "", line)):   # a whole sentence joined on before it
            n = iter(range(10))
            s = norm(re.sub(r"\{\}", lambda m: "{%d}" % next(n), s))
            if translatable(re.sub(r"\{\d\}", "", s)):
                yield s


def cs_texts(src, open_ends=False):
    """Every string literal of a C# source ("a" + "b" is one text), with the strings inside its values.
    open_ends: a value joined on before or after it ("Failed: " + why) is a {} too."""
    i = 0
    while (i := src.find('"', i)) >= 0:
        before = open_ends and re.search(r"[\w)\]]\s*\+\s*\$?$", src[max(0, i - 40):i])
        text, inner, i = cs_literal(src, i)
        while m := re.match(r"\s*\+\s*\$?(?=\")", src[i:]):
            more, more_inner, i = cs_literal(src, i + m.end())
            text, inner = text + more, inner + more_inner
        if before:
            text = "{}" + text
        if open_ends and re.match(r"\s*\+\s*[\w(]", src[i:]):
            text += "{}"
        yield text, inner


def cs_code(cs):
    """A C# source without its comments, log lines and exceptions."""
    src = re.sub(r"^\s*//.*$|\s// .*$", "", cs.read_text(encoding="utf-8-sig"), flags=re.M)
    src = re.sub(r"^.*(?:Log\w*\(|Exception\().*$", "", src, flags=re.M)
    return src.replace("'\"'", "' '")


# What the host tells the operator in plain English (a toast, a question): the texts in these calls…
NOTICE_CALLS = re.compile(r"\b(?:ReportFailure|ShowErrorDialog|ShowConfirmationDialog|ShowToast|SteeringSettingChanged"
                          r"|StopAutoSteerForSettings|StopAutoSteerForPlayback|StopGuidanceOnActiveTrack)\(")
# …and the reasons and refusals worked out elsewhere and handed to them: the texts of these files that match.
NOTICE_FILES = {
    "AgOpenWeb.Models/FieldNames.cs": r" ",
    "AgOpenWeb.Models/Configuration/SettingRules.cs": r"^(?!(?:Config|Infinity|NaN|Hz)$)(?:[A-Z0-9][^.]*$|.*\s)",   # the settings' names too, not their keys
    "AgOpenWeb.Models/Configuration/VehicleToolLimits.cs": r"^[^.]*$|\s",   # its settings' names too, not their keys
    "AgOpenWeb.Services/AutoSteer/AutoSteerService.cs": r"trip point|runaway",
    "AgOpenWeb.Services/Section/ReportedPainting.cs": r" ",
    "AgOpenWeb.Services/DataQuality/FixRateSensor.cs": r"^(?:Set the|at the|only)",
    "AgOpenWeb.Services/DataQuality/FixTimeSensor.cs": r"^(?:Use one|in order again)|the same position",
    "AgOpenWeb.Services/DataQuality/RefusedSentenceSensor.cs": r"^Check the|again$|not used$",
    "AgOpenWeb.Services/DataQuality/RefusedMessageSensor.cs": r"^Check what|again$|not used, the last",
    "AgOpenWeb.Services/DataQuality/StreamQualityMonitor.cs": r"^(?:Check the|arriving)",
    "AgOpenWeb.Services/Gps/GpsSentenceMonitor.cs": r"^GPS (?:position|sentences)",   # the sensors' names
    "AgOpenWeb.Services/UdpCommunicationService.cs": r" data \(PGN",
    "AgOpenWeb.Services/Ntrip/NtripFailover.cs": r"service|RTK",
    "AgOpenWeb.Services/Ntrip/ConnectionErrors.cs": r" ",   # the Test button's answer, and the mount point list's
    "AgOpenWeb.Services/Ntrip/NtripConnection.cs": r"closed the|^The caster|^Mount point|^Capital",
    "AgOpenWeb.Services/NtripResponse.cs": r"^(?:Mount point|Caster|The caster|This |Check the|Authentication|Access|Unexpected)",
    "AgOpenWeb.Services/NtripConnectionTester.cs": r"^(?:Error|Success)",
    "AgOpenWeb.Services/Pipeline/Cycle/AutoSteerRules.cs": r"^AutoSteer",
    "AgOpenWeb.Services/Pipeline/GpsPipelineService.cs": r"^AutoSteer disengaged|^the dual antenna",
    "AgOpenWeb.Services/Profile/ProfilePicker.cs": r"^(?:There is|The |Implement set)",
    "AgOpenWeb.Services/YouTurn/YouTurnStateMachine.cs": r"^(?!Manual).*turn |^(?:No |Field|Enable|Invalid)",
    "AgOpenWeb.Services/YouTurn/YouTurnPathingService.cs": r"^No U-turn",
    "AgOpenWeb.RemoteWiring/RemoteServerWiring.Helpers.cs": r"^(?:A combine|Implement set|Front hitch set)",
    "AgOpenWeb.ViewModels/EasyDriveSession.cs": r"Easy Drive\b.* ",
    "AgOpenWeb.ViewModels/MainViewModel.Commands.Wizards.cs": r"turned off at|^(?:stopped answering|lost its|was gone|the steer wizard$)",
    "AgOpenWeb.ViewModels/MainViewModel.Guidance.cs": r"^the dual antenna",
    "AgOpenWeb.ViewModels/MainViewModel.Ntrip.cs": r"^NTRIP now uses",
    "AgOpenWeb.ViewModels/MainViewModel.SettingsRecovery.cs": r"damaged on disk|no usable backup|good backup|backup saved|start fresh|^•",
    "AgOpenWeb.ViewModels/SaveWatch.cs": r"^The (?:work|field)",
    "AgOpenWeb.ViewModels/UnfinishedWork.cs": r"^The program",
    "AgOpenWeb.ViewModels/MainViewModel.Simulator.cs": r"^(?:Simulator not|Simulator off|simulator turned|the simulator)",
}


def call_args(src, i):
    """The arguments of the call whose "(" is just before src[i]."""
    start, depth = i, 1
    while depth:
        if src[i] == '"':
            i = cs_literal(src, i)[2]
            continue
        depth += {"(": 1, ")": -1}.get(src[i], 0)
        i += 1
    return src[start:i - 1]


def notice_sentences():
    """The host's notices and questions, sentence by sentence."""
    found = set()

    def add_all(src, which=""):
        for text, inner in cs_texts(src, open_ends=True):
            for t in [text] + inner:
                if re.search(which, t):
                    found.update(sentences(t))

    for cs in sorted((ROOT / "Shared").rglob("*.cs")):
        path = cs.as_posix()
        if "/bin/" in path or "/obj/" in path:
            continue
        src = cs_code(cs)
        for f, which in NOTICE_FILES.items():
            if path.endswith("Shared/" + f):
                add_all(src, which)
        for m in NOTICE_CALLS.finditer(src):
            if re.search(r"\b(?:void|bool)\s+$", src[:m.start()]):
                continue   # the method itself
            add_all(call_args(src, m.end()))
    return found


def wizard_sentences():
    """What the wizard's steps show, sentence by sentence."""
    found = set()
    for cs in sorted(set(WIZARDS.rglob("*.cs")) - {WIZARDS / "WizardViewModel.cs"}):
        for text, inner in cs_texts(cs_code(cs)):
            if " " in text.strip():
                found.update(sentences(text))
            for s in inner:
                found.update(sentences(s))
    return found


def client_scripts():
    """The client's own scripts."""
    return sorted((WWW / "js").glob("*.js"))


def collect():
    html = HtmlStrings()
    html.feed((WWW / "index.html").read_text(encoding="utf-8"))
    strings = set(html.found)
    for script in client_scripts():
        strings |= js_strings(script.read_text(encoding="utf-8"))
    strings |= host_strings() | wizard_sentences() | notice_sentences()
    return {s: s for s in sorted(strings, key=lambda s: (s.lower(), s))}


def main():
    text = json.dumps(collect(), ensure_ascii=False, indent=2) + "\n"
    if "--check" in sys.argv:
        if not OUT.exists() or OUT.read_text(encoding="utf-8") != text:
            print("i18n/en.json is out of date — run Tools/i18n-extract.py", file=sys.stderr)
            return 1
        return 0
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(text, encoding="utf-8")
    print(f"{OUT.relative_to(ROOT)}: {len(json.loads(text))} strings")
    return 0


if __name__ == "__main__":
    sys.exit(main())
