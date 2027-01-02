// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using AgOpenWeb.Services.Serial;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>
/// An implement's terminal on the other end of the cable, with its own reading and writing of TUVR (none of the program's), so
/// that a mistake made twice shows. It takes orders for its sections only once it was told who we are, and only while its
/// master switch is on; it says what it has open when asked, after an order, and when the driver switches one. It says the rate
/// as a real QUANTRON-E2 said it, takes one only when it was told that we are here for the rate too, and says the old one when it
/// was not; what it does not know it refuses as that one did.
/// </summary>
internal sealed class EmulatedQuantron : IHostSerialPort
{
    public readonly BlockingCollection<byte[]> In = new();
    private readonly object _sync = new();
    private readonly List<(byte Function, byte[] Data)> _heard = new();
    private bool[] _open;
    private bool _greeted, _ratesToo;
    public int Opened, OpenNow, Baud, Questions;
    public volatile bool Unplugged, Mute, SaysNoSections;
    /// <summary>What it makes of the question for the rate: nothing at all; a refusal; and it says it but takes none.</summary>
    public volatile bool NoRate, RefusesRate, KeepsRate;
    /// <summary>To an order for its sections it first says what was open until now, and what is open now by itself after it, in words of their
    /// own (the real QUANTRON-E2 on 2027-01-02).</summary>
    public volatile bool SaysChangesItself;
    /// <summary>It opens one further out only together with those inside of it on its side (the real QUANTRON-E2).</summary>
    public volatile bool InnerFirst;
    /// <summary>What comes out, 0.1 kg/ha; it keeps saying the last one while it is stopped.</summary>
    public volatile uint Flow;
    /// <summary>The rate that is set there, kg/ha, and what it makes of one it is told.</summary>
    public double Rate = 200;
    public Func<double, double> Takes = r => r;
    public double[] Rates => Heard.Where(h => h.Function == 5 && h.Data.Length == 4).Select(h => BitConverter.ToUInt32(h.Data, 0) / 10.0).ToArray();
    private readonly List<byte[]> _noise = new();
    /// <summary>What came at a speed that is not its own.</summary>
    public IReadOnlyList<byte[]> Noise { get { lock (_sync) return _noise.ToArray(); } }
    private bool _master = true;

    /// <summary>Its own keys only shut: a section is open when it is ordered open and its key is on (a bridge's author saw a
    /// QUANTRON-A do so).</summary>
    public bool KeysOnlyShut;
    private bool[]? _keyOff, _wanted;

    public EmulatedQuantron(int sections = 8) => _open = new bool[sections];

    /// <summary>Changes what goes over the cable to the program (a fault on it).</summary>
    public Func<byte[], byte[]?>? Cable;
    /// <summary>Orders for the sections that get lost on the way.</summary>
    public int LoseOrders;

    public IReadOnlyList<(byte Function, byte[] Data)> Heard { get { lock (_sync) return _heard.ToArray(); } }
    public string Sections { get { lock (_sync) return string.Concat(_open.Select(o => o ? '1' : '0')); } }
    /// <summary>The orders for the sections, in the order they came: "8:11110000".</summary>
    public string[] Orders => Heard.Where(h => h.Function == 6 && h.Data.Length > 0).Select(h => Text(h.Data)).ToArray();
    public (uint Mm, byte Valid)[] Speeds => Heard.Where(h => h.Function == 0x81).Select(h => (BitConverter.ToUInt32(h.Data, 0), h.Data[4])).ToArray();

    private static string Text(byte[] d)
    {
        int n = d[1] + 256 * d[2];
        return n + ":" + string.Concat(Enumerable.Range(0, n).Select(i => (d[3 + i / 8] >> (i % 8) & 1) != 0 ? '1' : '0'));
    }

    // ---- what the driver does ----

    public void Hand(int section, bool open)
    {
        lock (_sync)
        {
            if (KeysOnlyShut)
            {
                (_keyOff ??= new bool[_open.Length])[section - 1] = !open;
                open &= _wanted?[section - 1] ?? false;
            }
            _open[section - 1] = open;
            SaySections();
        }
    }

    /// <summary>Stop shuts all of them, Start opens what it is told to.</summary>
    public void Switch(bool on)
    {
        lock (_sync)
        {
            _master = on;
            if (on) return;
            Array.Clear(_open);
            SaySections();
        }
    }

    /// <summary>Stopped without a word: the next answer shows it.</summary>
    public void SwitchQuietly(bool on) { lock (_sync) _master = on; }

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
        if (Baud is not (0 or 38400)) { lock (_sync) _noise.Add(data); return; }   // at another speed it is noise
        lock (_sync) Hear(data);
    }

    private void Hear(byte[] wire)
    {
        if (Unframed(wire) is not { } body) { _heard.Add((0xEE, wire)); return; }
        byte function = body[0];
        byte[] data = body[1..];
        if (function == 6 && data.Length > 0 && LoseOrders > 0) { LoseOrders--; return; }
        _heard.Add((function, data));
        if (Mute) return;
        switch (function)
        {
            case 0:
                Questions++;
                Say(0, [data[0], (byte)(_master ? 1 : 0), 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(Flow), 0, 0]);
                break;
            case 0x80:
                _greeted = data is [1, 0, 0, 0, 1, 4, 0, 0, 2 or 3, 0];
                _ratesToo = _greeted && data[8] == 3;
                break;
            case 5 when NoRate: break;
            case 5 when RefusesRate || data.Length == 4 && KeepsRate: Refuse(wire); break;
            case 5:
                if (data.Length == 4 && _ratesToo) Rate = Takes(BitConverter.ToUInt32(data, 0) / 10.0);
                Say(5, BitConverter.GetBytes((uint)Math.Round(Rate * 10)));
                break;
            case 6 when data.Length == 0: SaySections(); break;
            case 6:
                string order = Text(data)[(Text(data).IndexOf(':') + 1)..], before = Sections;
                if (SaysChangesItself) SaySections();
                if (_greeted && _master) for (int i = 0; i < _open.Length; i++) 
                {
                    (_wanted ??= new bool[_open.Length])[i] = i < order.Length && order[i] == '1';
                    _open[i] = _wanted[i] && _keyOff?[i] != true;
                }
                if (InnerFirst)
                    for (int half = _open.Length / 2, i = 1; i < half; i++)
                    {
                        _open[half - 1 - i] &= _open[half - i];
                        _open[half + i] &= _open[half + i - 1];
                    }
                if (!SaysChangesItself) SaySections();
                else if (Sections != before) SayChange();
                break;
        }
    }

    private void Refuse(byte[] wire) => Say(0xE0, [3, .. wire]);

    private void SaySections()
    {
        if (SaysNoSections) return;
        var d = new byte[3 + (_open.Length + 7) / 8];
        d[0] = 0x80; d[1] = (byte)_open.Length;
        for (int i = 0; i < _open.Length; i++) if (_open[i]) d[3 + i / 8] |= (byte)(1 << i % 8);
        Say(6, d);
    }

    private void SayChange()
    {
        int open = Enumerable.Range(0, _open.Length).Sum(i => _open[i] ? 1 << i : 0);
        Say(0x55, [1, 6, 5, 0, (byte)open, (byte)(open >> 8), 0, 0x80]);
    }

    public void Say(byte function, byte[] data)
    {
        byte[]? wire = Framed(0x8F, function, data);
        if (Cable != null) wire = Cable(wire);
        if (wire != null && !Mute) In.Add(wire);
    }

    public static byte[] Framed(byte who, byte function, byte[] data)
    {
        byte[] body = [0xAA, function, .. data];
        int sum = body.Sum(b => b);
        byte[] inner = [who, .. body, (byte)(sum & 255), (byte)(sum / 256)];
        return [0x10, .. inner.SelectMany(b => b == 0x10 ? new byte[] { 0x10, 0x10 } : new[] { b }), 0x10, 3];
    }

    // function + data of one whole question; null: it is none
    private static byte[]? Unframed(byte[] w)
    {
        if (w.Length < 8 || w[0] != 0x10 || w[1] != 0x8E || w[2] != 0xAA || w[^2] != 0x10 || w[^1] != 3) return null;
        var inner = new List<byte>();
        for (int i = 2; i < w.Length - 2; i++)
        {
            inner.Add(w[i]);
            if (w[i] == 0x10 && w[++i] != 0x10) return null;
        }
        int sum = inner.Take(inner.Count - 2).Sum(b => b);
        return inner[^2] == (sum & 255) && inner[^1] == sum / 256 ? inner.Skip(1).Take(inner.Count - 3).ToArray() : null;
    }
}
