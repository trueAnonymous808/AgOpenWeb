// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// How much of the state estimator's position and heading the guidance takes (0 = raw fix, 1 = estimator). The
    /// weight moves at a limited rate, drops to 0 when the estimator is far from the raw fix, and only comes back
    /// after a calm spell - so the switch between the two is never a step.
    /// </summary>
    public sealed class EstimatorBlend
    {
        public const double RatePerS = 0.5, DropM = 0.15, DropDeg = 2, BackM = 0.05, BackDeg = 1, BackAfterS = 5;

        private double lastT = double.NaN, calmSince = double.NaN;
        private bool wantFull;

        public double Weight { get; private set; }

        public void Reset()
        {
            Weight = 0;
            lastT = double.NaN;
            calmSince = double.NaN;
            wantFull = false;
        }

        /// <param name="t">time (s)</param>
        /// <param name="distM">distance of the estimate from the raw position (m)</param>
        /// <param name="headingDiffDeg">heading difference estimate - raw (deg, either sign)</param>
        /// <param name="ready">the estimator is switched on and has learnt enough</param>
        public double Update(double t, double distM, double headingDiffDeg, bool ready) => Update(t, distM, headingDiffDeg, ready, ready);

        /// <param name="stillValid">
        /// the estimate is still usable (started, finite) although it is not Ready: the weight then ramps down at the
        /// usual rate instead of snapping to 0
        /// </param>
        public double Update(double t, double distM, double headingDiffDeg, bool ready, bool stillValid)
        {
            double dt = double.IsNaN(lastT) ? 0 : Math.Max(0, Math.Min(t - lastT, 1));
            lastT = t;
            double dh = Math.Abs(headingDiffDeg);
            if (!(ready || stillValid) || double.IsNaN(distM) || double.IsNaN(dh))
            {
                Reset();
                lastT = t;
                return 0;
            }

            if (!ready)
            {
                wantFull = false;
                calmSince = double.NaN;
            }
            else if (distM > DropM || dh > DropDeg)
            {
                wantFull = false;
                calmSince = double.NaN;
            }
            else if (distM <= BackM && dh <= BackDeg)
            {
                if (double.IsNaN(calmSince)) calmSince = t;
                if (t - calmSince >= BackAfterS) wantFull = true;
            }
            else calmSince = double.NaN;   // neither far nor calm: the wait starts again

            double target = wantFull ? 1 : 0;
            double step = RatePerS * dt;
            if (Weight < target) Weight = Math.Min(target, Weight + step);
            else if (Weight > target) Weight = Math.Max(target, Weight - step);
            return Weight;
        }
    }
}
