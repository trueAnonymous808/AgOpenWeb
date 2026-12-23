// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using System.Collections.Generic;
using System.Text;

namespace AgOpenWeb.Services.Gps.Tdcp
{
    /// <summary>
    /// The text <see cref="Rtcm3Frames"/> leaves over, made safe for the NMEA parser: only whole printable lines that
    /// start with '$' (NMEA, Unicore answers) or '#' (Unicore logs) go on, each ended with CR LF. The bytes of a broken
    /// or cut binary frame come out of the frame parser as "text"; a '$' in them used to join the next sentence into
    /// one with a bad checksum, so that fix was lost. A line may come in parts over several calls.
    /// </summary>
    public sealed class NmeaLineFilter
    {
        /// <summary>Longer than any NMEA or Unicore line: more without a line end is not a line.</summary>
        public const int MaxLine = 1024;

        private readonly StringBuilder line = new StringBuilder();
        private bool inLine;

        /// <summary>The whole lines found in these bytes (and the part of a line kept from before).</summary>
        public string Take(IList<byte> text)
        {
            StringBuilder lines = null;
            for (int i = 0; i < text.Count; i++)
            {
                byte b = text[i];
                if (b == (byte)'$' || b == (byte)'#')
                {
                    line.Clear();
                    line.Append((char)b);
                    inLine = true;
                    continue;
                }
                if (!inLine) continue;
                if (b == (byte)'\r' || b == (byte)'\n')
                {
                    if (line.Length > 1)
                    {
                        if (lines == null) lines = new StringBuilder();
                        lines.Append(line).Append("\r\n");
                    }
                    line.Clear();
                    inLine = false;
                }
                else if (b < 0x20 || b > 0x7E || line.Length >= MaxLine)
                {
                    line.Clear();   // binary data or a runaway: not a line
                    inLine = false;
                }
                else line.Append((char)b);
            }
            return lines == null ? "" : lines.ToString();
        }
    }
}
