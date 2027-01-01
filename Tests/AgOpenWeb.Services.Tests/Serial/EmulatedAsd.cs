// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using AgOpenWeb.Services.Serial;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>
/// A terminal that speaks ASD ("GPS Control") at the other end of a cable: it answers each question, and says nothing by itself but
/// what it is when it is greeted. What it says, the rate and the number and widths of its sections, is as a real QUANTRON-E2 said it;
/// how it takes an order is as it was seen on an Amazone Amados (the rate) and as another program sends it (the sections).
/// </summary>
internal sealed class EmulatedAsd : IHostSerialPort
{
    public readonly BlockingCollection<byte[]> In = new();
    private readonly object _sync = new();
    private readonly List<byte[]> _heard = new();
    private readonly bool[] _open = new bool[16];
    private readonly double[] _sides = [200, 200];
    private bool _greeted;
    /// <summary>How many sections it says it has when it is greeted; 0: it does not say.</summary>
    public int Has = 8;
    public int Opened, OpenNow, Baud;
    public volatile bool Unplugged, Mute, NoSections, OnlySides, NoRate, Deaf, Echo;
    /// <summary>Spreading is not started there: it takes no order for its sections, and says nothing of that (a real QUANTRON-E2).</summary>
    public volatile bool Stopped;
    /// <summary>It keeps to rates of its own (rounded, or the most it can).</summary>
    public Func<double, double> Takes = r => Math.Round(r);
    public int LoseOrders, LoseRates;
    /// <summary>What it does now: the rate that comes out, the width it works at (m), its own speed (km/h); its counters for the area (10 m²)
    /// and the way (m). What it does not know it refuses.</summary>
    public float Actual = 190, Width = 18, Speed = 11.5f;
    public uint Area = 842, Way = 3200;
    public volatile byte[] Unknown = [];

    /// <summary>What it was told, without frame and checksum: what, deed, length, data.</summary>
    public IReadOnlyList<byte[]> Heard { get { lock (_sync) return _heard.ToArray(); } }
    public string Sections { get { lock (_sync) return string.Concat(_open.Select(o => o ? '1' : '0')); } }
    public double Rate { get { lock (_sync) return (_sides[0] + _sides[1]) / 2; } }
    public string[] Orders => Heard.Where(h => h[0] == 0x55 && h[1] == 1).Select(h => Convert.ToHexString(h[3..])).ToArray();
    public string[] Rates => Heard.Where(h => h[0] == 0 && h[1] == 1).Select(h => h[5] + ":" + BitConverter.ToSingle(h, 6)).ToArray();

    // ---- what the driver does ----

    public void Hand(int section, bool open) { lock (_sync) _open[section - 1] = open; }
    public void Dial(double rate) { lock (_sync) _sides[0] = _sides[1] = rate; }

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
        if (Echo) { In.Add(data); return; }
        if (Baud is not (0 or 19200)) { lock (_sync) _heard.Add([0xEE, .. data]); return; }   // at another speed it is noise
        lock (_sync) Hear(data);
    }

    private void Hear(byte[] wire)
    {
        if (Unframed(wire) is not { } q) { _heard.Add([0xEE, .. wire]); return; }
        _heard.Add(q);
        if (Mute) return;
        if (q is [1, 3, 2, 8, 1]) { _greeted = true; SayWhatItIs(); Say(0, 3, [8, 1]); return; }
        if (!_greeted) return;
        switch (q)
        {
            case [0x55, 2, 2, 5, 0] when !NoSections: Say(0x55, 1, [5, 0, Bits(0), Bits(8), 0, 0x80]); return;
            case [0x55, 1, 6, 5, 0, var low, var high, 0, 0x80] when !NoSections:
                if (LoseOrders > 0) { LoseOrders--; return; }
                if (Stopped) return;
                if (!Deaf) for (int i = 0; i < 16; i++) _open[i] = ((low | high << 8) >> i & 1) != 0;
                Say(0, 5, [0x55, 1]);
                return;
            case [0, 2, 3, 5, 0, 0] when !NoRate: Say(0, 1, [5, 0, 0, .. BitConverter.GetBytes((float)((_sides[0] + _sides[1]) / 2))]); return;
            case [0, 1, 7, 5, 0, var side, _, _, _, _] when !NoRate && !(OnlySides && side == 0):
                if (LoseRates > 0) { LoseRates--; return; }
                double rate = Takes(BitConverter.ToSingle(q, 6));
                if (side is 0 or 1) _sides[0] = rate;
                if (side is 0 or 2) _sides[1] = rate;
                Say(0, 5, [0, 1]);
                return;
            case [0x10 or 0x20 or 0x30 or 0x40, 2, 3, 5, 0, 0] when !Unknown.Contains(q[0]):
                Say(q[0], 1, [5, 0, 0, .. q[0] switch { 0x10 => BitConverter.GetBytes(Way), 0x30 => BitConverter.GetBytes(Area), 0x20 => BitConverter.GetBytes(Actual), _ => BitConverter.GetBytes(Width) }]);
                return;
            case [0x50, 2, 3, 5, 0, 0] when !Unknown.Contains(q[0]): Say(0x50, 1, [5, 0, .. BitConverter.GetBytes(Speed)]); return;   // (seen without the third byte)
            default: Say(0, 4, [q[0], q[1], 1]); return;
        }
    }

    // All that before it greets back, as the QUANTRON-E2 does it.
    private void SayWhatItIs()
    {
        Say(0x45, 1, [5, 0, 0, 0, 0, 0]);
        Say(0x46, 1, [5, 0, 0x33, 0xC6, 0xFF, 0xFF]);
        Say(0x25, 1, [5, 0, 0x5C, 0x76, 0, 0]);
        Say(0x35, 1, [5, 0, 0x2C, 1, 0, 0]);
        Say(0x40, 1, [5, 0, 0, .. BitConverter.GetBytes(Width)]);
        if (Has == 0) return;
        Say(0x54, 1, [5, 0, (byte)Has]);
        for (int i = 1; i <= Has; i++) Say(0x40, 1, [5, 0, (byte)i, .. BitConverter.GetBytes(Width / Has)]);
    }

    private byte Bits(int from) => (byte)Enumerable.Range(0, 8).Sum(i => _open[from + i] ? 1 << i : 0);

    public void Say(byte thing, byte deed, byte[] data) { if (!Mute) In.Add(Framed(thing, deed, data)); }

    public static byte[] Framed(byte thing, byte deed, byte[] data)
    {
        byte[] body = [thing, deed, (byte)data.Length, .. data];
        body = [.. body, (byte)-body.Sum(b => b)];
        return [2, .. body.SelectMany(b => b is 2 or 4 or 0x10 ? new byte[] { 0x10, b } : new[] { b }), 4];
    }

    private static byte[]? Unframed(byte[] w)
    {
        if (w.Length < 6 || w[0] != 2 || w[^1] != 4) return null;
        var inner = new List<byte>();
        for (int i = 1; i < w.Length - 1; i++)
        {
            if (w[i] is 2 or 4) return null;
            inner.Add(w[i] == 0x10 ? w[++i] : w[i]);
        }
        return inner.Count == 4 + inner[2] && (byte)inner.Sum(b => b) == 0 ? inner.Take(inner.Count - 1).ToArray() : null;
    }
}
