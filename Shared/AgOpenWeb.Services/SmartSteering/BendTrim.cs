// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The model based steerings reckon with a little less loss than the tyres really have (TurnShare.Strength: made up for
    /// whole, an outdated share swings). On a straight that costs nothing; in a bend the tractor ran steadily beside the
    /// line to the outside, 5-10 cm at 10 km/h on soft ground. Here the turning really made is held against the turning
    /// reckoned with, while it is in the bend, side by side. What is missing goes on top of the bend's own angle only: how
    /// firmly the steering answers to a distance off the line stays as it is, so it cannot swing by it.
    /// </summary>
    public sealed class BendTrim
    {
        public const double TauS = 3;             // seconds of bend it averages over
        public const double MinTurnDeg = 3, SteadyDeg = 4, MaxPart = 0.4;
        private const double WindowS = 0.8, LagS = 0.2;   // as TurnShare measures it

        private readonly List<double[]> history = new List<double[]>();   // time, turning reckoned with (deg), heading (deg, unwrapped), speed
        private readonly double[] part = new double[2];                    // right, left: (reckoned - real) / reckoned

        public void Reset() { history.Clear(); part[0] = part[1] = 0; }

        /// <summary>One fix. turningDeg: the turning the model takes the wheels for now (degrees, + right, straight ahead 0).</summary>
        public void Learn(double t, double turningDeg, double headingDeg, double speedMs, double wheelbaseM, bool usable)
        {
            if (!usable || double.IsNaN(turningDeg) || double.IsNaN(headingDeg) || speedMs < 0.8) { history.Clear(); return; }
            double dt = 0;
            if (history.Count > 0)
            {
                double[] last = history[history.Count - 1];
                dt = t - last[0];
                if (dt <= 0 || dt > 0.4) { history.Clear(); dt = 0; }
                else headingDeg = last[2] + Math.IEEERemainder(headingDeg - last[2], 360);
            }
            history.Add(new[] { t, turningDeg, headingDeg, speedMs });
            while (t - history[0][0] > WindowS + LagS + 0.05) history.RemoveAt(0);
            if (dt == 0 || t - history[0][0] < WindowS + LagS - 0.15) return;

            double sum = 0, speed = 0, lo = double.MaxValue, hi = double.MinValue;
            int n = 0;
            double[]? from = null;
            bool turned = false;
            foreach (double[] h in history)
            {
                turned |= h[2] != headingDeg;
                if (from == null && t - h[0] <= WindowS + 0.01) from = h;
                if (t - h[0] < LagS - 0.01) continue;
                sum += h[1]; speed += h[3]; n++;
                lo = Math.Min(lo, h[1]); hi = Math.Max(hi, h[1]);
            }
            if (n < 4 || from == null || !turned || t - from[0] < WindowS * 0.6) return;
            double reckoned = sum / n;
            speed /= n;
            if (Math.Abs(reckoned) < MinTurnDeg || hi - lo > SteadyDeg) return;
            double perS = (headingDeg - from[2]) * Math.PI / 180 / (t - from[0]);
            double real = Math.Atan(perS * wheelbaseM / speed) * 180 / Math.PI;
            int side = reckoned > 0 ? 0 : 1;
            double seen = Math.Max(-MaxPart, Math.Min(MaxPart, 1 - real / reckoned));
            part[side] += (seen - part[side]) * Math.Min(1, dt / TauS);
        }

        /// <summary>
        /// How much more turning (degrees) than the bend wants the model has to be asked for, so that the tractor makes it. mostDeg:
        /// the most turning there is to ask for. A kink in a contour wants 65 degrees: 30 more on top of that left the
        /// steering no angle at all, the model failed and Pure Pursuit steered on.
        /// </summary>
        public double ExtraDeg(double wantDeg, double mostDeg = 90)
        {
            double p = part[wantDeg > 0 ? 0 : 1];
            return Math.Max(-mostDeg, Math.Min(mostDeg, wantDeg / (1 - p))) * p;
        }
    }
}
