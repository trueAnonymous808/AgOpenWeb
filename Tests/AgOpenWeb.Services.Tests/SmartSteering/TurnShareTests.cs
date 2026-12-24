// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    /// <summary>The turning lost to tyre slip: learnt from the heading, kept, and made up for in the steering loop.</summary>
    public class TurnShareTests
    {
        private const double L = 2.8;

        // drives weaving turns with a tractor that turns only share(angle, km/h) of what its wheels say
        private static void Teach(TurnShare s, Func<double, double, double> real, double seconds, double t0 = 0, double zeroHeading = 350)
        {
            double h = zeroHeading;
            var past = new Queue<double>();
            for (int i = 0; i < seconds * 10; i++)
            {
                double t = t0 + i * 0.1, kmh = (i / 600) % 2 == 0 ? 4 : 10;
                double w = 20 * Math.Sin(i * 0.1 * 2 * Math.PI / 40);
                past.Enqueue(w);
                double acting = past.Count > 2 ? past.Dequeue() : 0;   // 0.2 s later
                double turn = acting * real(acting, kmh);
                h += kmh / 3.6 * Math.Tan(turn * Math.PI / 180) / L * 0.1 * 180 / Math.PI;
                s.Learn(t, w, ((h % 360) + 360) % 360, kmh / 3.6, L, true);
            }
        }

        [Test]
        public void TheShare_IsLearntBySideAndSpeed()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => v < 7 ? 0.9 : w > 0 ? 0.6 : 0.75, 1200);
            Assert.That(s.Measured(6, 10), Is.EqualTo(0.6).Within(0.06));
            Assert.That(s.Measured(-6, 10), Is.EqualTo(0.75).Within(0.06));
            Assert.That(s.Measured(6, 4), Is.EqualTo(0.9).Within(0.06));
        }

        [Test]
        public void AGoodTractor_StaysAsItIs()
        {
            var s = new TurnShare();
            Assert.That(s.Turning(7, 9), Is.EqualTo(7), "nothing known: nothing changed");
            Assert.That(s.WheelsFor(7, 9), Is.EqualTo(7).Within(1e-5));
            Teach(s, (w, v) => 1, 1200);
            foreach (double w in new[] { -15.0, -5, 3, 10 })
                Assert.That(s.Turning(w, 8), Is.EqualTo(w).Within(Math.Abs(w) * 0.05));
        }

        [Test]
        public void ThereAndBack_IsTheSameAngle_AndGoesUpEvenly()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => Math.Abs(w) < 8 ? 0.55 : 0.9, 1200);
            double last = -99;
            for (double w = -30; w <= 30; w += 0.5)
            {
                double turning = s.Turning(w, 8);
                Assert.That(turning, Is.GreaterThan(last), "never the other way round");
                last = turning;
                Assert.That(s.WheelsFor(turning, 8), Is.EqualTo(w).Within(0.01));
            }
        }

        [Test]
        public void BadData_AndHeadingJumps_TeachNothing()
        {
            var s = new TurnShare();
            string before = s.Save();
            for (int i = 0; i < 600; i++) s.Learn(i * 0.1, 8, i, 2, L, false);
            for (int i = 0; i < 600; i++) s.Learn(100 + i * 0.1, i % 10 < 5 ? 8 : -8, 0, 2, L, true);
            for (int i = 0; i < 600; i++) s.Learn(200 + i * 0.1, 8, double.NaN, 2, L, true);
            for (int i = 0; i < 600; i++) s.Learn(300 + i, 8, 0, 2, L, true);
            Assert.That(s.Save(), Is.EqualTo(before));
        }

        [Test]
        public void ItIsKept_AndRubbishIsRefused()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => 0.6, 900);
            var kept = new TurnShare();
            kept.Load(s.Save());
            Assert.That(kept.Measured(6, 10), Is.EqualTo(s.Measured(6, 10)).Within(0.02));
            foreach (string bad in new[] { null, "", "abc", "0.1:5", s.Save().Replace("0.", "9."), s.Save() + " 1.00:0" })
            {
                kept.Load(bad);
                Assert.That(kept.Measured(6, 10), Is.EqualTo(1), bad);
            }
        }

        [Test]
        public void ANewSensorScale_IsNotMadeUpForTwice()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => 0.8, 1200);
            double right = s.Measured(8, 7), left = s.Measured(-8, 7);
            // counts per degree 110 -> 137.5: the same wheels read 0.8 of what they did; Ackermann 100 -> 90 on the left
            s.ScaleChanged(0.8 * 0.9, 0.8);
            Assert.That(s.Measured(8, 7), Is.EqualTo(right / 0.8).Within(0.01));
            Assert.That(s.Measured(-8, 7), Is.EqualTo(left / 0.72).Within(0.01));
            s.Forget();
            Assert.That(s.Turning(8, 7), Is.EqualTo(8));
        }

        // a sensor mounted off centre: it reads 45 where the wheels stand at 30 (as on the Dec 2026 recordings)
        private static double OffCentre(double reading) => reading > 13 ? 13 * 0.9 + (reading - 13) * 0.57 : reading * 0.9;

        // tight headland turns by hand, slowly, and weaving at working speed
        private static TurnShare TaughtOffCentre()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => OffCentre(w) / (w == 0 ? 1 : w), 1200);
            double h = 0;
            for (int i = 0; i < 3000; i++)
            {
                double w = 20 + 26 * (i / 3000.0);
                h += 1.4 * Math.Tan(OffCentre(w) * Math.PI / 180) / L * 0.1 * 180 / Math.PI;
                s.Learn(5000 + i * 0.1, w, h % 360, 1.4, L, true);
            }
            return s;
        }

        [Test]
        public void TheBigAngles_AreLearntUpToFullLock()
        {
            var s = TaughtOffCentre();
            foreach (double w in new[] { 32.0, 38, 45 })
            {
                double real = OffCentre(w), told = s.Turning(w, 5);
                Assert.That(Math.Abs(told - real), Is.LessThan(Math.Abs(w - real) * 0.4), w + " degrees");
                // never driven so tight at working speed: what the slow turns showed
                Assert.That(s.Turning(w, 9), Is.EqualTo(told).Within(2.5), w + " degrees at 9 km/h");
            }
            double last = -99;
            for (double w = -50; w <= 50; w += 0.5)
            {
                Assert.That(s.Turning(w, 7), Is.GreaterThan(last), "never the other way round, " + w);
                last = s.Turning(w, 7);
            }
        }

        [Test]
        public void WhatWasKeptBeforeTheBigAngles_IsStillGood()
        {
            // four angles only, as 8.0.13-8.0.15 saved it: right 0.80 slow, 0.70 fast; left 1.10 slow, 0.90 fast
            var s = new TurnShare();
            s.Load("0.80:20 0.80:20 0.80:20 0.80:20 0.70:20 0.70:20 0.70:20 0.70:20 1.10:20 1.10:20 1.10:20 1.10:20 0.90:20 0.90:20 0.90:20 0.90:20");
            foreach (double w in new[] { 5.0, 15, 22, 30, 45 })
            {
                Assert.That(s.Measured(w, 4), Is.EqualTo(0.8).Within(1e-9), "right, slow, " + w);
                Assert.That(s.Measured(w, 10), Is.EqualTo(0.7).Within(1e-9), "right, fast, " + w);
                Assert.That(s.Measured(-w, 4), Is.EqualTo(1.1).Within(1e-9), "left, slow, " + w);
                Assert.That(s.Measured(-w, 10), Is.EqualTo(0.9).Within(1e-9), "left, fast, " + w);
            }
        }

        // autosteer on in the middle of a headland turn by hand: the wheels hard right, turning back onto the line
        private static double OvershootCm(TurnShare s, double x, double headingDeg)
        {
            const double D = Math.PI / 180, v = 1.9, dead = 0.4;
            var mpc = new MpcSteering { Quick = true };
            var sent = new double[240];
            double h = headingDeg * D, w = 45, last = 45, over = 0;
            for (int i = 0; i < 40; i++) sent[i] = w;
            for (int i = 40; i < 240; i++)
            {
                double Model(double wheels) => s == null ? wheels : s.Turning(wheels, v * 3.6);
                mpc.HorizonS = MpcSteering.EntryHorizonS(3, dead, 16, x, h);
                var pending = new double[(int)Math.Round(dead / mpc.StepS)];
                for (int j = 0; j < pending.Length; j++) pending[j] = Model(sent[i - Math.Max(1, (int)Math.Round((dead - j * mpc.StepS) * 10))]);
                double u = mpc.Solve(new MpcSteering.State
                {
                    East = x,
                    HeadingRad = h,
                    SpeedMs = v,
                    WheelbaseM = L,
                    WheelDeg = Model(w),
                    MaxDeg = 30,
                    RateDegS = 16,
                    LastDeg = Model(last),
                    Pending = pending
                }, new[] { new Vec2(0, -1), new Vec2(0, 20), new Vec2(0, 60), new Vec2(0, 100) });
                sent[i] = last = Math.Max(-30, Math.Min(30, s == null ? u : s.WheelsFor(u, v * 3.6)));
                for (int j = 0; j < 5; j++) w += Math.Max(-16, Math.Min(16, 2.7 * (sent[i - 2] - w))) * 0.02;
                h += v / L * Math.Tan(OffCentre(w) * D) * 0.1;
                x += v * Math.Sin(h) * 0.1;
                over = Math.Max(over, -x);
            }
            Assert.That(Math.Abs(x), Is.LessThan(0.05), "on the line in the end");
            return over * 100;
        }

        [Test]
        public void StartingFromFullLock_ItShootsLessOverTheLine()
        {
            var s = TaughtOffCentre();
            double plain = 0, made = 0;
            foreach (double x in new[] { 0.8, 1.2, 1.6, 2.0 })
                foreach (double heading in new[] { -25.0, -35, -45 })
                {
                    plain += OvershootCm(null, x, heading);
                    made += OvershootCm(s, x, heading);
                }
            TestContext.Out.WriteLine("overshoot in all: " + plain.ToString("0") + " -> " + made.ToString("0") + " cm");
            Assert.That(made, Is.LessThan(plain * 0.9));
        }

        // the LQR loop holding the line under slow pushes; returns the rms distance off the line (cm)
        private static double Hold(TurnShare s, double real, double kmh)
        {
            const double dt = 0.1, D = Math.PI / 180;
            var lqr = new LqrSteering();
            int n = lqr.DelaySteps(0.35);
            var sent = new List<double>(new double[n]);
            var rnd = new Random(3);
            double x = 0, h = 0, w = 0, push = 0, v = kmh / 3.6, sum = 0;
            for (int i = 0; i < 6000; i++)
            {
                push += -push / 4 * dt + (rnd.NextDouble() - 0.5) * 0.5;
                var chain = new double[n];
                for (int k = 0; k < n; k++) chain[k] = (s == null ? sent[k] : s.Turning(sent[k], kmh)) * D;
                double u = lqr.Steer(x + (rnd.NextDouble() - 0.5) * 0.02, h, chain, v, L, 0.0, 0.5) / D;
                if (s != null) u = s.WheelsFor(u, kmh);
                double target = sent[n - 1];
                sent.Insert(0, u);
                sent.RemoveAt(n);
                w += Math.Max(-1.7, Math.Min(1.7, target - w));
                h += v * Math.Tan((w * real + push) * D) / L * dt;
                x += v * Math.Sin(h) * dt;
                sum += x * x;
            }
            return Math.Sqrt(sum / 6000) * 100;
        }

        [Test]
        public void TheLineIsHeldBetter_AndAWrongShareDoesNotSwing()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => 0.55, 1200);
            foreach (double kmh in new[] { 6.0, 9, 13 })
            {
                double plain = Hold(null, 0.55, kmh), made = Hold(s, 0.55, kmh);
                Assert.That(made, Is.LessThan(plain * 0.85), kmh + " km/h");
                // learnt on soft ground, now on hard: no worse than without
                Assert.That(Hold(s, 1, kmh), Is.LessThan(Hold(null, 1, kmh) * 1.05), kmh + " km/h on hard ground");
            }
        }

        [Test]
        public void ANewLinearity_IsNotMadeUpForTwice()
        {
            var s = new TurnShare();
            Teach(s, (w, v) => 0.8, 1200);
            double small = s.Measured(4, 7), big = s.Measured(13, 7);
            // the middle band's factor 1 -> 0.9: the same wheels count for less at the middle angles
            s.LinearityChanged(1, 1, 0.9, 0.9);
            Assert.That(s.Measured(4, 7), Is.EqualTo(small).Within(1e-9));
            Assert.That(s.Measured(13, 7), Is.EqualTo(big / WasLinearity.Factor(13, 0.9, 0.9)).Within(0.01));
        }

        [Test]
        public void AnImuStandingStill_TeachesNothing()
        {
            var share = new TurnShare();
            // a bend, the heading sent on and on the same: the module's IMU has stopped, the tractor turns
            for (int i = 0; i < 80; i++) share.Learn(i * 0.1, 12, 143.7, 2.2, 2.5, true);
            Assert.That(share.Measured(12, 8), Is.EqualTo(1).Within(1e-9));
        }
    }
}
