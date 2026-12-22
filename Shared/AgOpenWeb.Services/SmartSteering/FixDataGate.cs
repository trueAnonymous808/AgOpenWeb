// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The one "good data" rule: an RTK fix, settled for a while after the last fix-quality change, and
    /// with the fix smoother's offset small. Gates heading fusion, reverse decisions and all learning.
    /// </summary>
    public static class FixDataGate
    {
        public const double SettleS = 3, MaxOffsetM = 0.03;

        /// <param name="lastQualityChangeT">time of the last fix-quality change, NaN when none yet</param>
        public static bool Good(bool rtkFix, double t, double lastQualityChangeT, double offsetM, bool simulator)
        {
            if (simulator) return true;
            if (!rtkFix) return false;
            if (!double.IsNaN(lastQualityChangeT) && t - lastQualityChangeT < SettleS) return false;
            return offsetM <= MaxOffsetM;
        }

        /// <summary>
        /// The line tuners' sample gate: good RTK data, and the raw (smoothed) position steering - the Kalman
        /// position's blend is not what the tractor itself did.
        /// </summary>
        public static bool TunersMayLearn(bool rtkFix, bool good, bool kalmanInUse) => rtkFix && good && !kalmanInUse;

        /// <summary>
        /// The fix smoother runs once an RTK fix was seen this session: its offset shrinks only on RTK, so for a
        /// receiver that never gets one it would be held for ever. Before that the raw position goes through.
        /// </summary>
        public static bool SmootherRuns(bool smoothOn, bool rtkSeenThisSession) => smoothOn && rtkSeenThisSession;
    }

    /// <summary>
    /// The heading hold's time limit: while the data is not good the IMU carries the heading and the IMU-GPS offset
    /// is not updated; held longer than a minute without a break, the offset fusion comes back at a quarter of its
    /// weight (an IMU drifts), until the data is good again.
    /// </summary>
    public sealed class HeadingHold
    {
        public const double LimitS = 60, LateScale = 0.25;

        private double heldSinceS = double.NaN;

        public void Reset() => heldSinceS = double.NaN;

        /// <summary>The share of the normal fusion weight for this fix: 1 good data, 0 held, LateScale held too long.</summary>
        public double FusionScale(double t, bool held)
        {
            if (!held)
            {
                heldSinceS = double.NaN;
                return 1;
            }
            if (double.IsNaN(heldSinceS)) heldSinceS = t;
            return t - heldSinceS > LimitS ? LateScale : 0;
        }
    }
}
