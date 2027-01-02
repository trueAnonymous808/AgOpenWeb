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
/// An AG-Tronik with seven sections at the other end of the cable. It confirms each order, and tells its switches when one of them is moved and
/// after an order for the sections. Each sentence ends with the next one's dollar sign when <see cref="NoLineEnds"/>.
/// </summary>
internal sealed class EmulatedAgTronik : IHostSerialPort
{
    public readonly BlockingCollection<byte[]> In = new();
    private readonly object _sync = new();
    private readonly List<(long At, string Text)> _heard = new();
    private readonly bool[] _ordered = new bool[7], _switch = [true, true, true, true, true, true, true];
    private bool _main = true, _auto = true;
    public Func<long> Time = () => Environment.TickCount64;
    public int Opened, OpenNow, Baud, LoseOrders, Speed = -1;
    public volatile bool Unplugged, Mute, NoLineEnds;

    /// <summary>What it was told and asked, and when: "SCT,1,1,0,0,0,0,0".</summary>
    public (long At, string Text)[] Heard { get { lock (_sync) return _heard.ToArray(); } }
    /// <summary>What comes out of the boom.</summary>
    public string Sections { get { lock (_sync) return string.Concat(Enumerable.Range(0, 7).Select(i => _main && _switch[i] && (!_auto || _ordered[i]) ? '1' : '0')); } }

    // ---- what the driver does ----

    public void Switch(int section, bool on) { lock (_sync) { _switch[section - 1] = on; Tell(); } }
    public void Main(bool on) { lock (_sync) { _main = on; Tell(); } }
    public void Auto(bool on) { lock (_sync) { _auto = on; Tell(); } }
    public void Beat() => Say("SWT");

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
        lock (_sync) Hear(Encoding.Latin1.GetString(data));
    }

    private void Hear(string s)
    {
        int star = s.LastIndexOf('*');
        if (Baud is not (0 or 115200) || !s.StartsWith("$PAVPAGT,") || !s.EndsWith("\r\n") || star != s.Length - 5 || s[(star + 1)..^2] != Sum(s[1..star])) { _heard.Add((Time(), "noise")); return; }
        string text = s[9..star];
        _heard.Add((Time(), text));
        if (Mute) return;
        switch (text.Split(','))
        {
            case ["WDT"]: Say("WDT,0250,0250,0250,0300,0250,0250,0250"); break;
            case ["VER"]: Say("VER,1.23"); break;
            case ["SPD", var v]: Speed = int.Parse(v, CultureInfo.InvariantCulture); Say("ACK,SPD"); break;
            case ["SCT", .. var open] when open.Length == 7:
                if (LoseOrders > 0) { LoseOrders--; break; }
                for (int i = 0; i < 7; i++) _ordered[i] = open[i] == "1";
                Tell();
                Say("ACK,SCT");
                break;
        }
    }

    private void Tell() => Say("SWT," + (_auto ? "A" : "M") + (_main ? ",1" : ",0") + string.Concat(_switch.Select(on => on ? ",1" : ",0")));
    private static string Sum(string s) => s.Aggregate(0, (x, c) => x ^ c).ToString("X2", CultureInfo.InvariantCulture);
    public void Say(string text) { if (!Mute) In.Add(Encoding.Latin1.GetBytes("$PAVPAGT," + text + "*" + Sum("PAVPAGT," + text) + (NoLineEnds ? "" : "\r\n"))); }
}
