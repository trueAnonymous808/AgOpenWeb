// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using NUnit.Framework;
using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // The wheels slow down near the angle asked (the motor is driven by the angle still to go): planned with.
    public class SteerAnswerTests
    {
        private struct Result { public double OverM, SettleS, RmsCm; public int Jumps; }

        // a tractor as measured in the field: 0.15 s dead time, gain deg/s per degree to go up to 17 deg/s, still under
        // half a degree; steered every 0.1 s, the angle asked held to the wheels' speed as in the program
        private static Result Drive(double plantGain, double modelGain, double off, double headDeg, double wheel, double v, double seconds, double noise, int seed, double dead = 0.2, bool entryWeight = true)
        {
            const double dt = 0.01, rate = 17, wb = 2.8;
            var mpc = new MpcSteering();
            var rnd = new Random(seed);
            double x = off, y = 0, h = headDeg * Math.PI / 180, last = wheel, sent = wheel, ground = 0;
            var asked = new List<double>();   // one per 0.01 s
            for (int i = 0; i < 100; i++) asked.Add(wheel);
            var r = new Result { SettleS = double.NaN };
            double lastSent = wheel, sum = 0;
            int n = 0;
            double side = Math.Sign(off);
            for (int k = 0; k < seconds * 100; k++)
            {
                if (k % 10 == 0)
                {
                    double mx = x + noise * 0.01 * (rnd.NextDouble() - 0.5) * 2, mh = h + noise * 0.006 * (rnd.NextDouble() - 0.5) * 2;
                    ground = 0.9 * ground + noise * 0.5 * (rnd.NextDouble() - 0.5) * 2;
                    mpc.HorizonS = MpcSteering.EntryHorizonS(4.5, dead, rate, mx, mh);
                    if (entryWeight) mpc.WeightHeading = MpcSteering.EntryWeightHeading(mx, mh);
                    var pending = new double[(int)Math.Round(dead / mpc.StepS)];
                    for (int i = 0; i < pending.Length; i++) pending[i] = asked[asked.Count - 1 - (int)((dead - i * mpc.StepS) * 100) + 1];
                    last = mpc.Solve(new MpcSteering.State
                    {
                        East = mx,
                        North = y,
                        HeadingRad = mh,
                        SpeedMs = v,
                        WheelbaseM = wb,
                        WheelDeg = wheel,
                        MaxDeg = 30,
                        RateDegS = rate,
                        AnswerPerS = modelGain,
                        LastDeg = last,
                        Pending = pending
                    }, new List<Vec2> { new Vec2(0, y), new Vec2(0, y + 60) });
                    sent = last;
                    if (Math.Abs(last - lastSent) > 4) r.Jumps++;
                    lastSent = last;
                    if (k >= 1000) { sum += x * x; n++; }
                }
                asked.Add(sent);
                double go = asked[asked.Count - 16] - wheel;
                double speed = Math.Abs(go) < 0.5 ? 0 : Math.Max(-rate, Math.Min(rate, go * plantGain));
                wheel += speed * dt;
                h += v * Math.Tan((wheel + ground) * Math.PI / 180) / wb * dt;
                x += v * Math.Sin(h) * dt;
                y += v * Math.Cos(h) * dt;
                r.OverM = Math.Max(r.OverM, -x * side);
                if (Math.Abs(x) > 0.05) r.SettleS = double.NaN;
                else if (double.IsNaN(r.SettleS)) r.SettleS = k * dt;
            }
            r.RmsCm = n > 0 ? Math.Sqrt(sum / n) * 100 : 0;
            return r;
        }

        private static readonly double[][] Entries =
        {
            new double[] { 1.5, -30, -10, 1.3 }, new double[] { 0.6, -35, 20, 1.3 }, new double[] { 0.1, 35, -22, 1.2 },
            new double[] { 2, -20, 0, 2 }, new double[] { 0.8, 0, 0, 2 }, new double[] { 0.5, -15, -5, 2.2 }, new double[] { 0.2, 0, 0, 2.2 }
        };

        // a weakly answering steering (as measured in the field) onto the line from seven places, two noises each
        private static void Entry(double plant, double answer, out double worstM, out double settleS, out double rmsCm)
        {
            var all = new Result[Entries.Length * 2];
            System.Threading.Tasks.Parallel.For(0, all.Length, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                double[] c = Entries[i / 2];
                all[i] = Drive(plant, answer, c[0], c[1], c[2], c[3], 25, 1, 1 + i % 2, 0.33);
            });
            worstM = settleS = rmsCm = 0;
            foreach (Result r in all)
            {
                worstM = Math.Max(worstM, r.OverM);
                settleS += (double.IsNaN(r.SettleS) ? 25 : r.SettleS) / all.Length;
                rmsCm += r.RmsCm / all.Length;
            }
        }

        [Test]
        public void AWeakSteering_IsOnTheLineSooner_WhenItsAnswerIsKnown()
        {
            Entry(1.4, 0, out double worst0, out double settle0, out double rms0);
            Entry(1.4, MpcSteering.PlanAnswer(1.95), out double worst, out double settle, out double rms);
            Console.WriteLine($"{worst0:0.00} m {settle0:0.0} s {rms0:0.0} cm -> {worst:0.00} m {settle:0.0} s {rms:0.0} cm");
            Assert.That(settle, Is.LessThan(settle0 * 0.8));
            Assert.That(worst, Is.LessThan(worst0));
            Assert.That(rms, Is.LessThan(rms0 * 1.05));
        }

        [Test]
        public void OnlyAWeakAnswerIsPlannedWith()
        {
            Assert.That(MpcSteering.PlanAnswer(double.NaN), Is.EqualTo(0));
            Assert.That(MpcSteering.PlanAnswer(0), Is.EqualTo(0));
            Assert.That(MpcSteering.PlanAnswer(4), Is.EqualTo(0), "firm: as before");
            Assert.That(MpcSteering.PlanAnswer(2), Is.EqualTo(2.6).Within(1e-9));
            Assert.That(MpcSteering.PlanAnswer(0.5), Is.EqualTo(1.5), "never planned very weak: it would swing");
        }

        private static double Measured(double gain)
        {
            var d = new SteerDynamics();
            var asked = new List<double>();
            var rnd = new Random(2);
            double wheel = 0, a = 0;
            for (int i = 0; i < 100; i++) asked.Add(0);
            for (int k = 0; k < 17000; k++)
            {
                if (k % 200 == 0) a = (rnd.NextDouble() - 0.5) * 16;
                double last = asked[asked.Count - 1];
                asked.Add(last + Math.Max(-0.12, Math.Min(0.12, a - last)));
                double go = asked[asked.Count - 16] - wheel;
                wheel += Math.Max(-17, Math.Min(17, go * gain)) * 0.01;
                if (k % 10 == 0) d.AddSample(k * 0.01, asked[asked.Count - 1], wheel, true);
            }
            d.Analyze();
            Console.WriteLine($"gain {gain}: delay {d.DelayS:0.00} answer {d.AnswerPerS:0.00}");
            return d.AnswerPerS;
        }

        [Test]
        public void TheAnswerIsMeasured_AndKeptWithTheVehicle()
        {
            double weak = Measured(1.4);
            Assert.That(weak, Is.InRange(1.1, 2.6));
            Assert.That(MpcSteering.PlanAnswer(weak), Is.GreaterThan(1.4), "planned firmer than it is");

            var m = new GearMemory();
            m.Load(0.3, 17, 17, 1.9);
            Assert.That(m.AnswerPerS, Is.EqualTo(1.9));
            m.Load(0.3, 17, 17);
            Assert.That(m.AnswerPerS, Is.NaN);
        }

        [Test]
        public void TheHeadingWeighsMore_OnlyComingOntoTheLine()
        {
            Assert.That(MpcSteering.EntryWeightHeading(0.2, 0.03), Is.EqualTo(MpcSteering.PlainWeightHeading), "holding the line");
            Assert.That(MpcSteering.EntryWeightHeading(-1.5, 0), Is.EqualTo(MpcSteering.EntryWeight));
            Assert.That(MpcSteering.EntryWeightHeading(0, 0.5), Is.EqualTo(MpcSteering.EntryWeight), "turned away from it");
        }

        [Test]
        public void ASlowTractor_ComesOntoTheLine_WithoutRunningOver()
        {
            double plain = 0, now = 0, settlePlain = 0, settleNow = 0;
            foreach (double off in new[] { 1.0, 2.0, 3.0 })
                foreach (double v in new[] { 1.2, 1.7, 2.2 })
                {
                    Result a = Drive(4, 0, off, 0, 0, v, 25, 1, 1, 0.33, entryWeight: false), b = Drive(4, 0, off, 0, 0, v, 25, 1, 1, 0.33);
                    plain = Math.Max(plain, a.OverM);
                    now = Math.Max(now, b.OverM);
                    settlePlain += (double.IsNaN(a.SettleS) ? 25 : a.SettleS) / 9;
                    settleNow += (double.IsNaN(b.SettleS) ? 25 : b.SettleS) / 9;
                }
            Console.WriteLine($"over {plain:0.00} -> {now:0.00} m, there after {settlePlain:0.0} -> {settleNow:0.0} s");
            Assert.That(now, Is.LessThan(Math.Max(0.03, plain)));   // (planned far enough ahead, the plain one hardly runs over either)
            Assert.That(settleNow, Is.LessThan(settlePlain + 1.5));
        }
    }
}
