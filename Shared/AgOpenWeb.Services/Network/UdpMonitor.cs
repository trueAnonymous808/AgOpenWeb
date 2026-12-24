// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Network;

/// <summary>
/// AgIO's UDP monitor: a line for each packet to and from the modules, kept only while a page looks (its last look not
/// older than <see cref="WatchedFor"/>).
/// </summary>
public sealed class UdpMonitor : IDisposable
{
    public static readonly TimeSpan WatchedFor = TimeSpan.FromSeconds(5);
    private const int KeptLines = 1000;

    private readonly IUdpCommunicationService _udp;
    private readonly object _sync = new();
    private readonly List<string> _lines = new();
    private int _first;
    private long _lastLook;
    private bool _on, _nmea;

    public UdpMonitor(IUdpCommunicationService udp) => _udp = udp;

    public sealed record State(IReadOnlyList<string> Log, int Next);

    /// <summary>The lines from number <paramref name="from"/> on; looking keeps the monitor on. With <paramref name="nmea"/> also
    /// the receiver's sentences.</summary>
    public State Look(int from, bool nmea)
    {
        lock (_sync)
        {
            _nmea = nmea;
            _lastLook = Environment.TickCount64;
            if (!_on)
            {
                _on = true;
                _udp.DataReceived += Received;
                _udp.PacketSent += Sent;
            }
            int skip = Math.Clamp(from - _first, 0, _lines.Count);
            return new State(_lines.Skip(skip).ToList(), _first + _lines.Count);
        }
    }

    private void Received(object? sender, UdpDataReceivedEventArgs e)
    {
        if (e.PGN != 0) Add(e.RemoteEndPoint + "  <  " + e.PGN.ToString(CultureInfo.InvariantCulture));
        else if (_nmea) Add(Encoding.ASCII.GetString(e.Data).Trim());
    }

    private void Sent(byte[] data, IPEndPoint to) =>
        Add(to + "  >  " + (data.Length > 3 && data[0] == 0x80 && data[1] == 0x81 ? data[3].ToString(CultureInfo.InvariantCulture) : data.Length.ToString(CultureInfo.InvariantCulture) + " B"));

    private void Add(string text)
    {
        lock (_sync)
        {
            if (!_on) return;
            if (Environment.TickCount64 - _lastLook > WatchedFor.TotalMilliseconds) { Off(); return; }
            _lines.Add(DateTime.Now.ToString("ss.fff", CultureInfo.InvariantCulture) + "  " + text);
            if (_lines.Count <= KeptLines) return;
            _first += _lines.Count - KeptLines;
            _lines.RemoveRange(0, _lines.Count - KeptLines);
        }
    }

    private void Off()
    {
        _on = false;
        _udp.DataReceived -= Received;
        _udp.PacketSent -= Sent;
    }

    public void Dispose() { lock (_sync) if (_on) Off(); }
}
