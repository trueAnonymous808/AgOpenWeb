// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// The frames of TUVR, the serial protocol of some implement terminals (Rauch QUANTRON), 38400 8N1:
/// 0x10, 0x8E (a question; 0x8F: an answer), 0xAA, function, data, checksum (the 16-bit sum from 0xAA on, low byte first),
/// 0x10 0x03. Every 0x10 between the first byte and the end is sent twice.
/// </summary>
public static class Tuvr
{
    public const int Baud = 38400;
    /// <summary>The functions: is it there; the rate and the sections (no data: asked for); who we are; the GPS speed.</summary>
    public const byte Alive = 0x00, Rate = 0x05, Sections = 0x06, Version = 0x80, Speed = 0x81;
    /// <summary>What a QUANTRON-E2 says by itself when its sections change, laid out as ASD has it.</summary>
    public const byte Changed = 0x55;
    /// <summary>In the place of the number of sections: as many as the last time.</summary>
    public const int AsBefore = 0xFFFF;
    private const byte Mark = 0x10, End = 0x03, Question = 0x8E, Answer = 0x8F, Kind = 0xAA;
    private const int Longest = 300;

    /// <summary>A question or an order to the terminal.</summary>
    public static byte[] Frame(byte function, params byte[] data)
    {
        int sum = Kind + function;
        foreach (byte b in data) sum += b;
        var frame = new List<byte>(data.Length * 2 + 12) { Mark };
        void Put(byte b)
        {
            frame.Add(b);
            if (b == Mark) frame.Add(Mark);
        }
        Put(Question);
        Put(Kind);
        Put(function);
        foreach (byte b in data) Put(b);
        Put((byte)sum);
        Put((byte)(sum >> 8));
        frame.Add(Mark);
        frame.Add(End);
        return frame.ToArray();
    }

    /// <summary>The order which sections are to be open, section 1 in bit 0.</summary>
    public static byte[] SectionsFrame(ulong open, int count)
    {
        var data = new byte[3 + (count + 7) / 8];
        data[0] = 0x80;
        data[1] = (byte)count;
        data[2] = (byte)(count >> 8);
        for (int i = 0; i < data.Length - 3; i++) data[3 + i] = (byte)(open >> (8 * i));
        return Frame(Sections, data);
    }

    /// <summary>The speed, to the millimetre a second and never below it (8.0 km/h are 2222.2 of them: a QUANTRON-E2 that was told 2222 showed 7.9);
    /// one that is not known goes as standing still, and marked as not valid.</summary>
    public static byte[] SpeedFrame(double metresPerSecond, bool known)
    {
        known = known && double.IsFinite(metresPerSecond);
        uint mm = known ? (uint)Math.Ceiling(Math.Min(Math.Abs(metresPerSecond), 100) * 1000 - 0.01) : 0;
        return Frame(Speed, (byte)mm, (byte)(mm >> 8), (byte)(mm >> 16), (byte)(mm >> 24), (byte)(known ? 1 : 0));
    }

    /// <summary>The whole answers with a good checksum in what comes in, however it is cut up. Our own questions heard back
    /// (the two data wires touching) are none.</summary>
    public sealed class Answers
    {
        private readonly List<byte> _frame = new();
        private bool _in, _marked;   // within a frame; the byte before was a single 0x10

        public List<(byte Function, byte[] Data)> Take(byte[] bytes, int count)
        {
            var found = new List<(byte, byte[])>();
            for (int i = 0; i < count; i++)
            {
                byte b = bytes[i];
                if (!_marked)
                {
                    if (b == Mark) _marked = true;
                    else if (_in) Keep(b);
                    continue;
                }
                _marked = false;
                if (b == Mark)
                {
                    if (_in) Keep(Mark);
                    else _marked = true;   // (the second one may begin a frame)
                }
                else if (b == End)
                {
                    if (_in && Whole() is { } one) found.Add(one);
                    _in = false;
                }
                else
                {
                    // A single 0x10 and anything else begins a frame, also within one that was cut short.
                    _frame.Clear();
                    _in = b == Answer;
                }
            }
            return found;
        }

        private void Keep(byte b)
        {
            _frame.Add(b);
            if (_frame.Count > Longest) _in = false;
        }

        private (byte, byte[])? Whole()
        {
            int n = _frame.Count;
            if (n < 4 || _frame[0] != Kind) return null;
            int sum = 0;
            for (int i = 0; i < n - 2; i++) sum += _frame[i];
            if (_frame[n - 2] != (byte)sum || _frame[n - 1] != (byte)(sum >> 8)) return null;
            return (_frame[1], _frame.GetRange(2, n - 4).ToArray());
        }
    }
}

/// <summary>TUVR as an implement terminal speaks it. The rate as a QUANTRON-E2 says it; the order that sets it goes the same way as the one
/// for the sections. That QUANTRON-E2 took it one time out of four, and it is not known yet what that hangs on: it counts only when the terminal says the new
/// rate itself (<see cref="TerminalRate"/>).</summary>
public sealed class TuvrProtocol : ITerminalProtocol
{
    // The version this talk was seen to work with (1.0, 1.4), and what we are here for: the sections (2) and the rate (1). Without the 1 a
    // QUANTRON-E2 takes no rate.
    private static readonly byte[] WhoWeAre = { 1, 0, 0, 0, 1, 4, 0, 0, 3, 0 };
    private Tuvr.Answers _answers = new();
    private int _said, _ordered;   // how many sections it has, as it said and as it was told last
    private const int RateEvery = 5, Patience = 3;   // it is asked for the rate each so many times; so often without one it has none
    private int _turn, _unsaid;

    public void Begin()
    {
        _answers = new Tuvr.Answers();
        _said = _ordered = _turn = _unsaid = 0;
    }

    public byte[] Alive() => Tuvr.Frame(Tuvr.Alive, 0xFF);
    public byte[] Greeting() => Tuvr.Frame(Tuvr.Version, WhoWeAre);
    public byte[] AskSections() => Tuvr.Frame(Tuvr.Sections);
    public byte[] AskRate() => Tuvr.Frame(Tuvr.Rate);
    public byte[] Speed(double metresPerSecond, bool known) => Tuvr.SpeedFrame(metresPerSecond, known);

    public byte[]? AskMore()
    {
        if (_unsaid >= Patience || _turn++ % RateEvery != 0) return null;
        _unsaid++;
        return AskRate();
    }

    public IReadOnlyList<IReadOnlyList<byte[]>> RateOrders(double kgHa)
    {
        uint tenths = (uint)Math.Round(kgHa * 10);
        byte[] order = Tuvr.Frame(Tuvr.Rate, (byte)tenths, (byte)(tenths >> 8), (byte)(tenths >> 16), (byte)(tenths >> 24));
        return [[order], [order], [order], [order], [order]];   // (ten seconds: a QUANTRON-E2 takes none for a while after one was typed in there)
    }

    public byte[] Order(ulong open, int count)
    {
        _ordered = count;
        return Tuvr.SectionsFrame(open, count);
    }

    public IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count)
    {
        var found = new List<TerminalAnswer>();
        foreach (var (function, data) in _answers.Take(bytes, count))
        {
            double? rate = function == Tuvr.Rate && data.Length >= 4 ? BitConverter.ToUInt32(data, 0) / 10.0 : null;
            if (rate is not null) _unsaid = 0;
            found.Add(new TerminalAnswer(
                // transaction, master switch (bit 0), mode (2), the section switches (4), ...
                function == Tuvr.Alive && data.Length >= 8 ? (data[1] & 1) != 0 : null,
                function == Tuvr.Sections ? States(data) : function == Tuvr.Changed ? Change(data) : null,
                rate < 100_000 ? rate : null,
                function == Tuvr.Alive && data.Length >= 12 ? new TerminalReadings(Actual: Comes(data)) : null));
        }
        return found;
    }

    // What comes out, in tenths of a kg/ha. It says the last one on when it is stopped, and 0 where it does not measure: -1 is no word of it.
    private static double Comes(byte[] data) =>
        (data[1] & 1) != 0 && BitConverter.ToUInt32(data, 8) is > 0 and < 1_000_000 and var tenths ? tenths / 10.0 : -1;

    // The answer to an order for the sections may still say what was open before it; then this comes by itself right after it.
    private (int, ulong)? Change(byte[] data)
    {
        int n = _said > 0 ? _said : _ordered;
        return n > 0 && data.Length == 8 && data[0] == 1 && data[1] == 6 ? (n, data[4] | (ulong)data[5] << 8) : null;
    }

    private (int, ulong)? States(byte[] data)
    {
        if (data.Length < 3) return null;
        int n = data[1] | data[2] << 8;
        if (n == Tuvr.AsBefore) n = _said > 0 ? _said : _ordered;
        int bytes = (n + 7) / 8;
        if (data.Length < 3 + bytes) return null;
        ulong open = 0;
        for (int i = 0; i < bytes && i < 8; i++) open |= (ulong)data[3 + i] << (8 * i);
        _said = n;
        return (n, open);
    }
}
