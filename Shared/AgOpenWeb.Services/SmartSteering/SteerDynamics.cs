// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// How the steering itself answers, measured while autosteer works: the dead time from the angle asked to the
    /// wheels following it, how fast the wheels can turn, and the play (backlash) when the direction changes. Large
    /// play or a slow answer is a matter for the workshop, not for tuning: the window says so.
    /// </summary>
    public sealed class SteerDynamics
    {
        public const double StepS = 0.1;             // samples at 10 Hz
        public const int Capacity = 1800;            // three minutes
        public const int MinMoving = 300;            // samples with the asked angle moving, before anything is told
        public const double BehindDeg = 4, MovingDegS = 1;   // the turning speed: the wheels so far behind, and moving

        private readonly record struct Sample(double T, double Asked, double Actual)
        {
            public double this[int i] => i == 0 ? T : i == 1 ? Asked : Actual;
        }

        private readonly List<Sample> s = new List<Sample>();   // t, asked, actual
        private double lastT = -1e9;

        public double DelayS { get; private set; } = double.NaN;
        public double MaxRateDegS { get; private set; } = double.NaN;
        /// <summary>The same turning right and left apart: a steering cylinder is often quicker one way.</summary>
        public double MaxRateRightDegS { get; private set; } = double.NaN;
        public double MaxRateLeftDegS { get; private set; } = double.NaN;
        /// <summary>The same, NaN on a side without enough of its own samples (no stand-in from both sides together).</summary>
        public double RightMeasuredDegS { get; private set; } = double.NaN;
        public double LeftMeasuredDegS { get; private set; } = double.NaN;
        /// <summary>How fast the wheels were seen to go, for whatever reason (NaN: hardly moved): the steering can do at least this.</summary>
        public double RightSeenDegS { get; private set; } = double.NaN;
        public double LeftSeenDegS { get; private set; } = double.NaN;
        public double BacklashDeg { get; private set; } = double.NaN;
        public int Moving { get; private set; }
        public bool Ready => Moving >= MinMoving && !double.IsNaN(DelayS);

        public void Reset()
        {
            s.Clear();
            lastT = -1e9;
            DelayS = MaxRateDegS = BacklashDeg = MaxRateRightDegS = MaxRateLeftDegS = RightMeasuredDegS = LeftMeasuredDegS = RightSeenDegS = LeftSeenDegS = double.NaN;
            Moving = 0;
        }

        public void AddSample(double t, double askedDeg, double actualDeg, bool steering)
        {
            if (!steering || double.IsNaN(askedDeg) || double.IsNaN(actualDeg)) return;
            if (t - lastT < StepS * 0.9) return;
            lastT = t;
            s.Add(new Sample(t, askedDeg, actualDeg));
            if (s.Count > Capacity) s.RemoveAt(0);
        }

        // two samples k steps apart with no gap between them
        private bool Joined(int i, int k) => i - k >= 0 && Math.Abs(s[i][0] - s[i - k][0] - k * StepS) < 0.5 * StepS + 0.02 * k;

        /// <summary>Works the figures out from what was collected (a few milliseconds; once in a while is enough).</summary>
        public void Analyze()
        {
            int n = s.Count;
            Moving = 0;
            for (int i = 2; i < n; i++)
                if (Joined(i, 2) && Math.Abs(s[i][1] - s[i - 2][1]) / (2 * StepS) > 0.5) Moving++;
            if (Moving < MinMoving) return;

            // the dead time: the shift at which the wheels' movement matches the asked angle's movement best (the
            // movements, not the angles: play keeps the wheels a little behind, but while they move they move alike)
            int best = 0;
            double bestErr = double.MaxValue;
            var errs = new double[13];
            for (int k = 0; k <= 12; k++)
            {
                double sum = 0;
                int cnt = 0;
                for (int i = k + 1; i < n; i++)
                {
                    if (!Joined(i, k + 1)) continue;
                    double wheels = s[i][2] - s[i - 1][2];
                    if (Math.Abs(wheels) / StepS < 0.5) continue;   // standing still in the play
                    sum += Math.Abs(wheels - (s[i - k][1] - s[i - k - 1][1]));
                    cnt++;
                }
                errs[k] = cnt > 50 ? sum / cnt : double.MaxValue;
                if (errs[k] < bestErr) { bestErr = errs[k]; best = k; }
            }
            double frac = 0;
            if (best > 0 && best < 12 && errs[best - 1] < double.MaxValue && errs[best + 1] < double.MaxValue)
            {
                double a = errs[best - 1], b = errs[best], c = errs[best + 1];
                double den = a - 2 * b + c;
                if (den > 1e-9) frac = Math.Max(-0.5, Math.Min(0.5, 0.5 * (a - c) / den));
            }
            DelayS = (best + frac) * StepS;

            // the fastest the wheels turn: only known while they are well behind the angle asked (the motor at its limit);
            // otherwise it is only how fast they were asked to move, which tells nothing. The upper quarter: the start and
            // the end of each swing are slower
            var rates = new List<double>();
            var right = new List<double>();
            var left = new List<double>();
            for (int i = best + 1; i < n; i++)
            {
                if (!Joined(i, best + 1)) continue;
                double move = (s[i][2] - s[i - 1][2]) / StepS;
                double wheels = Math.Abs(move);
                // the whole angle still to go, not the asked angle's own movement: after a step it stands still while the
                // wheels go at their fastest. Wheels that stand still (the steering's stop, the sensor's end) tell no speed
                double gap = s[i - best][1] - s[i - 1][2];
                if (Math.Abs(gap) > BehindDeg && Math.Sign(move) == Math.Sign(gap) && wheels > MovingDegS)
                {
                    rates.Add(wheels);
                    (move > 0 ? right : left).Add(wheels);
                }
            }
            rates.Sort();
            right.Sort();
            left.Sort();
            MaxRateDegS = rates.Count >= 20 ? rates[rates.Count * 3 / 4] : double.NaN;
            RightMeasuredDegS = right.Count >= 10 ? right[right.Count * 3 / 4] : double.NaN;
            LeftMeasuredDegS = left.Count >= 10 ? left[left.Count * 3 / 4] : double.NaN;
            MaxRateRightDegS = double.IsNaN(RightMeasuredDegS) ? MaxRateDegS : RightMeasuredDegS;
            MaxRateLeftDegS = double.IsNaN(LeftMeasuredDegS) ? MaxRateDegS : LeftMeasuredDegS;

            // the tenth fastest third of a second (a jump of the signal alone does not make ten)
            var seenRight = new List<double>();
            var seenLeft = new List<double>();
            for (int i = 3; i < n; i++)
            {
                if (!Joined(i, 3)) continue;
                double speed = (s[i][2] - s[i - 3][2]) / (3 * StepS);
                if (Math.Abs(speed) > MovingDegS) (speed > 0 ? seenRight : seenLeft).Add(Math.Abs(speed));
            }
            seenRight.Sort();
            seenLeft.Sort();
            RightSeenDegS = seenRight.Count >= 10 ? seenRight[seenRight.Count - 10] : double.NaN;
            LeftSeenDegS = seenLeft.Count >= 10 ? seenLeft[seenLeft.Count - 10] : double.NaN;

            // the play: the wheels stay behind the asked angle by the same amount in whichever direction it moves;
            // only slow movements, where the following lag is small
            // (and only where the wheels themselves move the same way: right after a turn of direction they stand
            // still while the play is crossed, which may take seconds when the angle changes slowly)
            double up = 0, down = 0;
            int nUp = 0, nDown = 0;
            for (int i = best + 2; i < n; i++)
            {
                if (!Joined(i, best + 2)) continue;
                double askedThen = s[i - best][1];
                double rate = (s[i - best][1] - s[i - best - 2][1]) / (2 * StepS);
                double ar = Math.Abs(rate);
                if (ar < 0.5 || ar > 4) continue;
                double wheelsRate = (s[i][2] - s[i - 1][2]) / StepS;
                if (Math.Sign(wheelsRate) != Math.Sign(rate) || Math.Abs(wheelsRate) < 0.2) continue;
                double lag = askedThen - s[i][2];
                if (rate > 0) { up += lag; nUp++; }
                else { down += lag; nDown++; }
            }
            BacklashDeg = nUp >= 30 && nDown >= 30 ? Math.Max(0, up / nUp - down / nDown) : double.NaN;
        }

        /// <summary>The steering is worth a look in the workshop: much play, or a slow answer.</summary>
        public bool MuchPlay => !double.IsNaN(BacklashDeg) && BacklashDeg > 1.0;
        public bool SlowAnswer => !double.IsNaN(DelayS) && DelayS > 0.4;
        public bool SlowMotor => !double.IsNaN(MaxRateDegS) && MaxRateDegS < 10;
    }

    /// <summary>
    /// What is known of this vehicle's steering gear, for the steering itself. SteerDynamics tells only what the last three
    /// minutes show: on a long straight that is nothing, and the steering planned with a guess again (a fast steering, half
    /// the dead time). Here the last measured figures stand until new ones come, and are kept with the vehicle.
    /// </summary>
    public sealed class GearMemory
    {
        public const int Keep = 60;                  // measurements a figure is the middle of (ten minutes: one odd stretch counts for little)
        public const int KeptWeight = 20;            // what the figure kept from before counts for
        public const double SaveChange = 0.1;        // saved when a figure moved by so much of itself

        private readonly List<double> delays = new List<double>(), rights = new List<double>(), lefts = new List<double>();

        /// <summary>The figures (s, deg/s, deg/s); NaN: never measured.</summary>
        public double DelayS { get; private set; } = double.NaN;
        public double RightDegS { get; private set; } = double.NaN;
        public double LeftDegS { get; private set; } = double.NaN;

        /// <summary>The slower side, or the one side known (NaN: neither).</summary>
        public double SlowerDegS => double.IsNaN(RightDegS) ? LeftDegS : double.IsNaN(LeftDegS) ? RightDegS : Math.Min(RightDegS, LeftDegS);

        /// <summary>From the vehicle's settings (0 or less: not measured yet).</summary>
        public void Load(double delayS, double rightDegS, double leftDegS)
        {
            double Kept(List<double> all, double v, double max)
            {
                all.Clear();
                if (!(v > 0 && v <= max)) return double.NaN;
                for (int i = 0; i < KeptWeight; i++) all.Add(v);
                return v;
            }
            DelayS = Kept(delays, delayS, 1.5);
            RightDegS = Kept(rights, rightDegS, 100);
            LeftDegS = Kept(lefts, leftDegS, 100);
        }

        public void Take(SteerDynamics gear)
        {
            if (gear == null || !gear.Ready) return;
            DelayS = Middle(delays, gear.DelayS, double.NaN);
            // the angle asked is held to about the kept speed, so the wheels no longer fall behind it and nothing is
            // measured: a figure once too slow would stay for good. Seen faster, it is faster
            RightDegS = Middle(rights, gear.RightMeasuredDegS, gear.RightSeenDegS);
            LeftDegS = Middle(lefts, gear.LeftMeasuredDegS, gear.LeftSeenDegS);
        }

        private static double Middle(List<double> all, double now, double seen)
        {
            if (!double.IsNaN(now))
            {
                all.Add(now);
                if (all.Count > Keep) all.RemoveAt(0);
            }
            else if (!double.IsNaN(seen))
            {
                for (int i = 0; i < all.Count; i++) all[i] = Math.Max(all[i], seen);
            }
            if (all.Count == 0) return double.NaN;
            var sorted = new List<double>(all);
            sorted.Sort();
            return sorted[sorted.Count / 2];
        }

        /// <summary>Whether a figure moved enough from the kept one to be saved.</summary>
        public static bool Moved(double kept, double now) => !double.IsNaN(now) && Math.Abs(now - kept) > SaveChange * Math.Max(0.1, Math.Abs(kept));
    }
}
