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
/// The frames of the HARDI HC 5500 and HC 6500 sprayer controllers for a GPS terminal, as others saw them on the cable of a Trimble (each
/// of its questions and orders; of what the HARDI answers one example each): 01, what it is, 02, the text, 03, the exclusive or of both
/// as two hexadecimal digits, 04.
/// </summary>
public static class Hardi
{
    public const int Baud = 9600;
    public const string Ask = "R0D", Set = "S0C";              // ours
    public const string Answer = "A0D", Taken = "V0C", Noted = "N0C";   // its own: to a question, to an order for the rate, to one for the sections
    public const string Build = "6A", Rate = "68", RateSet = "69", Sections = "6C", SectionsThere = "6B";
    /// <summary>An order for the sections names so many, whatever the boom has.</summary>
    public const int Places = 13;

    public static byte[] Frame(string what, string text)
    {
        byte sum = 0;
        foreach (char c in what + text) sum ^= (byte)c;
        return Encoding.ASCII.GetBytes("\u0001" + what + "\u0002" + text + "\u0003" + sum.ToString("X2", CultureInfo.InvariantCulture) + "\u0004");
    }

    public static byte[] SectionsFrame(ulong open, int count) =>
        Frame(Set, Sections + string.Concat(Enumerable.Range(0, Places).Select(i => i < count && (open >> i & 1) != 0 ? ",1" : ",0")));

    /// <summary>In l/ha; on the cable it is a ten-thousandth of that.</summary>
    public static byte[] RateFrame(double litresHa) => Frame(Set, Rate + "," + (litresHa / 10_000).ToString("0.0000", CultureInfo.InvariantCulture));

    /// <summary>The whole frames with a good checksum in what comes in, however it is cut up.</summary>
    public sealed class Answers
    {
        private const int Longest = 200;
        private readonly StringBuilder _frame = new();
        private bool _in;

        public IReadOnlyList<(string What, string[] Values)> Take(byte[] bytes, int count)
        {
            var found = new List<(string, string[])>();
            for (int i = 0; i < count; i++)
            {
                byte b = bytes[i];
                if (b == 1) { _in = true; _frame.Clear(); }
                else if (!_in) continue;
                else if (b == 4)
                {
                    _in = false;
                    if (Whole(_frame.ToString()) is { } whole) found.Add(whole);
                }
                else if (_frame.Length >= Longest) _in = false;
                else _frame.Append((char)b);
            }
            return found;
        }

        private static (string, string[])? Whole(string f)
        {
            int text = f.IndexOf('\u0002'), end = f.IndexOf('\u0003');
            if (text < 1 || end < text || end != f.Length - 3) return null;
            string what = f[..text], said = f[(text + 1)..end];
            byte sum = 0;
            foreach (char c in what + said) sum ^= (byte)c;
            return byte.TryParse(f.AsSpan(end + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte told) && told == sum ? (what, said.Split(',')) : null;
        }
    }
}

/// <summary>
/// A HARDI controller as an implement terminal: sections and rate (here in l/ha). It takes no speed, and says nothing of what comes out.
/// What it means by its word of the sections (6B) nobody has written down: what is open, or what is switched on at its own box. Either way a
/// section is open only when it says so and was ordered open.
/// </summary>
public sealed class HardiProtocol : ITerminalProtocol
{
    private Hardi.Answers _answers = new();
    private bool _there;   // it has said what boom it has: until then it is asked nothing else
    private int _has, _count;
    private ulong _ordered;

    public bool OneAtATime => true;
    /// <summary>The Trimble told it its sections five times a second, and never stopped.</summary>
    public int OrderEvery => 200;

    public void Begin()
    {
        _answers = new Hardi.Answers();
        _there = false;
        _has = _count = 0;
        _ordered = 0;
    }

    public byte[] Alive() => _there ? AskRate() : Hardi.Frame(Hardi.Ask, Hardi.Build);
    public byte[]? Greeting() => null;
    public byte[]? Speed(double metresPerSecond, bool known) => null;
    public byte[] AskSections() => Hardi.Frame(Hardi.Ask, Hardi.SectionsThere);
    public byte[] AskRate() => Hardi.Frame(Hardi.Ask, Hardi.RateSet);
    public IReadOnlyList<IReadOnlyList<byte[]>> RateOrders(double litresHa) => [[Hardi.RateFrame(litresHa)], [Hardi.RateFrame(litresHa)]];   // (once more should it get lost)

    public byte[] Order(ulong open, int count)
    {
        _count = Math.Min(count, Hardi.Places);
        _ordered = open & ((1UL << _count) - 1);
        return Hardi.SectionsFrame(_ordered, _count);
    }

    public IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count)
    {
        var found = new List<TerminalAnswer>();
        foreach (var (what, values) in _answers.Take(bytes, count))
        {
            if (what is not (Hardi.Answer or Hardi.Taken or Hardi.Noted)) continue;   // our own words heard back
            switch (what, values[0])
            {
                case (Hardi.Answer, Hardi.Build) when values.Length >= 3 && Number(values[2]) is >= 1 and <= Hardi.Places and var n:
                    _there = true;
                    _has = (int)n;
                    found.Add(new TerminalAnswer(More: new TerminalReadings(Width: Number(values[1]) is > 0 and < 100 and var metres ? metres : -1)));
                    break;
                case (Hardi.Answer, Hardi.RateSet) when _there && values.Length >= 2:
                    found.Add(new TerminalAnswer(Rate: Number(values[1]) is >= 0 and < 1 and var part ? Math.Round(part * 10_000, 1) : null));
                    break;
                case (Hardi.Answer, Hardi.SectionsThere) when _there && values.Length >= 1 + Hardi.Places:
                    ulong on = 0;
                    for (int i = 0; i < _has; i++) if (values[1 + i] == "1") on |= 1UL << i;
                    // None at all: switched off there, and it is as if it were stopped.
                    found.Add(new TerminalAnswer(Started: on != 0, Sections: (_has, on & _ordered), Switches: on));
                    break;
                default:
                    if (_there) found.Add(new TerminalAnswer());
                    break;
            }
        }
        return found;
    }

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double v) ? v : -1;
}
