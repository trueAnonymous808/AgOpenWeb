// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services;

/// <summary>
/// The base station position in RTCM 1005 and 1006: an ECEF position (X, Y, Z) of the antenna reference
/// point in 0.1 mm steps, turned into latitude and longitude.
/// </summary>
internal static class RtcmBasePosition
{
    // Message layout, in bits from the start of the frame (3 bytes of header first):
    // type 12, station 12, ITRF year 6, 4 indicators, X 38, 1+1, Y 38, 2, Z 38.
    private const int HeaderBits = 24, XBit = HeaderBits + 34, YBit = HeaderBits + 74, ZBit = HeaderBits + 114, CoordinateBits = 38;
    private const int MinimumBytes = (HeaderBits + 152 + 7) / 8;

    /// <param name="message">A whole frame, header and checksum included.</param>
    public static bool TryDecode(ReadOnlySpan<byte> message, out double latitude, out double longitude)
    {
        latitude = longitude = double.NaN;
        if (message.Length < MinimumBytes) return false;
        double x = Signed(message, XBit) * 0.0001, y = Signed(message, YBit) * 0.0001, z = Signed(message, ZBit) * 0.0001;
        if (x == 0 && y == 0 && z == 0) return false;   // a base without a position yet sends zeros
        ToGeodetic(x, y, z, out latitude, out longitude);
        return true;
    }

    private static long Signed(ReadOnlySpan<byte> message, int firstBit)
    {
        long value = 0;
        for (int bit = firstBit; bit < firstBit + CoordinateBits; bit++)
            value = (value << 1) | (long)((message[bit >> 3] >> (7 - (bit & 7))) & 1);
        if ((value & (1L << (CoordinateBits - 1))) != 0) value -= 1L << CoordinateBits;   // two's complement of 38 bits
        return value;
    }

    /// <summary>WGS84 ECEF to latitude and longitude in degrees.</summary>
    public static void ToGeodetic(double x, double y, double z, out double latitude, out double longitude)
    {
        const double a = 6378137.0, f = 1 / 298.257223563, e2 = f * (2 - f);
        double p = Math.Sqrt(x * x + y * y);
        double lat = Math.Atan2(z, p * (1 - e2));
        for (int i = 0; i < 6; i++)
        {
            double sin = Math.Sin(lat);
            lat = Math.Atan2(z + e2 * a / Math.Sqrt(1 - e2 * sin * sin) * sin, p);
        }
        latitude = lat * 180.0 / Math.PI;
        longitude = Math.Atan2(y, x) * 180.0 / Math.PI;
    }
}
