// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using AgOpenWeb.Services.Gps.Tdcp;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Configurator;

/// <summary>
/// Picks a receiver's answers to configuration commands out of its serial stream, as the AiO firmware's GNSS
/// bridge does on the module: u-blox ACK/NAK, MON, CFG and SEC frames, and Unicore "$command,..." answers and
/// "#..." logs. For a receiver on a serial port of this computer (or a module passing the raw stream on), so the
/// configurator gets its answers there too. Feed it what Rtcm3Frames split the stream into.
/// </summary>
public sealed class ReceiverReplies
{
    private const int MaxLine = 512;

    private readonly List<byte> line = new List<byte>();
    private bool overflow;

    /// <summary>The answers among the frames and the text bytes; a text line may come over several reads.</summary>
    public void Take(List<byte[]> frames, List<byte> text, List<byte[]> replies)
    {
        foreach (byte[] f in frames)
            if (IsConfigReply(f)) replies.Add(f);

        foreach (byte b in text)
        {
            if (b == '\r' || b == '\n')
            {
                if (!overflow && line.Count > 0 && (line[0] == '#' || StartsWithCommand())) replies.Add(line.ToArray());
                line.Clear();
                overflow = false;
            }
            else if (b == '$' || b == '#')
            {
                // a new sentence starts: whatever was before it is not a whole line
                line.Clear();
                overflow = false;
                line.Add(b);
            }
            else if (line.Count >= MaxLine) overflow = true;
            else if (line.Count > 0) line.Add(b);
        }
    }

    /// <summary>A UBX answer the configurator waits for: ACK/NAK (0x05), MON (0x0A), CFG (0x06), SEC (0x27).</summary>
    public static bool IsConfigReply(byte[] frame)
    {
        if (frame == null || frame.Length < 8 || frame[0] != Rtcm3Frames.UbxSync1 || frame[1] != Rtcm3Frames.UbxSync2) return false;
        byte cls = frame[2];
        return cls == 0x05 || cls == 0x0A || cls == 0x06 || cls == 0x27;
    }

    private bool StartsWithCommand()
    {
        const string prefix = "$command";
        if (line.Count < prefix.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
            if (line[i] != prefix[i]) return false;
        return true;
    }
}
