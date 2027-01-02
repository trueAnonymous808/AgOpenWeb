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
/// A Bogballe CALIBRATOR with a spreader 24 m wide at the other end of the cable, as its maker describes it: it only answers. Nobody has written
/// down whether its word of being started falls when it is ordered to stop spreading: <see cref="StartFollowsOrder"/>.
/// </summary>
internal sealed class EmulatedBogballe : IHostSerialPort
{
    public readonly BlockingCollection<byte[]> In = new();
    private readonly object _sync = new();
    private readonly List<(long At, string Text)> _heard = new();
    private bool[] _parts = [true, true, true, true, true, true, true, true];
    private bool _started, _on = true;
    public Func<long> Time = () => Environment.TickCount64;
    /// <summary>1 UNIQ, 2 ICON, 3 ZURF, 4 ADON and TOTZ.</summary>
    public int Kind = 3;
    public int OpenNow, Baud, LoseOrders, Rate = 250, Tenths = 240;
    public double Speed = -1, Spreads = 24;
    /// <summary>In its hopper, kg; 0 and never anything else: it has no scale.</summary>
    public int Hopper;
    public volatile bool StartFollowsOrder, Mute, NewRatesOnly, KeepsRate;

    /// <summary>What it was told and asked, and when: "S:SOrlSE:0:".</summary>
    public (long At, string Text)[] Heard { get { lock (_sync) return _heard.ToArray(); } }
    /// <summary>Where it spreads.</summary>
    public string Sections { get { lock (_sync) return string.Concat(_parts.Select(p => _started && _on && (p || Kind < 3) ? '1' : '0')); } }

    /// <summary>Its own Start/Stop key.</summary>
    public void Start(bool on) { lock (_sync) _started = on; }

    public IHostSerialPort Open(int baud)
    {
        if (Interlocked.Increment(ref OpenNow) > 1) { Interlocked.Decrement(ref OpenNow); throw new UnauthorizedAccessException("in use"); }
        Baud = baud;
        return this;
    }

    public void Dispose() => Interlocked.Decrement(ref OpenNow);

    public int Read(byte[] buffer)
    {
        if (!In.TryTake(out byte[]? d, 20)) return 0;
        d.CopyTo(buffer, 0);
        return d.Length;
    }

    public void Write(byte[] data)
    {
        lock (_sync) Hear(Encoding.Latin1.GetString(data));
    }

    private void Hear(string s)
    {
        if (Baud is not (0 or 9600) || s.Length < 4 || s[0] != '{' || s[^1] != '}' || s[^2] != Sum(s[1..^2])) { _heard.Add((Time(), "noise")); return; }
        string text = s[1..^2];
        _heard.Add((Time(), text));
        if (Mute) return;
        if (LoseOrders > 0 && text.StartsWith("S:SOrl")) { LoseOrders--; return; }
        string I(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        switch (text.Split(':'))
        {
            case ["R", "CalSys", ""]: Say($"W:CalSys:{Kind}:"); break;
            case ["R", "SpdKmh", ""]: Say($"W:SpdKmh:{I(Math.Max(0, Speed))}:"); break;
            case ["R", "SOrlSE", ""]: Say($"W:SOrlSE:{(_on ? 1 : 0)}:"); break;
            case ["R", "SOrlBs", ""] when Kind >= 3: Say("W:SOrlBs:" + string.Concat(_parts.Select(p => p ? "1:" : "0:"))); break;
            case ["S", "SpdKmh", var v, ""]: Speed = double.Parse(v, CultureInfo.InvariantCulture); Say("A" + text[1..]); break;
            case ["S", "SOrlSE", var on, ""]: _on = on == "1"; Say("A" + text[1..]); break;
            case ["S", "SOrlWt", "1", var m, ""]: Spreads = double.Parse(m, CultureInfo.InvariantCulture); Say("A" + text[1..]); break;
            case ["S", "SOrlBs", .. var p, ""] when p.Length == 8 && Kind >= 3: _parts = p.Select(x => x == "1").ToArray(); Say("A" + text[1..]); break;
            case ["S", "AppRat", var kg, ""]: if (!KeepsRate) Rate = int.Parse(kg); Say("A" + text[1..]); break;
            case ["RS"]: Say($"WP00{(_started && (_on || !StartFollowsOrder) ? 1 : 0)}110311"[..11]); break;
            case ["RB"]: Say($"WB{Tenths:000}"); break;
            case ["RD"]: Say($"WD{Rate:000}"); break;
            case ["RA"]: Say($"WA{(Sections.Contains('1') ? Rate - 2 : 0):000}"); break;
            case ["RI"]: Say($"WI{Hopper:00000}"); break;
            case [var d] when d.StartsWith("SD") && d.Length is 5 or 6 && !NewRatesOnly: if (!KeepsRate) Rate = int.Parse(d[2..]); Say("A" + d[1..]); break;
        }
    }

    private static char Sum(string s) => (char)s.Aggregate(0, (x, c) => x ^ c) is var c && c is '\0' or '{' or '}' ? 'U' : c;
    public void Say(string text) { if (!Mute) In.Add(Encoding.Latin1.GetBytes("{" + text + Sum(text) + "}")); }
}
