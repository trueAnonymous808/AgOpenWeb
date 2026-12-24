// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The roll compensation measured on the tractor itself. When the tractor rocks, the high antenna swings to the
    /// side; the compensation takes that away with the antenna height times the roll. Two things decide how well:
    /// whether the roll reading is on time with the position (the IMU, its filter and the module's message cycle all
    /// add delay), and whether the height it uses is the one that really cancels the swing (an IMU on a sprung cab,
    /// a height measured to the wrong point). Both are found from rocking driving: the antenna's quick side swing (the
    /// position without compensation, less its slow course) against the roll's quick changes, at every time shift.
    /// Whatever the IMU: a good one on time with the right height just gets "nothing to change".
    /// </summary>
    public sealed class RollTune
    {
        public const double SmoothS = 2.0;        // what is slower than this is the course, not the swing
        public const double StepS = 0.1;
        public const int Capacity = 6000;         // ten minutes of straight driving
        public const int MinRocking = 600;        // a minute of rocking (quick roll over 0.3 degrees)
        public const double MinFit = 0.25;        // how much of the swing the roll must explain

        private readonly List<double[]> s = new List<double[]>();   // t, side swing (m), -sin(quick roll)
        private double sE, sN, sRoll, lastT = -1e9;
        private bool started;

        public double ShiftS { get; private set; } = double.NaN;   // + : the roll arrives late, take it from later
        public double HeightM { get; private set; } = double.NaN;  // the height that really cancels the swing
        public double Fit { get; private set; } = double.NaN;      // the share of the swing it explains (0..1)
        public int Rocking { get; private set; }


        public bool Ready => Rocking >= MinRocking && !double.IsNaN(Fit) && Fit >= MinFit && HeightM > 0.3;

        public void Reset()
        {
            s.Clear();
            started = false;
            ShiftS = HeightM = Fit = double.NaN;
            Rocking = 0;
        }

        /// <param name="east">The antenna's place before the roll compensation (after its side offset).</param>
        public void AddSample(double t, double east, double north, double headingRad, double rollDeg, double speedKmh, bool straight)
        {
            if (double.IsNaN(rollDeg) || Math.Abs(rollDeg) > 30 || double.IsNaN(east))
            {
                started = false;
                return;
            }
            double dt = t - lastT;
            if (!started || dt > 1 || dt <= 0)
            {
                sE = east;
                sN = north;
                sRoll = rollDeg;
                lastT = t;
                started = true;
                return;
            }
            if (dt < StepS * 0.9) return;
            lastT = t;
            double a = Math.Min(1, dt / SmoothS);
            sE += (east - sE) * a;
            sN += (north - sN) * a;
            sRoll += (rollDeg - sRoll) * a;

            // to the right of the heading
            double rx = Math.Cos(-headingRad), ry = Math.Sin(-headingRad);
            double swing = (east - sE) * rx + (north - sN) * ry;

            if (speedKmh < 2 || !straight) return;
            double quickRoll = rollDeg - sRoll;
            s.Add(new[] { t, swing, -Math.Sin(quickRoll * Math.PI / 180), quickRoll });
            if (s.Count > Capacity) s.RemoveAt(0);
        }

        // the roll term at a time, between the samples around it (none across a gap)
        private bool At(double t, out double c)
        {
            c = 0;
            int lo = 0, hi = s.Count - 1;
            if (hi < 1 || t < s[0][0] || t > s[hi][0]) return false;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (s[mid][0] <= t) lo = mid;
                else hi = mid;
            }
            double t0 = s[lo][0], t1 = s[hi][0];
            if (t1 - t0 > 2.5 * StepS) return false;
            double f = t1 > t0 ? (t - t0) / (t1 - t0) : 0;
            c = s[lo][2] + (s[hi][2] - s[lo][2]) * f;
            return true;
        }

        // the same as At, for times that only grow: the place found last time is where the search goes on from
        // (the analysis walks the samples in order - one pass instead of a search for each of them)
        private bool AtFrom(ref int lo, double t, out double c)
        {
            c = 0;
            int last = s.Count - 1;
            if (last < 1 || t < s[0][0] || t > s[last][0]) return false;
            if (lo < 0) lo = 0;
            while (lo < last - 1 && s[lo + 1][0] <= t) lo++;
            int hi = lo + 1;
            double t0 = s[lo][0], t1 = s[hi][0];
            if (t1 - t0 > 2.5 * StepS) return false;
            double f = t1 > t0 ? (t - t0) / (t1 - t0) : 0;
            c = s[lo][2] + (s[hi][2] - s[lo][2]) * f;
            return true;
        }

        public void Analyze()
        {
            Rocking = s.Count(x => Math.Abs(x[3]) > 0.3);
            if (Rocking < MinRocking) return;

            double bestFit = -1, bestShift = 0, bestH = double.NaN;
            for (int k = -15; k <= 15; k++)
            {
                double shift = k * 0.02;
                double n = 0, sr = 0, sc = 0, src = 0, scc = 0, srr = 0;
                int from = 0;
                foreach (double[] x in s)
                {
                    if (!AtFrom(ref from, x[0] + shift, out double c)) continue;
                    double r = x[1];
                    n++;
                    sr += r;
                    sc += c;
                    src += r * c;
                    scc += c * c;
                    srr += r * r;
                }
                if (n < 300) continue;
                double mr = sr / n, mc = sc / n;
                double cov = src / n - mr * mc, vc = scc / n - mc * mc, vr = srr / n - mr * mr;
                if (vc <= 1e-12 || vr <= 1e-12) continue;
                double fit = cov * cov / (vc * vr);
                if (fit > bestFit)
                {
                    bestFit = fit;
                    bestShift = shift;
                    bestH = -cov / vc;   // the height that makes swing + height * term the smallest
                }
            }
            if (bestFit < 0) return;
            Fit = bestFit;
            ShiftS = bestShift;
            HeightM = bestH;
        }

        /// <summary>
        /// The timing and the height factor to use, for the ones in use now and the height set in the vehicle.
        /// Nothing worth changing (or not sure yet): Good / Collecting.
        /// </summary>
        public TuneVerdict Recommend(double shiftNow, double gainNow, double heightSet, out double shift, out double gain)
        {
            shift = shiftNow;
            gain = gainNow;
            if (!Ready || heightSet <= 0.1) return TuneVerdict.Collecting;
            // Far from the height set it is not the antenna's swing that was measured but the tractor itself pushed aside as
            // it rocks (up to 13 m came out for a 3 m antenna on the Dec 2026 recordings): neither figure is worth anything.
            if (HeightM < heightSet * 0.5 || HeightM > heightSet * 1.5) return TuneVerdict.Collecting;
            shift = Math.Round(Math.Max(-0.3, Math.Min(0.3, ShiftS)), 2);
            gain = Math.Round(Math.Max(0.5, Math.Min(1.5, HeightM / heightSet)), 2);
            if (Math.Abs(shift - shiftNow) < 0.03 && Math.Abs(gain - gainNow) < 0.05) return TuneVerdict.Good;
            return TuneVerdict.Recommend;
        }
    }
}
