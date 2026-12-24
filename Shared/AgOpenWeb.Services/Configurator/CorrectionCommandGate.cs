// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace AgOpenWeb.Services.Configurator;

/// <summary>
/// Receiver commands (AgIO's configurator) and RTCM corrections share the GPS module's UDP port 2233, and the
/// module writes each datagram straight to the receiver. Corrections go out in 256 byte pieces, so a command sent
/// at any moment could land inside a correction frame: that frame is lost and the command may be ignored. This
/// follows the RTCM framing of what went out and holds a command until the stream is between frames; it goes
/// right after the datagram that ends the frame. A stream that stops inside a frame frees the commands after
/// <see cref="MaxHoldMs"/> (from <see cref="Poll"/>), or at once when the stream is known to be cut (<see cref="Reset"/>).
///
/// Thread-safe: the sends happen under one lock, so nothing comes between a datagram and the commands after it.
/// </summary>
public sealed class CorrectionCommandGate
{
    /// <summary>Longest a command waits for a frame to end: well inside the configurator's 1500 ms answer wait,
    /// with <see cref="Poll"/> called about every 100 ms.</summary>
    public const double MaxHoldMs = 300;

    private readonly object _lock = new object();
    private readonly Func<double> _ms;
    private readonly List<Func<bool>> _held = new List<Func<bool>>();
    private double _heldSinceMs;

    // the RTCM framing of the bytes sent: 0 between frames, 1 after the preamble, 2 after the first length byte,
    // 3 inside the frame (_left bytes to go)
    private int _state;
    private int _lengthHigh;
    private int _left;

    /// <param name="millisecondsClock">Monotonic time in ms; null uses a Stopwatch.</param>
    public CorrectionCommandGate(Func<double> millisecondsClock = null)
    {
        _ms = millisecondsClock ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>No correction frame is partly sent.</summary>
    public bool BetweenFrames { get { lock (_lock) return _state == 0; } }

    /// <summary>A correction datagram: sent, then the commands held for the end of its frame, if it ended.</summary>
    public void Corrections(byte[] data, Action<byte[]> send)
    {
        lock (_lock)
        {
            send(data);
            for (int i = 0; i < data.Length; i++) Track(data[i]);
            if (_state == 0) Release();
            else ReleaseOverdue();
        }
    }

    /// <summary>
    /// A command: sent now when the stream is between frames (and nothing waits before it), else held. The result
    /// of the send when sent now; true when held.
    /// </summary>
    public bool Command(Func<bool> send)
    {
        lock (_lock)
        {
            ReleaseOverdue();
            if (_state == 0 && _held.Count == 0) return send();
            if (_held.Count == 0) _heldSinceMs = _ms();
            _held.Add(send);
            return true;
        }
    }

    /// <summary>From a timer: commands held too long go anyway (the stream stopped inside a frame).</summary>
    public void Poll()
    {
        lock (_lock) ReleaseOverdue();
    }

    /// <summary>
    /// The correction stream was cut (its queue cleared, the client stopped): the frame partly sent will not end,
    /// so the commands held for it go now and the next datagram starts between frames.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _state = 0;
            Release();
        }
    }

    private void ReleaseOverdue()
    {
        if (_held.Count == 0 || _ms() - _heldSinceMs < MaxHoldMs) return;
        _state = 0;   // whatever was cut off there is lost anyway
        Release();
    }

    private void Release()
    {
        foreach (Func<bool> send in _held) send();
        _held.Clear();
    }

    private void Track(byte b)
    {
        switch (_state)
        {
            case 0:
                if (b == 0xD3) _state = 1;
                break;
            case 1:
                if ((b & 0xFC) != 0) _state = b == 0xD3 ? 1 : 0;   // reserved bits set: no frame
                else
                {
                    _lengthHigh = b & 0x03;
                    _state = 2;
                }
                break;
            case 2:
                _left = ((_lengthHigh << 8) | b) + 3;   // the payload and the CRC
                _state = 3;
                break;
            default:
                if (--_left <= 0) _state = 0;
                break;
        }
    }
}
