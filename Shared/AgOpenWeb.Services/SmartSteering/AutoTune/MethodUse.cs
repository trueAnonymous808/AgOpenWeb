// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>
    /// How much of a say MPC had while the line was held lately. Compared pass by pass, a setting without a say is noise
    /// against noise: MPC's look ahead in the hybrid while the LQR holds a straight line, a sharper style below the LQR's
    /// lightest weight. Up to 32 passes went by for each of them while a setting that does matter waited, and now and then
    /// chance moved it.
    /// </summary>
    public sealed class MethodUse
    {
        public const double Least = 0.2;      // a say on at least this share of the driving
        public const int MinFixes = 600;      // a minute of holding the line before anything is told
        private const int Memory = 6000;      // about the last ten minutes of holding the line

        private int fixes;

        /// <summary>Its mean say lately (0 to 1).</summary>
        public double Share { get; private set; }

        public void Reset() { Share = 0; fixes = 0; }

        /// <summary>One fix holding the line: how much of a say it had (0 to 1).</summary>
        public void Add(double say)
        {
            if (fixes < Memory) fixes++;
            Share += ((double.IsNaN(say) ? 0 : Math.Clamp(say, 0, 1)) - Share) / fixes;
        }

        public bool Matters => fixes >= MinFixes && Share >= Least;

        /// <summary>Whether another style moves the weight the LQR steers with at all (it has a lightest one).</summary>
        public static bool StyleMovesLqr(int calmNow, int calmNew, bool firm, double deadTimeS)
        {
            double a = LqrSteering.StyleWeight(calmNow, firm, deadTimeS), b = LqrSteering.StyleWeight(calmNew, firm, deadTimeS);
            return Math.Abs(a - b) > 0.03 * Math.Max(a, b);
        }
    }
}
