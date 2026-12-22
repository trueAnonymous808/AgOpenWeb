// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>
    /// A small simulation of the tractor on a straight line: the steering geometry, the steering's dead time, speed
    /// and play as measured, pure pursuit with AgOpenGPS's look-ahead, and the ground's small pushes. A look-ahead
    /// change is tried here first and goes to the real tractor only if it is not worse.
    /// </summary>
    public static class SteerSim
    {
        public sealed class Look
        {
            public double Hold, Mult, Acquire;
        }

        public static double LookAhead(Look l, double xteAbs, double speedKmh)
        {
            double basic = speedKmh * 0.05 * l.Mult;
            double hold = l.Hold, acquire = l.Hold * l.Acquire;
            double d;
            if (xteAbs <= 0.1) d = basic * hold + hold;
            else if (xteAbs < 0.4)
            {
                double h = (1 - (xteAbs - 0.1) / 0.3) * (hold - acquire) + acquire;
                d = basic * h + h;
            }
            else d = basic * acquire + acquire;
            return Math.Max(2, d);
        }

        /// <summary>The root mean square distance off the line (m) over a run with the given settings.</summary>
        public static double RmsXte(Look l, double wheelbase, double speedKmh, double delayS, double rateDegS, double playDeg,
            double maxSteerDeg, int seed, double seconds = 90)
        {
            const double dt = 0.05;
            var rnd = new Random(seed);
            double v = Math.Max(0.5, speedKmh / 3.6), L = Math.Max(1, wheelbase);
            double y = 0.4, psi = 0, steer = 0;
            int delaySteps = Math.Max(0, (int)Math.Round(delayS / dt));
            var queue = new Queue<double>();
            for (int i = 0; i < delaySteps; i++) queue.Enqueue(0);
            double rate = double.IsNaN(rateDegS) || rateDegS <= 0 ? 30 : rateDegS;
            double play = double.IsNaN(playDeg) ? 0 : Math.Max(0, playDeg);
            double sum = 0;
            int cnt = 0;
            for (double t = 0; t < seconds; t += dt)
            {
                double ld = LookAhead(l, Math.Abs(y), speedKmh);
                double alpha = Math.Atan2(-y, ld) - psi;
                double dist = Math.Sqrt(ld * ld + y * y);
                double asked = Math.Atan(2 * L * Math.Sin(alpha) / dist) * 180 / Math.PI;
                asked = Math.Max(-maxSteerDeg, Math.Min(maxSteerDeg, asked));
                queue.Enqueue(asked);
                double target = queue.Dequeue();

                // the wheels follow the angle asked, at most so fast, and only once the play is taken up
                double gap = target - steer;
                if (Math.Abs(gap) > play / 2)
                {
                    double want = target - Math.Sign(gap) * play / 2;
                    double step = Math.Max(-rate * dt, Math.Min(rate * dt, want - steer));
                    steer += step;
                }

                psi += v / L * Math.Tan(steer * Math.PI / 180) * dt;
                psi += (rnd.NextDouble() - 0.5) * 0.004;   // the ground pushes the heading a little
                y += v * Math.Sin(psi) * dt;
                if (t > 10)
                {
                    sum += y * y;
                    cnt++;
                }
            }
            return Math.Sqrt(sum / Math.Max(1, cnt));
        }

        /// <summary>Whether the new look-ahead does not steer worse than the one now, over a few runs and speeds.</summary>
        public static bool NotWorse(Look now, Look candidate, double wheelbase, double speedKmh, double delayS, double rateDegS,
            double playDeg, double maxSteerDeg, out double nowCm, out double candidateCm)
        {
            double a = 0, b = 0;
            foreach (double sp in new[] { speedKmh, speedKmh * 0.7 })
                for (int seed = 1; seed <= 3; seed++)
                {
                    a += RmsXte(now, wheelbase, sp, delayS, rateDegS, playDeg, maxSteerDeg, seed);
                    b += RmsXte(candidate, wheelbase, sp, delayS, rateDegS, playDeg, maxSteerDeg, seed);
                }
            nowCm = a / 6 * 100;
            candidateCm = b / 6 * 100;
            return b <= a * 1.05;
        }
    }
}
