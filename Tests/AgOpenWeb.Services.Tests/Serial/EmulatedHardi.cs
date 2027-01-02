// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AgOpenWeb.Services.Serial;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>
/// A HARDI HC 5500 at the other end of the cable: 24 m in eight sections, as the one that was listened to by others. It answers a question at once. What
/// it says of its sections is not known for sure: what is open (<see cref="SaysItsSwitches"/> false), or what is switched on at its box.
/// </summary>
internal sealed class EmulatedHardi : IHostSerialPort
{
    public readonly BlockingCollection<byte[]> In = new();
    private readonly object _sync = new();
    private readonly List<string> _heard = new();
    private readonly bool[] _ordered = new bool[13], _switch = Enumerable.Range(0, 13).Select(i => i < 8).ToArray();
    private bool _main = true;
    public int Opened, OpenNow, Baud, LoseOrders;
    public volatile bool Unplugged, Mute, SaysItsSwitches, KeepsRate;
    /// <summary>l/ha</summary>
    public double Rate = 150;

    /// <summary>What it was told and asked: "S0C 68,0.0200".</summary>
    public string[] Heard { get { lock (_sync) return _heard.ToArray(); } }
    /// <summary>What comes out of the boom.</summary>
    public string Sections { get { lock (_sync) return string.Concat(Enumerable.Range(0, 8).Select(i => _main && _switch[i] && _ordered[i] ? '1' : '0')); } }

    // ---- what the driver does ----

    public void Switch(int section, bool on) { lock (_sync) _switch[section - 1] = on; }
    public void Main(bool on) { lock (_sync) _main = on; }

    // ---- the port ----

    public IHostSerialPort Open(int baud)
    {
        if (Unplugged) throw new IOException("The port does not exist");
        if (Interlocked.Increment(ref OpenNow) > 1) { Interlocked.Decrement(ref OpenNow); throw new UnauthorizedAccessException("in use"); }
        Interlocked.Increment(ref Opened);
        Baud = baud;
        return this;
    }

    public void Dispose() => Interlocked.Decrement(ref OpenNow);

    public int Read(byte[] buffer)
    {
        if (Unplugged) throw new IOException("gone");
        if (!In.TryTake(out byte[]? d, 20)) return 0;
        d.CopyTo(buffer, 0);
        return d.Length;
    }

    public void Write(byte[] data)
    {
        if (Unplugged) throw new IOException("gone");
        lock (_sync) Hear(data);
    }

    private void Hear(byte[] wire)
    {
        string f = Encoding.Latin1.GetString(wire);
        int text = f.IndexOf('\u0002'), end = f.IndexOf('\u0003');
        if (Baud is not (0 or 9600) || f[0] != '\u0001' || f[^1] != '\u0004' || text != 4 || end != f.Length - 4 || f[(end + 1)..^1] != Sum(f[1..text] + f[(text + 1)..end]))
        {
            _heard.Add("noise");
            return;
        }
        string what = f[1..text], said = f[(text + 1)..end];
        _heard.Add(what + " " + said);
        if (Mute) return;
        switch (what, said.Split(','))
        {
            case ("R0D", ["6A"]): Say("A0D", "6A,24.00,08,04,06,06,08,08,06,06,04,12,12,12,12,12,A"); break;
            case ("R0D", ["69"]): Say("A0D", "69," + (Rate / 10000).ToString("0.00000", CultureInfo.InvariantCulture) + ",0.00000,A"); break;
            case ("R0D", ["6B"]): Say("A0D", "6B," + Bits(i => _main && _switch[i] && (SaysItsSwitches || _ordered[i])) + ",A"); break;
            case ("R0D", ["6D"]): Say("A0D", "6D,L,00,A"); break;
            case ("S0C", ["68", var rate]):
                if (!KeepsRate) Rate = double.Parse(rate, CultureInfo.InvariantCulture) * 10000;
                Say("V0C", said);
                break;
            case ("S0C", ["6C", .. var open]) when open.Length == 13:
                if (LoseOrders > 0) { LoseOrders--; return; }
                for (int i = 0; i < 13; i++) _ordered[i] = open[i] == "1";
                Say("N0C", said);
                break;
        }
    }

    private static string Bits(Func<int, bool> on) => string.Join(',', Enumerable.Range(0, 13).Select(i => on(i) ? "1" : "0"));
    private static string Sum(string s) => s.Aggregate(0, (x, c) => x ^ c).ToString("X2", CultureInfo.InvariantCulture);

    public void Say(string what, string text) { if (!Mute) In.Add(Encoding.Latin1.GetBytes("\u0001" + what + "\u0002" + text + "\u0003" + Sum(what + text) + "\u0004")); }
}
