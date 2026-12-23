// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;

namespace AgOpenWeb.Services.Gps.Tdcp;

/// <summary>
/// The receiver's binary frames out of what a GPS module passes on over the network. A frame longer than one datagram comes in
/// parts, and the parts after the first start anywhere in it. What is left of such datagrams goes on as sentences.
/// </summary>
public sealed class RawGnssStream
{
    private readonly object _sync = new();   // each network interface has a receiving thread of its own
    private readonly Rtcm3Frames _frames = new();
    private readonly NmeaLineFilter _lines = new();
    private readonly List<byte> _text = new();

    /// <summary>
    /// Whether the datagram has a part of a binary frame in it. Then <paramref name="frames"/> are the whole ones found and
    /// <paramref name="sentences"/> the lines between them; otherwise nothing was touched, and it goes on as it is.
    /// </summary>
    public bool Take(byte[] data, out IReadOnlyList<byte[]> frames, out string[] sentences)
    {
        frames = System.Array.Empty<byte[]>();
        sentences = System.Array.Empty<string>();
        lock (_sync)
        {
            if (data.Length == 0 || (_frames.Waiting ? Rtcm3Frames.IsWholePgn(data) : !HasFrame(data))) return false;
            var found = new List<byte[]>();
            _text.Clear();
            _frames.Feed(data, data.Length, found, _text);
            frames = found;
            if (_text.Count > 0)
                sentences = _lines.Take(_text).Split("\r\n", System.StringSplitOptions.RemoveEmptyEntries);
            return true;
        }
    }

    private static bool HasFrame(byte[] data)
    {
        if (data.Length < 2) return false;
        if (data[0] == Rtcm3Frames.Preamble || (data[0] == Rtcm3Frames.UbxSync1 && data[1] == Rtcm3Frames.UbxSync2)) return true;
        if (data[0] != (byte)'$' && data[0] != (byte)'#') return false;
        foreach (byte b in data)
            if (b > 127) return true;   // sentences with binary after them
        return false;
    }
}
