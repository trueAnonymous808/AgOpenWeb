// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>
    /// Whether the tractor has just driven straight: its heading changed less than MaxTurnDeg over the last LengthM.
    /// Smart WAS takes the median wanted angle for the sensor's zero error - on a curve (an AB curve, a pivot circle)
    /// that median is the curve's own angle, not an error.
    /// </summary>
    public sealed class StraightPath
    {
        public const double LengthM = 20;
        public const double MaxTurnDeg = 0.6;      // a 3 m wheelbase over 20 m: under 0.1° of steering for the curve
        private const double StepM = 0.5;

        private readonly List<double[]> points = new List<double[]>();   // run (m), heading (rad, unwrapped)
        private double lastE = double.NaN, lastN, run, lastHeading;

        public bool Straight { get; private set; }

        public void Reset()
        {
            points.Clear();
            lastE = double.NaN;
            run = 0;
            Straight = false;
        }

        /// <summary>One fix; heading in radians. usable false (reversing, in a U-turn, autosteer off...) starts again.</summary>
        public void Add(double east, double north, double headingRad, bool usable)
        {
            if (!usable || double.IsNaN(east) || double.IsNaN(headingRad)) { Reset(); return; }
            if (double.IsNaN(lastE))
            {
                lastE = east;
                lastN = north;
                lastHeading = headingRad;
                points.Add(new[] { run, headingRad });
                return;
            }
            double step = Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
            if (step < StepM) return;
            run += step;
            lastE = east;
            lastN = north;
            // unwrapped: across north the heading goes on, it does not jump by a full turn
            lastHeading += Math.IEEERemainder(headingRad - lastHeading, 2 * Math.PI);
            points.Add(new[] { run, lastHeading });
            while (points.Count > 2 && run - points[1][0] >= LengthM) points.RemoveAt(0);

            Straight = false;
            if (run - points[0][0] < LengthM) return;
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (double[] p in points)
            {
                lo = Math.Min(lo, p[1]);
                hi = Math.Max(hi, p[1]);
            }
            Straight = (hi - lo) * 180 / Math.PI < MaxTurnDeg;
        }
    }
    /// <summary>
    /// A WAS zero (wasOffset, counts) as the steer module applies it, in every firmware: the reading is
    /// (raw + wasOffset) / (counts per degree x scale), then times Ackermann/100 on the left (negative) side. scale is
    /// 10 on the CANBUS firmware for Fendt (its curve uses the whole 16 bits; the module says so in PGN 250 byte 6),
    /// 1 everywhere else. So a zero step moves the reading by steps/cpd only on the right side and with scale 1.
    /// On the Fendt the firmware then maps the angle (outputWASFendt: x1.1 near 0, x1.22 further out); that map is
    /// followed here too (scale 10 only: every other board's map is 1:1).
    /// </summary>
    public static class WasZeroMath
    {
        private static double AckFactor(int ackPercent) => ackPercent > 0 ? ackPercent / 100.0 : 1;

        /// <summary>The reading before the firmware's Ackermann.</summary>
        public static double Unack(double readingDeg, int ackPercent) => readingDeg < 0 ? readingDeg / AckFactor(ackPercent) : readingDeg;

        private static double Ack(double deg, int ackPercent) => deg < 0 ? deg * AckFactor(ackPercent) : deg;

        // the CANBUS firmware's inputWAS -> outputWASFendt (multiMap: linear between the points, held at the ends)
        private static readonly double[] MapIn = { -50, -45, -40, -35, -30, -25, -20, -15, -10, -5, 0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50 };
        private static readonly double[] MapFendt = { -60, -54, -48, -42.3, -36.1, -30.1, -23.4, -17.1, -11, -5.5, 0, 5.5, 11, 17.1, 23.4, 30.1, 36.1, 42.3, 48, 54, 60 };

        private static double Interpolate(double x, double[] from, double[] to)
        {
            if (x <= from[0]) return to[0];
            int last = from.Length - 1;
            if (x >= from[last]) return to[last];
            int i = 1;
            while (x > from[i]) i++;
            return to[i - 1] + (x - from[i - 1]) * (to[i] - to[i - 1]) / (from[i] - from[i - 1]);
        }

        private static bool IsFendt(int scale) => scale == 10;

        /// <summary>The firmware's WAS map after Ackermann (Fendt only).</summary>
        public static double Map(double deg, int scale) => IsFendt(scale) ? Interpolate(deg, MapIn, MapFendt) : deg;

        /// <summary>The reading before the firmware's WAS map.</summary>
        public static double Unmap(double readingDeg, int scale) => IsFendt(scale) ? Interpolate(readingDeg, MapFendt, MapIn) : readingDeg;

        /// <summary>WAS offset counts per degree of reading (before Ackermann).</summary>
        public static int CountsPerDegree(int cpd, int scale) => cpd * Math.Max(1, scale);

        /// <summary>The reading after the zero moved from oldCounts to newCounts, the wheels where they were.</summary>
        public static double ReadingAfter(double readingDeg, int oldCounts, int newCounts, int cpd, int ackPercent, int scale)
        {
            if (cpd <= 0 || double.IsNaN(readingDeg)) return readingDeg;
            double x = Unack(Unmap(readingDeg, scale), ackPercent) + (newCounts - oldCounts) / (double)CountsPerDegree(cpd, scale);
            return Map(Ack(x, ackPercent), scale);
        }

        /// <summary>The reading after the counts per degree and the Ackermann changed, the wheels where they were.</summary>
        public static double ReadingAfterScale(double readingDeg, double oldCpd, double newCpd, int oldAckPercent, int newAckPercent, int scale)
        {
            if (!(oldCpd > 0) || !(newCpd > 0) || double.IsNaN(readingDeg)) return readingDeg;
            return Map(Ack(Unack(Unmap(readingDeg, scale), oldAckPercent) * oldCpd / newCpd, newAckPercent), scale);
        }

        /// <summary>The zero step (counts) that moves the reading from fromDeg to toDeg.</summary>
        public static int CountsToMove(double fromDeg, double toDeg, int cpd, int ackPercent, int scale)
        {
            if (double.IsNaN(fromDeg) || double.IsNaN(toDeg)) return 0;
            double to = Unack(Unmap(toDeg, scale), ackPercent), from = Unack(Unmap(fromDeg, scale), ackPercent);
            return (int)Math.Round((to - from) * CountsPerDegree(cpd, scale));
        }

        /// <summary>The module's reading of the sensor in the middle of its 0 to 5 V (the firmwares' own figure).</summary>
        public const int MiddleCounts = 6805;

        /// <summary>
        /// The furthest an analog sensor can read on this side (degrees, absolute): its signal ends at 0 and at 5 V, and a
        /// zero set far off the middle leaves little of it on one side. The sensor may end sooner, never later. NaN: another
        /// kind of sensor (a CAN tractor's), or no scale.
        /// </summary>
        public static double EndDeg(bool right, int offsetCounts, double cpd, int ackPercent, int scale)
        {
            if (!(cpd > 0) || scale > 1) return double.NaN;
            double deg = Math.Max(0, MiddleCounts + (right ? offsetCounts : -offsetCounts)) / cpd;
            return right ? deg : deg * AckFactor(ackPercent);
        }

        /// <summary>The offset that makes the reading 0 with the wheels where they are; false: beyond what the module takes.</summary>
        public static bool TryZero(AutoSteerConfig a, double readingDeg, int scale, out int newOffset)
        {
            newOffset = a.WasOffset + CountsToMove(readingDeg, 0, (int)Math.Round(a.CountsPerDegree), a.Ackermann, scale);
            return Math.Abs(newOffset) <= WasCalibration.MaxOffset;
        }
    }
}
