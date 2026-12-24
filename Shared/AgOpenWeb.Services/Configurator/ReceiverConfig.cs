// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AgOpenWeb.Services.Configurator;

public enum ReceiverKind { Unknown, Um982, UbloxF9P }

/// <summary>
/// What the configurator sends to a GNSS receiver and reads back: u-blox UBX frames (CFG-VALSET built from a
/// u-center / Config-O-Matic configuration dump, MON-VER, ACK/NAK) and Unicore text commands with their answers.
/// </summary>
public static class ReceiverConfig
{
    // ---- u-blox ----

    public const byte LayerRam = 0x01, LayerBbr = 0x02, LayerFlash = 0x04;
    public const int MaxItemsPerValSet = 64;

    /// <summary>
    /// The largest CFG-VALSET payload sent: the frame (payload + 8) must fit in one datagram the AiO firmwares take
    /// (512 bytes; more is cut off or, in older firmwares, overruns their buffer).
    /// </summary>
    public const int MaxValSetPayload = 480;

    // CFG-MSGOUT keys of the raw measurements on UART1 and USB (for TDCP)
    public const uint KeyRawxUart1 = 0x209102A5, KeyRawxUsb = 0x209102A7;
    public const uint KeySfrbxUart1 = 0x20910232, KeySfrbxUsb = 0x20910234;

    /// <summary>
    /// The F9P's raw measurements for TDCP, every F9pTdcpRawRate-th navigation epoch, on UART1 (to a module) and USB
    /// (straight to the PC): the receiver may be reached on either.
    /// </summary>
    /// <summary>
    /// Raw output on every 2nd epoch (5 Hz at 10 Hz). Every epoch at 10 Hz with 4 GNSS in RTK overloaded the F9P in
    /// the field: it skipped RTK epochs (6-7 Hz instead of 10) and dropped the fix straight to DGPS. TDCP takes raw
    /// data slower than the fixes (TdcpEngine "waiting"), as with the UM982's 5 Hz.
    /// </summary>
    public const ulong F9pTdcpRawRate = 2;

    public static IEnumerable<KeyValuePair<uint, ulong>> F9pTdcpItems(bool on)
    {
        ulong rate = on ? F9pTdcpRawRate : 0u;
        return new[]
        {
            new KeyValuePair<uint, ulong>(KeyRawxUart1, rate),
            new KeyValuePair<uint, ulong>(KeySfrbxUart1, rate),
            new KeyValuePair<uint, ulong>(KeyRawxUsb, rate),
            new KeyValuePair<uint, ulong>(KeySfrbxUsb, rate)
        };
    }

    public static byte[] UbxFrame(byte cls, byte id, byte[] payload)
    {
        payload = payload ?? new byte[0];
        var f = new byte[8 + payload.Length];
        f[0] = 0xB5;
        f[1] = 0x62;
        f[2] = cls;
        f[3] = id;
        f[4] = (byte)(payload.Length & 0xFF);
        f[5] = (byte)(payload.Length >> 8);
        Array.Copy(payload, 0, f, 6, payload.Length);
        byte a = 0, b = 0;
        for (int i = 2; i < 6 + payload.Length; i++)
        {
            a += f[i];
            b += a;
        }
        f[6 + payload.Length] = a;
        f[7 + payload.Length] = b;
        return f;
    }

    public static byte[] PollMonVer() => UbxFrame(0x0A, 0x04, null);

    /// <summary>The byte size of a configuration item's value, from its key (u-blox: bits 28-30).</summary>
    public static int ValueSize(uint key)
    {
        switch ((key >> 28) & 0x7)
        {
            case 1:
            case 2: return 1;
            case 3: return 2;
            case 4: return 4;
            case 5: return 8;
            default: throw new ArgumentException("Configuration key " + key.ToString("X8", CultureInfo.InvariantCulture) + " has no valid size");
        }
    }

    /// <summary>
    /// CFG-VALSET frames writing the items to the given layers: at most 64 items and <see cref="MaxValSetPayload"/>
    /// payload bytes each.
    /// </summary>
    public static List<byte[]> ValSetFrames(IEnumerable<KeyValuePair<uint, ulong>> items, byte layers)
    {
        var frames = new List<byte[]>();
        List<byte> payload = null;
        int count = 0;
        foreach (KeyValuePair<uint, ulong> kv in items)
        {
            int size = ValueSize(kv.Key);
            if (payload != null && (count == MaxItemsPerValSet || payload.Count + 4 + size > MaxValSetPayload))
            {
                frames.Add(UbxFrame(0x06, 0x8A, payload.ToArray()));
                payload = null;
            }
            if (payload == null)
            {
                payload = new List<byte> { 0x00, layers, 0x00, 0x00 };
                count = 0;
            }
            payload.AddRange(BitConverter.GetBytes(kv.Key));
            byte[] v = BitConverter.GetBytes(kv.Value);
            for (int i = 0; i < size; i++) payload.Add(v[i]);
            count++;
        }
        if (payload != null) frames.Add(UbxFrame(0x06, 0x8A, payload.ToArray()));
        return frames;
    }

    /// <summary>
    /// The configuration items of a u-center "Generation 9 configuration" dump, as Config-O-Matic ships them:
    /// lines "CFG-VALGET - 06 8B len len version layer pos pos (key value)...". Other lines are skipped.
    /// </summary>
    public static List<KeyValuePair<uint, ulong>> ParseUcenterDump(string text)
    {
        var items = new List<KeyValuePair<uint, ulong>>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("CFG-VALGET", StringComparison.OrdinalIgnoreCase)) continue;
            int dash = line.IndexOf('-', "CFG-VALGET".Length);
            if (dash < 0) continue;
            byte[] b = line.Substring(dash + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(h => byte.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            if (b.Length < 8 || b[0] != 0x06 || b[1] != 0x8B) continue;
            int len = b[2] | (b[3] << 8);
            int end = Math.Min(b.Length, 4 + len);
            int i = 4 + 4;   // version, layer, position
            while (i + 4 <= end)
            {
                uint key = BitConverter.ToUInt32(b, i);
                i += 4;
                int size = ValueSize(key);
                if (i + size > end) break;
                ulong value = 0;
                for (int k = 0; k < size; k++) value |= (ulong)b[i + k] << (8 * k);
                i += size;
                items.Add(new KeyValuePair<uint, ulong>(key, value));
            }
        }
        return items;
    }

    /// <summary>UBX-ACK-ACK / ACK-NAK: whether it was taken, and for which message.</summary>
    public static bool TryParseAck(byte[] f, out bool acknowledged, out byte cls, out byte id)
    {
        acknowledged = false;
        cls = id = 0;
        if (f == null || f.Length < 10 || f[0] != 0xB5 || f[1] != 0x62 || f[2] != 0x05 || (f[3] != 0x01 && f[3] != 0x00)) return false;
        acknowledged = f[3] == 0x01;
        cls = f[6];
        id = f[7];
        return true;
    }

    /// <summary>UBX-MON-VER: software, hardware and the extension lines (FWVER=..., MOD=ZED-F9P, ...).</summary>
    public static bool TryParseMonVer(byte[] f, out string text)
    {
        text = null;
        if (f == null || f.Length < 8 + 40 || f[0] != 0xB5 || f[1] != 0x62 || f[2] != 0x0A || f[3] != 0x04) return false;
        int len = f[4] | (f[5] << 8);
        var parts = new List<string> { Ascii(f, 6, 30), Ascii(f, 36, 10) };
        for (int o = 40; o + 30 <= len && 6 + o + 30 <= f.Length; o += 30) parts.Add(Ascii(f, 6 + o, 30));
        text = string.Join(", ", parts.Where(p => p.Length > 0));
        return true;
    }

    private static string Ascii(byte[] f, int start, int max)
    {
        int n = 0;
        while (n < max && start + n < f.Length && f[start + n] != 0) n++;
        return Encoding.ASCII.GetString(f, start, n).Trim();
    }

    // ---- Unicore (UM982) ----

    /// <summary>The raw measurements for TDCP on the port the receiver talks to the module on: MSM4 and ephemerides.</summary>
    public static readonly string[] Um982TdcpOn =
    {
        "RTCM1074 COM1 0.2", "RTCM1084 COM1 0.2", "RTCM1094 COM1 0.2", "RTCM1124 COM1 0.2",
        "RTCM1019 COM1 10", "RTCM1020 COM1 10", "RTCM1042 COM1 10", "RTCM1046 COM1 10"
    };

    public static readonly string[] Um982TdcpOff =
    {
        "UNLOG COM1 RTCM1074", "UNLOG COM1 RTCM1084", "UNLOG COM1 RTCM1094", "UNLOG COM1 RTCM1124",
        "UNLOG COM1 RTCM1019", "UNLOG COM1 RTCM1020", "UNLOG COM1 RTCM1042", "UNLOG COM1 RTCM1046"
    };

    public const string Um982Version = "VERSIONA";
    public const string Um982Save = "SAVECONFIG";

    /// <summary>The commands of a Config-O-Matic UM982 file (one per line; its "Version" header skipped).</summary>
    public static List<string> ParseUnicoreCommands(string text)
    {
        return text.Split('\n')
            .Select(l => l.Trim().TrimStart('﻿'))
            .Where(l => l.Length > 0 && !l.StartsWith("Version", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("//", StringComparison.Ordinal))
            .ToList();
    }

    public static byte[] UnicoreCommand(string command) => Encoding.ASCII.GetBytes(command.Trim() + "\r\n");

    /// <summary>"$command,GPGGA COM1 0.1,response: OK*xx": the command and whether it was taken.</summary>
    public static bool TryParseUnicoreAnswer(string line, out string command, out bool ok)
    {
        command = null;
        ok = false;
        if (line == null || !line.StartsWith("$command,", StringComparison.OrdinalIgnoreCase)) return false;
        int resp = line.IndexOf(",response:", StringComparison.OrdinalIgnoreCase);
        if (resp < 0) return false;
        command = line.Substring(9, resp - 9).Trim();
        string answer = line.Substring(resp + 10);
        int star = answer.IndexOf('*');
        if (star >= 0) answer = answer.Substring(0, star);
        ok = answer.Trim().StartsWith("OK", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    /// <summary>Which receiver answered: a Unicore #VERSIONA log or a u-blox MON-VER.</summary>
    public static ReceiverKind KindFromAnswer(byte[] data)
    {
        if (data == null || data.Length == 0) return ReceiverKind.Unknown;
        if (TryParseMonVer(data, out _)) return ReceiverKind.UbloxF9P;   // u-blox: what the AiO boards carry is an F9P
        string s = Encoding.ASCII.GetString(data);
        if (s.StartsWith("#VERSIONA", StringComparison.OrdinalIgnoreCase) && s.IndexOf("UM982", StringComparison.OrdinalIgnoreCase) >= 0) return ReceiverKind.Um982;
        if (s.StartsWith("$command", StringComparison.OrdinalIgnoreCase)) return ReceiverKind.Um982;
        return ReceiverKind.Unknown;
    }
}
