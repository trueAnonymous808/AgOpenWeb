// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models.Configuration;

/// <summary>The steering motor's gain (Kp) for a speed: the plain one up to 8 km/h, the fast one from 12 km/h, a straight line between.</summary>
public static class SpeedGain
{
    public const double SlowKmh = 8, FastKmh = 12;

    /// <param name="fast">The fast gain; 0: one gain for all speeds.</param>
    public static int Kp(int slow, int fast, double speedKmh)
    {
        if (fast <= 0) return slow;
        double v = Math.Abs(speedKmh);
        if (!(v > SlowKmh)) return slow;
        if (v >= FastKmh) return fast;
        return (int)Math.Round(slow + (fast - slow) * (v - SlowKmh) / (FastKmh - SlowKmh));
    }

    /// <summary>Whether another gain is worth sending. The module writes the steer settings (PGN 252) to its EEPROM every time:
    /// only a real step from the last one, or an end of the range, so a speed that wanders about does not wear it out.</summary>
    public static bool WorthSending(int kp, int lastSent, int slow, int fast)
    {
        if (kp == lastSent) return false;
        if (kp == slow || kp == fast) return true;
        return Math.Abs(kp - lastSent) >= Math.Max(2, Math.Abs(fast - slow) / 4);
    }
}
