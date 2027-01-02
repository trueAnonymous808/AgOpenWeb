// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// The telegrams of the Bogballe CALIBRATOR UNIQ, ICON, ZURF, ADON and TOTZ for other equipment, as their maker describes them (Serial Protocol
/// Specification, version 1.47): <c>{</c>, the text, one character that is the exclusive or of the text, <c>}</c>. It only answers. A letter
/// in lower case means the same with one decimal more; only some understand that, so none is used here.
/// </summary>
public static class Bogballe
{
    public const int Baud = 9600;
    public const string AskKind = "R:CalSys:", AskStatus = "RS", AskWidth = "RB", AskRate = "RD", AskRateNow = "RA", AskHopper = "RI", AskSpeed = "R:SpdKmh:", AskSections = "R:SOrlBs:", AskOn = "R:SOrlSE:";
    /// <summary>The sections of a ZURF, an ADON and a TOTZ.</summary>
    public const int Parts = 8;
    /// <summary>In kg/ha.</summary>
    public const int MostRate = 1999;

    public static byte[] Telegram(string text) => Encoding.Latin1.GetBytes("{" + text + Sum(text) + "}");

    private static char Sum(string text)
    {
        char sum = (char)text.Aggregate(0, (s, c) => s ^ c);
        return sum is '\0' or '{' or '}' ? 'U' : sum;
    }

    /// <summary>The whole telegrams with a good check character in what comes in, however it is cut up.</summary>
    public sealed class Answers
    {
        private const int Longest = 200;
        private readonly StringBuilder _text = new();
        private bool _in;

        public IReadOnlyList<string> Take(byte[] bytes, int count)
        {
            var found = new List<string>();
            for (int i = 0; i < count; i++)
            {
                char c = (char)bytes[i];
                if (c == '{') { _in = true; _text.Clear(); }
                else if (!_in) continue;
                else if (c != '}') { _text.Append(c); _in = _text.Length <= Longest; }
                else
                {
                    _in = false;
                    if (_text.Length < 2) continue;
                    string text = _text.ToString(0, _text.Length - 1);
                    if (_text[^1] == Sum(text)) found.Add(text);
                }
            }
            return found;
        }
    }
}

/// <summary>
/// A Bogballe CALIBRATOR as an implement terminal: sections, speed and rate. A ZURF, an ADON and a TOTZ have eight sections (or four or two, each of
/// several of them); a UNIQ and an ICON are only told to spread or not. With sections shut it is told too how wide it spreads: the amount goes by that.
/// </summary>
public sealed class BogballeProtocol : ITerminalProtocol
{
    private Bogballe.Answers _answers = new();
    private readonly Queue<byte[]> _rest = new();   // of the last order
    private int _parts;       // none: it has not said yet which one it is
    private int _count;       // the implement's sections here, of one or more parts each
    private ulong _wanted;    // the parts ordered open
    private double _width;    // the whole, in m; 0: it has not said it yet
    private bool? _started, _on;   // at its own key; by our order. Null: not said, or not since the last order
    private ulong? _open;     // the parts, the same
    private int _asked, _more;

    public bool OneAtATime => true;
    public int SpeedEvery => 250;

    public void Begin()
    {
        _answers = new Bogballe.Answers();
        _rest.Clear();
        _parts = _count = _asked = _more = 0;
        _wanted = 0;
        _width = 0;
        _started = _on = null;
        _open = null;
    }

    public byte[] Alive() => Bogballe.Telegram(_parts == 0 ? Bogballe.AskKind : Bogballe.AskStatus);
    public byte[] Greeting() => Bogballe.Telegram(Bogballe.AskWidth);
    public byte[] AskRate() => Bogballe.Telegram(Bogballe.AskRate);

    public byte[] AskSections() => Bogballe.Telegram(
        _parts > 1 && _open is null ? Bogballe.AskSections
        : _on is null ? Bogballe.AskOn
        : (_asked++ % 4) switch { 1 => _parts > 1 ? Bogballe.AskSections : Bogballe.AskOn, 3 => Bogballe.AskOn, _ => Bogballe.AskStatus });

    public byte[] AskMore() => Bogballe.Telegram(_width <= 0 ? Bogballe.AskWidth
        : (_more++ % 5) switch { 0 => Bogballe.AskRate, 1 => Bogballe.AskWidth, 2 => Bogballe.AskRateNow, 3 => Bogballe.AskHopper, _ => Bogballe.AskSpeed });

    /// <summary>It has no mark for a speed that is not known: then it is told that it stands.</summary>
    public byte[] Speed(double metresPerSecond, bool known) =>
        Bogballe.Telegram("S:SpdKmh:" + (known ? Math.Clamp(metresPerSecond * 3.6, 0, 99) : 0).ToString("0.0", CultureInfo.InvariantCulture) + ":");

    /// <summary>The older way first: the maker gives it for all of them.</summary>
    public IReadOnlyList<IReadOnlyList<byte[]>> RateOrders(double kgHa) => kgHa > Bogballe.MostRate ? [] :
        [[Bogballe.Telegram("SD" + kgHa.ToString("000", CultureInfo.InvariantCulture))], [Bogballe.Telegram("S:AppRat:" + kgHa.ToString("0", CultureInfo.InvariantCulture) + ":")]];

    public byte[] Order(ulong open, int count)
    {
        bool fits = _parts % count == 0;
        _count = fits ? count : _parts;
        // One that cannot be switched by sections, with an implement of several here: only the whole.
        if (_parts == 1) open = open == (1UL << count) - 1 ? 1UL : 0;
        open = ImplementTerminal.FromInside(open & ((1UL << _count) - 1), _count);
        _wanted = 0;
        for (int i = 0; i < _count; i++) if ((open >> i & 1) != 0) _wanted |= Of(i);
        if (_width <= 0) _wanted = 0;   // not before it is known how wide it spreads
        _on = null;
        _open = null;
        _rest.Clear();
        if (_wanted == 0) _rest.Enqueue(Switch(false));   // first of all
        if (_parts > 1)
        {
            _rest.Enqueue(Bogballe.Telegram("S:SOrlBs:" + string.Concat(Enumerable.Range(0, _parts).Select(i => (_wanted >> i & 1) != 0 ? "1:" : "0:"))));
            if (_wanted != 0) _rest.Enqueue(Width());
        }
        if (_wanted != 0) _rest.Enqueue(Switch(true));
        return _rest.Dequeue();
    }

    public byte[]? Rest() => _rest.TryDequeue(out byte[]? next) ? next : null;

    private static byte[] Switch(bool on) => Bogballe.Telegram("S:SOrlSE:" + (on ? "1:" : "0:"));

    private byte[] Width() => Bogballe.Telegram("S:SOrlWt:1:" + (_width * BitOperations.PopCount(_wanted) / _parts).ToString("0.0", CultureInfo.InvariantCulture) + ":");

    // The parts of a section
    private ulong Of(int section)
    {
        int each = _parts / _count;
        return ((1UL << each) - 1) << (section * each);
    }

    public IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count)
    {
        var found = new List<TerminalAnswer>();
        foreach (string text in _answers.Take(bytes, count))
            if (Meaning(text) is { } answer) found.Add(answer);
        return found;
    }

    private TerminalAnswer? Meaning(string text)
    {
        string[] said = text.Split(':');
        if (said is ["W", "CalSys", var kind, ..])
        {
            int parts = kind switch { "1" or "2" => 1, "3" or "4" => Bogballe.Parts, _ => 0 };
            if (parts == 0) return null;
            _parts = parts;
            return new TerminalAnswer();
        }
        if (_parts == 0) return null;
        switch (said)
        {
            case ["W", "SOrlBs", ..] when said.Length >= 2 + Bogballe.Parts && _parts > 1:
                ulong open = 0;
                for (int i = 0; i < Bogballe.Parts; i++) if (said[2 + i] == "1") open |= 1UL << i;
                _open = open;
                return Now();
            case ["W", "SOrlSE", "0" or "1", ..]:
                _on = said[2] == "1";
                return Now();
            case ["W", "SpdKmh", var speed, ..] when Number(speed) is >= 0 and var kmh:
                return new TerminalAnswer(More: new TerminalReadings(Speed: kmh / 3.6));
            case ["A" or "W", ..]:
                return new TerminalAnswer();
            case [{ Length: >= 5 } old]:
                string rest = old[2..];
                if (old[0] == 'A') return new TerminalAnswer();
                if (!rest.All(char.IsAsciiDigit)) return null;
                switch (old[..2])
                {
                    case "WD": return new TerminalAnswer(Rate: Number(rest));
                    case "WA": return new TerminalAnswer(More: new TerminalReadings(Actual: Number(rest)));
                    case "WI": return new TerminalAnswer(More: new TerminalReadings(Hopper: Number(rest)));
                    case "WB":
                        double width = Number(rest) / 10;
                        bool other = _width > 0 && width != _width && width > 0;
                        _width = width;
                        if (other && _parts > 1 && _wanted != 0) _rest.Enqueue(Width());
                        return new TerminalAnswer(More: new TerminalReadings(Width: width));
                    case "WP" when rest.Length >= 9:   // open, to or from the border, started, ...
                        _started = rest[2] == '1';
                        return Now();
                }
                return null;
            default: return null;   // our own words heard back
        }
    }

    // Its word of the sections is what was ordered. They are open only while it is started too.
    private TerminalAnswer Now()
    {
        if (_started is null) return new TerminalAnswer();
        ulong? parts = _parts > 1 ? _open : 1;
        if (_on is not { } on || parts is not { } there || _count == 0) return new TerminalAnswer(Started: _started);
        ulong open = 0;
        for (int i = 0; on && _started.Value && i < _count; i++) if ((there & Of(i)) == Of(i)) open |= 1UL << i;
        return new TerminalAnswer(Started: _started, Sections: (_count, open));
    }

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double v) ? v : -1;
}
