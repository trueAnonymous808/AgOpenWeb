// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// The frames of ASD, the serial protocol a QUANTRON calls "GPS Control", 19200 8N1: 0x02, what it is about, what is to be done
/// with it, the length of the data, the data, a checksum, 0x04. Everything between the first and the last byte adds up to 0;
/// 0x02, 0x04 and 0x10 in there have a 0x10 before them. What was seen of it: on a QUANTRON-E2 the greeting, the rate it says and
/// the number of its sections; the order for the rate on an Amazone Amados; the order for the sections by what another program sends to a
/// QUANTRON (Docs/IMPLEMENT_TERMINAL.md).
/// </summary>
public static class Asd
{
    public const int Baud = 19200;
    /// <summary>What a frame is about: the rate that is set, the sections; what it only says: how many sections it has, the way (m), the rate that comes out (kg/ha), the
    /// area (10 m²), the width it works at (m), its speed (km/h).</summary>
    public const byte Rate = 0x00, Sections = 0x55, HowMany = 0x54, Way = 0x10, Actual = 0x20, Area = 0x30, Width = 0x40, Speed = 0x50;
    /// <summary>What is done with it: it is set (or said, in an answer), asked for, a greeting, refused.</summary>
    public const byte Set = 1, Ask = 2, Hello = 3, Refused = 4;
    private const byte First = 0x02, Last = 0x04, Mark = 0x10;
    private const int Longest = 300;

    public static byte[] Frame(byte thing, byte deed, params byte[] data)
    {
        var frame = new List<byte>(data.Length * 2 + 10) { First };
        int sum = 0;
        void Put(byte b)
        {
            sum += b;
            if (b is First or Last or Mark) frame.Add(Mark);
            frame.Add(b);
        }
        Put(thing);
        Put(deed);
        Put((byte)data.Length);
        foreach (byte b in data) Put(b);
        Put((byte)-sum);
        frame.Add(Last);
        return frame.ToArray();
    }

    /// <summary>The whole frames with a good checksum in what comes in, however it is cut up.</summary>
    public sealed class Answers
    {
        private readonly List<byte> _frame = new();
        private bool _in, _marked;

        public List<(byte Thing, byte Deed, byte[] Data)> Take(byte[] bytes, int count)
        {
            var found = new List<(byte, byte, byte[])>();
            for (int i = 0; i < count; i++)
            {
                byte b = bytes[i];
                if (_marked)
                {
                    _marked = false;
                    Keep(b);
                }
                else if (b == Mark) _marked = true;
                else if (b == First)
                {
                    _frame.Clear();
                    _in = true;
                }
                else if (b == Last)
                {
                    if (_in && Whole() is { } one) found.Add(one);
                    _in = false;
                }
                else Keep(b);
            }
            return found;
        }

        private void Keep(byte b)
        {
            if (!_in) return;
            _frame.Add(b);
            if (_frame.Count > Longest) _in = false;
        }

        private (byte, byte, byte[])? Whole()
        {
            int n = _frame.Count;
            if (n < 4 || n != 4 + _frame[2]) return null;
            int sum = 0;
            foreach (byte b in _frame) sum += b;
            return (byte)sum == 0 ? (_frame[0], _frame[1], _frame.GetRange(3, n - 4).ToArray()) : null;
        }
    }
}

/// <summary>ASD as an implement terminal speaks it: sections and rate. It takes no speed.</summary>
public sealed class AsdProtocol : ITerminalProtocol
{
    /// <summary>More do not fit into what was seen of the order for the sections.</summary>
    public const int MostSections = 16;
    // (5: a fertiliser spreader, as ISOBUS counts the implements)
    private const byte Implement = 5;
    private const byte ByTheGps = 0x80;   // in the last byte of the sections
    private Asd.Answers _answers = new();
    private bool _there;    // it has greeted back: what comes is from it, and not our own words heard back
    private int _ordered;   // how many sections it was told last
    private int _has;       // ... and how many it has: said before it greets back, and not by each terminal (0)
    private int _asked = Nothing;   // what it was asked last: a value is said only when asked for. An order of ours that came back
    private const int Nothing = -1; // on the cable looks like one, and must never pass for the terminal having taken it
    private static readonly byte[] Sayings = [Asd.Actual, Asd.Width, Asd.Speed, Asd.Area, Asd.Way];
    private const int Patience = 3;   // so often it may leave one of them unanswered, or refuse it: then it does not have it
    private readonly int[] _unsaid = new int[Sayings.Length];
    private int _next;

    public bool OneAtATime => true;

    public void Begin()
    {
        _answers = new Asd.Answers();
        _there = false;
        _ordered = _has = 0;
        _asked = Nothing;
        Array.Clear(_unsaid);
    }

    /// <summary>The greeting until it has answered it, then the question for the rate that is set there.</summary>
    public byte[] Alive()
    {
        _asked = _there ? Asd.Rate : Nothing;
        return _there ? Asd.Frame(Asd.Rate, Asd.Ask, Implement, 0, 0) : Asd.Frame(1, Asd.Hello, 8, 1);
    }

    public byte[]? Greeting() => null;
    public byte[]? Speed(double metresPerSecond, bool known) => null;

    public byte[] AskSections()
    {
        _asked = Asd.Sections;
        return Asd.Frame(Asd.Sections, Asd.Ask, Implement, 0);
    }

    public byte[] Order(ulong open, int count)
    {
        _asked = Nothing;
        _ordered = Math.Min(count, MostSections);
        open &= (1UL << _ordered) - 1;
        return Asd.Frame(Asd.Sections, Asd.Set, Implement, 0, (byte)open, (byte)(open >> 8), 0, ByTheGps);
    }

    /// <summary>For the whole implement, once more should that get lost, then for its left and its right side.</summary>
    public IReadOnlyList<IReadOnlyList<byte[]>> RateOrders(double kgHa) => [[Rate(0, kgHa)], [Rate(0, kgHa)], [Rate(1, kgHa), Rate(2, kgHa)]];
    public void RateOrderGoes() => _asked = Nothing;

    public byte[]? AskMore()
    {
        for (int i = 0; i < Sayings.Length; i++)
        {
            int k = _next++ % Sayings.Length;
            if (_unsaid[k] >= Patience) continue;
            _unsaid[k]++;
            _asked = Sayings[k];
            return Asd.Frame(Sayings[k], Asd.Ask, Implement, 0, 0);
        }
        return null;
    }

    private static byte[] Rate(byte side, double kgHa)
    {
        byte[] v = BitConverter.GetBytes((float)kgHa);
        return Asd.Frame(Asd.Rate, Asd.Set, Implement, 0, side, v[0], v[1], v[2], v[3]);
    }

    public IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count)
    {
        var found = new List<TerminalAnswer>();
        foreach (var (thing, deed, data) in _answers.Take(bytes, count))
        {
            _there |= thing == Asd.Rate && deed == Asd.Hello;
            if (thing == Asd.HowMany && deed == Asd.Set && data.Length == 3) _has = Math.Min((int)data[2], MostSections);
            if (!_there) continue;
            switch (thing, deed)
            {
                case (Asd.Rate, Asd.Set) when _asked == Asd.Rate && data.Length == 7 && data[2] == 0:
                    _asked = Nothing;
                    float rate = BitConverter.ToSingle(data, 3);
                    found.Add(new TerminalAnswer(Rate: rate is >= 0 and < 100_000 ? rate : null));
                    break;
                case (Asd.Sections, Asd.Set) when _asked == Asd.Sections && data.Length == 6 && _has + _ordered > 0:
                    _asked = Nothing;
                    found.Add(new TerminalAnswer(Sections: (_has > 0 ? _has : _ordered, data[2] | (ulong)data[3] << 8)));
                    break;
                case (_, Asd.Set) when thing == _asked && Array.IndexOf(Sayings, thing) is >= 0 and var k && data.Length >= 6:
                    _asked = Nothing;
                    _unsaid[k] = 0;
                    found.Add(new TerminalAnswer(More: Saying(thing, data.AsSpan(data.Length - 4))));
                    break;
                case (Asd.Rate, Asd.Hello or Asd.Refused):
                    found.Add(new TerminalAnswer());
                    break;
            }
        }
        return found;
    }

    // (below 0: it was asked and has none that makes sense)
    private static TerminalReadings Saying(byte thing, ReadOnlySpan<byte> four)
    {
        float f = BitConverter.ToSingle(four);
        double Within(double most) => f >= 0 && f <= most ? f : -1;
        return thing switch
        {
            Asd.Actual => new(Actual: Within(100_000)),
            Asd.Width => new(Width: Within(200)),
            Asd.Speed => new(Speed: Within(100) is >= 0 and var kmh ? kmh / 3.6 : -1),
            Asd.Area => new(Area: BitConverter.ToUInt32(four) * 10.0),
            _ => new(Way: BitConverter.ToUInt32(four)),
        };
    }
}
