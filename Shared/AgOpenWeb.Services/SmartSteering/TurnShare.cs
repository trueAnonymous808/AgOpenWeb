// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// How much of the wheel angle becomes turning. On soft ground, with an implement pulling, the front tyres slip: the
    /// field recordings of Dec 2026 show 4-8 degrees at the wheels turning the tractor as 2-4 degrees should, more so at
    /// working speed. A steering that does not know it asks for too little: it runs wide coming onto the line and lets
    /// long waves live on it. Learnt while driving, by side, speed and angle, from the turning the IMU shows.
    /// Up to full lock: a sensor mounted off centre reads 45 degrees one way where the wheels stand at 30, and after a
    /// headland turn by hand autosteer often starts from there.
    /// </summary>
    public sealed class TurnShare
    {
        public static readonly double[] KnotsDeg = { 4, 8, 13, 22, 32, 45 };
        public const double SlowKmh = 5, FastKmh = 9;
        public const double TauS = 20;              // seconds of turning a cell averages over
        public const double Strength = 0.75;        // made up for so far only: too much would swing, a little less never does
        // (a sensor that reads too little one way: the wheels turn the tractor half as much again as they read. Cut off at 1.2
        // the rest was not known, and coming onto the line from that side it swung on)
        public const double MinShare = 0.5, MaxShare = 1.6, MaxSeen = 2;
        public const double MinDeg = 2.5, MaxDeg = 60, SteadyDeg = 4;
        private const double WindowS = 0.8, LagS = 0.2;   // the tractor turns this much after the wheels
        private const int Knots = 6, Cells = Knots * 4;   // by side, speed (slow, fast) and angle
        private const int OldKnots = 4;                   // saved before the big angles were learnt

        private readonly double[] share = new double[Cells], seconds = new double[Cells];
        private readonly List<double[]> history = new List<double[]>();   // time, wheels, heading (deg, unwrapped), speed (m/s)

        public TurnShare() { Clear(); }

        /// <summary>Nothing known: the sensor stands elsewhere than it did.</summary>
        public void Forget() => Clear();

        /// <summary>
        /// The sensor's scale changed (counts per degree, Ackermann): from now it reads left and right times these at the
        /// same wheels. What was learnt is turned over to the new reading, or it would be made up for twice.
        /// </summary>
        public void ScaleChanged(double left, double right)
        {
            history.Clear();
            if (!(left > 0) || !(right > 0)) return;
            for (int i = 0; i < Cells; i++)
                share[i] = Math.Max(MinShare, Math.Min(MaxShare, share[i] / (i < Knots * 2 ? right : left)));
        }

        /// <summary>
        /// The sensor's linearity changed (the middle and the big angles' factors): the angles this learnt with count for
        /// more or less now, cell by cell.
        /// </summary>
        public void LinearityChanged(double oldMiddle, double oldBig, double newMiddle, double newBig)
        {
            history.Clear();
            for (int i = 0; i < Cells; i++)
            {
                double now = WasLinearity.Factor(KnotsDeg[i % Knots], newMiddle, newBig);
                if (!(now > 0)) continue;
                share[i] = Math.Max(MinShare, Math.Min(MaxShare, share[i] * WasLinearity.Factor(KnotsDeg[i % Knots], oldMiddle, oldBig) / now));
            }
        }

        private void Clear()
        {
            for (int i = 0; i < Cells; i++) { share[i] = 1; seconds[i] = 0; }
            history.Clear();
        }

        // the two speeds and two angles round a point, with their weights
        private static void Around(double deg, double kmh, int[] cell, double[] weight)
        {
            double a = Math.Abs(deg);
            int k = 0;
            while (k < KnotsDeg.Length - 2 && a > KnotsDeg[k + 1]) k++;
            double wk = Math.Max(0, Math.Min(1, (a - KnotsDeg[k]) / (KnotsDeg[k + 1] - KnotsDeg[k])));
            double wv = Math.Max(0, Math.Min(1, (kmh - SlowKmh) / (FastKmh - SlowKmh)));
            int side = deg < 0 ? Knots * 2 : 0;
            cell[0] = side + k; weight[0] = (1 - wv) * (1 - wk);
            cell[1] = side + k + 1; weight[1] = (1 - wv) * wk;
            cell[2] = side + Knots + k; weight[2] = wv * (1 - wk);
            cell[3] = side + Knots + k + 1; weight[3] = wv * wk;
        }

        /// <summary>
        /// One fix: the wheel angle (degrees, + right, straight ahead 0), the heading (degrees) and the speed.
        /// usable: forwards, good data; anything else breaks the run.
        /// </summary>
        public void Learn(double t, double wheelsDeg, double headingDeg, double speedMs, double wheelbaseM, bool usable)
        {
            if (!usable || double.IsNaN(wheelsDeg) || double.IsNaN(headingDeg) || speedMs < 0.8) { history.Clear(); return; }
            double dt = 0;
            if (history.Count > 0)
            {
                double[] last = history[history.Count - 1];
                dt = t - last[0];
                if (dt <= 0 || dt > 0.4) { history.Clear(); dt = 0; }
                else headingDeg = last[2] + Math.IEEERemainder(headingDeg - last[2], 360);
            }
            history.Add(new[] { t, wheelsDeg, headingDeg, speedMs });
            while (history.Count > 0 && t - history[0][0] > WindowS + LagS + 0.05) history.RemoveAt(0);
            if (dt == 0 || t - history[0][0] < WindowS + LagS - 0.15) return;

            // the wheels a moment earlier than the turning they made
            double sum = 0, speed = 0, lo = double.MaxValue, hi = double.MinValue;
            int n = 0;
            double[] from = null;
            bool turned = false;
            foreach (double[] h in history)
            {
                turned |= h[2] != headingDeg;
                if (from == null && t - h[0] <= WindowS + 0.01) from = h;
                if (t - h[0] < LagS - 0.01) continue;
                sum += h[1]; speed += h[3]; n++;
                lo = Math.Min(lo, h[1]); hi = Math.Max(hi, h[1]);
            }
            if (n < 4 || from == null || t - from[0] < WindowS * 0.6) return;
            if (!turned) return;   // the very same heading for a second in a bend: the IMU has stopped, not the turning
            double wheels = sum / n;
            speed /= n;
            if (Math.Abs(wheels) < MinDeg || hi - lo > SteadyDeg || Math.Abs(wheels) > MaxDeg) return;
            double perS = (headingDeg - from[2]) * Math.PI / 180 / (t - from[0]);
            double real = Math.Atan(perS * wheelbaseM / speed) * 180 / Math.PI;
            double ratio = Math.Max(0, Math.Min(MaxSeen, real / wheels));

            var cell = new int[4];
            var weight = new double[4];
            Around(wheels, speed * 3.6, cell, weight);
            double now = 0;
            for (int i = 0; i < 4; i++) now += weight[i] * share[cell[i]];
            for (int i = 0; i < 4; i++)
            {
                // the first seconds count fully (a plain average), then it follows slowly
                double tau = Math.Min(TauS, seconds[cell[i]] + 1);
                share[cell[i]] = Math.Max(MinShare, Math.Min(MaxShare, share[cell[i]] + weight[i] * (ratio - now) * Math.Min(1, dt / tau)));
                seconds[cell[i]] = Math.Min(TauS, seconds[cell[i]] + weight[i] * dt);
            }
        }

        /// <summary>The share as measured (1: all of the angle turns the tractor), as far as it is known.</summary>
        public double Measured(double deg, double kmh)
        {
            var cell = new int[4];
            var weight = new double[4];
            Around(deg, kmh, cell, weight);
            double s = 0;
            for (int i = 0; i < 4; i++) s += weight[i] * (1 + Known(cell[i]));
            return s;
        }

        // how far a cell's share is from 1, as far as it is known. What is missing comes from the other speed at the same
        // angle (the sensor's own error is the same there; tight turns are only ever driven slowly), then, at the big
        // angles, from the next smaller one
        private double Known(int c)
        {
            int k = c % Knots, other = c % (Knots * 2) >= Knots ? c - Knots : c + Knots;
            double own = seconds[c] / TauS, others = seconds[other] / TauS;
            double known = (share[c] - 1) * own + (share[other] - 1) * (1 - own) * others;
            double missing = (1 - own) * (1 - others);
            return k >= OldKnots && missing > 0 ? known + missing * Known(c - 1) : known;
        }

        /// <summary>The turning (as a wheel angle without slip, degrees) the wheels make at an angle: what the steering reckons with.</summary>
        public double Turning(double wheelsDeg, double kmh) => wheelsDeg * (1 + (Measured(wheelsDeg, kmh) - 1) * Strength);

        /// <summary>
        /// How much of Turning can be counted on where running short of it would take the tractor over the line: less while the
        /// angle was not driven for long enough to know. Coming onto the line right after the start, one that turned only
        /// 0.7 of its wheel angle to that side ran 2 m over it.
        /// </summary>
        public double Sure(double deg, double kmh)
        {
            var cell = new int[4];
            var weight = new double[4];
            Around(deg, kmh, cell, weight);
            double known = 0;
            for (int i = 0; i < 4; i++)
            {
                int c = cell[i], other = c % (Knots * 2) >= Knots ? c - Knots : c + Knots;
                known += weight[i] * Math.Min(1, (seconds[c] + seconds[other]) / TauS);
            }
            return 1 - Care * (1 - known);
        }
        private const double Care = 0.5;   // (0.25 and 0.4 ran half as far over again; it costs a second at most)

        /// <summary>
        /// How fast the turning changes for a wheel speed of 1, at middling angles: planned with the wheels' own speed, the
        /// way back seemed shorter than it is, and on soft ground the tractor ran 20 cm over the line coming onto it.
        /// </summary>
        public double RateShare(double kmh) => (Turning(RateAtDeg, kmh) - Turning(-RateAtDeg, kmh)) / (2 * RateAtDeg);
        private const double RateAtDeg = 8;

        /// <summary>The wheel angle for a wanted turning: the other way round.</summary>
        public double WheelsFor(double turningDeg, double kmh)
        {
            if (turningDeg == 0 || double.IsNaN(turningDeg)) return turningDeg;
            double want = Math.Abs(turningDeg), sign = Math.Sign(turningDeg), lo = want / MaxShare, hi = want / MinShare;
            for (int i = 0; i < 25; i++)
            {
                double mid = (lo + hi) / 2;
                if (Math.Abs(Turning(sign * mid, kmh)) < want) lo = mid; else hi = mid;
            }
            return sign * (lo + hi) / 2;
        }

        /// <summary>
        /// Pure Pursuit's angle (U-turn, contour) with what the tyres lose made up for, side by side. sideHillDeg: the part of
        /// it that holds against a slope, which is not turning. compensation: the U-turn compensation that is in it already;
        /// tuned above 1 for this same loss it is not made up for twice, the bigger of the two counts.
        /// </summary>
        public double ForPurePursuit(double deg, double sideHillDeg, double compensation, double kmh)
        {
            double turning = deg - sideHillDeg;
            double comp = compensation > 0 ? compensation : 1;
            double madeUp = WheelsFor(turning / comp, kmh);
            if (comp <= 1) return madeUp * comp + sideHillDeg;
            return (Math.Abs(madeUp) > Math.Abs(turning) ? madeUp : turning) + sideHillDeg;
        }

        /// <summary>For the vehicle's settings: share and seconds of every cell.</summary>
        public string Save()
        {
            var p = new string[Cells];
            for (int i = 0; i < Cells; i++)
                p[i] = share[i].ToString("0.00", CultureInfo.InvariantCulture) + ":" + seconds[i].ToString("0", CultureInfo.InvariantCulture);
            return string.Join(" ", p);
        }

        /// <summary>From the vehicle's settings; anything else than what Save wrote: nothing known.</summary>
        public void Load(string text)
        {
            Clear();
            string[] p = (text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int knots = p.Length / 4;
            if (p.Length != Cells && p.Length != OldKnots * 4) return;
            for (int i = 0; i < p.Length; i++)
            {
                string[] q = p[i].Split(':');
                if (q.Length != 2 || !double.TryParse(q[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
                    || !double.TryParse(q[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec)
                    || !(s >= MinShare && s <= MaxShare) || !(sec >= 0 && sec <= TauS))
                {
                    Clear();
                    return;
                }
                int c = i / knots * Knots + i % knots;
                share[c] = s;
                seconds[c] = sec;
            }
        }
    }
}
