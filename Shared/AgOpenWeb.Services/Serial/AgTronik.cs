// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// The sentences of the Agromehanika AG-Tronik sprayer controller for a GPS terminal, as others heard them on the cable of an AvMap: written like
/// those of a GPS receiver, <c>$PAVPAGT,</c>, what it is, its values, <c>*</c>, and the exclusive or of what stands between as two hexadecimal digits.
/// </summary>
public static class AgTronik
{
    public const int Baud = 115200;
    public const string Widths = "WDT", Version = "VER", Sections = "SCT", Speed = "SPD", Switches = "SWT", Taken = "ACK";
    /// <summary>It is built with 5, 7 or 9 sections.</summary>
    public const int Most = 9;

    private const string Start = "PAVPAGT,";

    public static byte[] Sentence(params string[] values)
    {
        string text = Start + string.Join(',', values);
        return Encoding.ASCII.GetBytes("$" + text + "*" + Sum(text).ToString("X2", CultureInfo.InvariantCulture) + "\r\n");
    }

    private static byte Sum(string text) => text.Aggregate((byte)0, (sum, c) => (byte)(sum ^ c));

    /// <summary>The whole sentences with a good checksum in what comes in, however it is cut up; two may follow each other without an end of line.</summary>
    public sealed class Answers
    {
        private const int Longest = 120;
        private readonly StringBuilder _text = new();
        private bool _in;

        public IReadOnlyList<string[]> Take(byte[] bytes, int count)
        {
            var found = new List<string[]>();
            for (int i = 0; i < count; i++)
            {
                char c = (char)bytes[i];
                if (c == '$') { _in = true; _text.Clear(); continue; }
                if (!_in) continue;
                _text.Append(c);
                if (_text.Length > Longest) { _in = false; continue; }
                int star = _text.Length - 3;
                if (star < 0 || _text[star] != '*') continue;
                _in = false;
                string text = _text.ToString(0, star);
                if (text.StartsWith(Start, StringComparison.Ordinal) && byte.TryParse(_text.ToString(star + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte told) && told == Sum(text))
                    found.Add(text[Start.Length..].Split(','));
            }
            return found;
        }
    }
}

/// <summary>
/// An AG-Tronik as an implement terminal: sections and speed. It tells its switches: in automatic a section is open when its switch, the
/// main switch and our order are all on; by hand its switches say what is open, whatever is ordered. It takes no rate here.
/// </summary>
public sealed class AgTronikProtocol : ITerminalProtocol
{
    private AgTronik.Answers _answers = new();
    private int _has;          // sections; none: it has not said yet
    private ulong _sent, _ordered;   // the order that went last, and the last that it has confirmed
    private bool _seen, _auto, _main;
    private ulong _switches;

    public bool OneAtATime => true;
    /// <summary>It needs so long after one sentence before the next (ms), or its answers get mixed up.</summary>
    public int Gap => 50;
    public int OrderEvery => 1000;
    public int SpeedEvery => 500;

    public void Begin()
    {
        _answers = new AgTronik.Answers();
        _has = 0;
        _sent = _ordered = _switches = 0;
        _seen = _auto = _main = false;
    }

    /// <summary>It is asked for its widths until it answers; from then on its answers to the orders show that it is there.</summary>
    public byte[]? Alive() => _has == 0 ? AgTronik.Sentence(AgTronik.Widths) : null;
    public byte[]? Greeting() => AgTronik.Sentence(AgTronik.Version);
    /// <summary>Nobody knows a question for them: it tells its switches by itself.</summary>
    public byte[]? AskSections() => null;

    public byte[] Order(ulong open, int count)
    {
        _sent = open & ((1UL << Math.Min(count, _has)) - 1);
        return AgTronik.Sentence([AgTronik.Sections, .. Enumerable.Range(0, _has).Select(i => (_sent >> i & 1) != 0 ? "1" : "0")]);
    }

    /// <summary>In tenths of a km/h. It has no mark for a speed that is not known: then it is told that it stands.</summary>
    public byte[]? Speed(double metresPerSecond, bool known) =>
        AgTronik.Sentence(AgTronik.Speed, (known ? Math.Clamp(Math.Round(metresPerSecond * 36), 0, 999) : 0).ToString(CultureInfo.InvariantCulture));

    public IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count)
    {
        var found = new List<TerminalAnswer>();
        foreach (string[] said in _answers.Take(bytes, count))
        {
            switch (said[0])
            {
                case AgTronik.Widths when said.Length is > 1 and <= AgTronik.Most + 1:   // (our own question heard back has none)
                    int[] widths = said[1..].Select(w => int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int cm) ? cm : 0).ToArray();
                    int has = Array.FindLastIndex(widths, w => w > 0) + 1;
                    if (has == 0) break;
                    _has = has;
                    found.Add(new TerminalAnswer(More: new TerminalReadings(Width: widths.Sum() / 100.0)));
                    break;
                case AgTronik.Switches when _has > 0 && said.Length >= 3 + _has && said[1] is "A" or "M":
                    _auto = said[1] == "A";
                    _main = said[2] == "1";
                    _switches = 0;
                    for (int i = 0; i < _has; i++) if (said[3 + i] == "1") _switches |= 1UL << i;
                    _seen = true;
                    found.Add(Now());
                    break;
                case AgTronik.Taken when _has > 0 && said.Length == 2 && said[1] == AgTronik.Sections:
                    _ordered = _sent;
                    found.Add(_seen ? Now() : new TerminalAnswer());
                    break;
                case AgTronik.Switches or AgTronik.Taken or AgTronik.Version when _has > 0 && !(said[0] == AgTronik.Version && said.Length == 1):
                    found.Add(new TerminalAnswer());
                    break;
            }
        }
        return found;
    }

    private TerminalAnswer Now() => new(Started: _main, Sections: (_has, !_main ? 0 : _auto ? _switches & _ordered : _switches), Switches: _switches);
}
