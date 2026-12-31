// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // The same tractor and hybrid on bends: a curve line of points a metre apart, as the program keeps it.
    public partial class FieldTractorTests
    {
        private sealed class BendOut { public double RmsCm, MeanCm, Busy; }

        private static Func<double, double> Arc(double radiusM) => s => s < 25 ? 0 : 1 / radiusM;
        private static Func<double, double> Waves(double radiusM) => s => Math.Sin(s * 2 * Math.PI / 70) / radiusM;

        /// <summary>learntTimes: how far the turning share learnt before is off the one here (another ground).</summary>
        private static BendOut DriveBend(Plant p, Func<double, double> curvature, double kmh, int seed, bool trimmed = true, double learntTimes = 1, double seconds = 60,
            double unknownDelayS = double.NaN)
        {
            var rnd = new Random(seed);
            double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
            double v = kmh / 3.6, bias = p.ZeroOff, dead = Math.Min(1, p.Dead + 0.55 / p.Gain + 0.05), rate = p.Rate, answer = p.Gain;
            if (!double.IsNaN(unknownDelayS))
            {
                // the steering not measured yet: what the program plans with then
                dead = unknownDelayS;
                rate = SmartSteeringStep.UnknownRateDegS;
                answer = double.NaN;
            }
            var line = new List<Vec2>();
            double e = 0, n = 0, a = 0;
            for (int i = 0; i < (int)(v * seconds) + 160; i++)
            {
                line.Add(new Vec2(e, n));
                for (int j = 0; j < 20; j++) { a += curvature(i + j / 20.0) * 0.05; e += Math.Sin(a) * 0.05; n += Math.Cos(a) * 0.05; }
            }
            var share = new TurnShare();
            foreach (int side in new[] { -1, 1 })
                foreach (double k in new[] { 4.0, 10 })
                    foreach (double w in new[] { 4.0, 8, 13, 22, 32 })
                    {
                        double hh = 0;
                        for (int i = 0; i < 400; i++) { hh += k / 3.6 * Math.Tan(side * w * p.ShareAt(side * w) * learntTimes * D) / L * 0.1 / D; share.Learn(i * 0.1, side * w, hh, k / 3.6, L, true); }
                        share.Learn(1e6, double.NaN, 0, 0, L, false);
                    }
            var lqr = new LqrSteering();
            var mpc = new MpcSteering();
            var blend = new HybridBlend();
            var curve = new CurveMemory();
            var trim = new BendTrim();
            var sent = new List<double[]> { new[] { -10.0, -bias } };
            double Asked(double t) { for (int i = sent.Count - 1; i >= 0; i--) if (sent[i][0] <= t) return sent[i][1]; return sent[0][1]; }
            double extra = 0;
            double Model(double w) => share.Turning(w + bias, kmh) - bias - extra;
            double Wheels(double m) => Math.Max(-30, Math.Min(30, share.WheelsFor(m + bias + extra, kmh) - bias));
            double x = 0, y = 0, h = 0, reading = -bias, wheel = 0, turning = 0, push = 0, slip = 0, ss = 0, mean = 0, busy = 0, last = -bias;
            int count = 0, at = 0;
            for (double t = 0; t < seconds; t += 0.1)
            {
                double px = x + G() * 0.008, py = y + G() * 0.008, head = h + G() * 0.15 * D;
                // the path from the closest point on
                double best = double.MaxValue, part = 0;
                int from = at;
                for (int i = Math.Max(0, from - 3); i < Math.Min(line.Count - 1, from + 8); i++)
                {
                    double de = line[i + 1].Easting - line[i].Easting, dn = line[i + 1].Northing - line[i].Northing;
                    double f = Math.Max(0, Math.Min(1, ((px - line[i].Easting) * de + (py - line[i].Northing) * dn) / (de * de + dn * dn)));
                    double qe = line[i].Easting + f * de - px, qn = line[i].Northing + f * dn - py;
                    if (qe * qe + qn * qn < best) { best = qe * qe + qn * qn; at = i; part = f; }
                }
                var path = new List<Vec2> { new Vec2(line[at].Easting + part * (line[at + 1].Easting - line[at].Easting), line[at].Northing + part * (line[at + 1].Northing - line[at].Northing)) };
                for (int i = at + 1; i < line.Count && i < at + Math.Max(25, v * 6 + 10); i++) path.Add(line[i]);
                PathAhead.DropPointAtStart(path);
                double ce = path[1].Easting - path[0].Easting, cn = path[1].Northing - path[0].Northing, cl = Math.Sqrt(ce * ce + cn * cn);
                double off = ((px - path[0].Easting) * cn - (py - path[0].Northing) * ce) / cl, off2 = PathAhead.Wrap(head - PathAhead.StartHeading(path));

                share.Learn(t, reading + bias, head / D, v, L, true);
                curve.Step(t, v, path);
                double lag = CurveMemory.LagS(answer);
                trim.Learn(t, share.Turning(reading + bias, kmh), head / D, v, L, true);
                if (trimmed) extra += (trim.ExtraDeg(Math.Atan(L * curve.At(path, v * (dead + lag))) / D) - extra) / 3;

                double mix = blend.Update(t, AdaptiveLookAhead.TightestCurvature(path, v * 3 + 5), off, off2 / D);
                int m = lqr.DelaySteps(dead);
                double[] chain = Enumerable.Range(1, m).Select(i => (Model(Asked(t - i * 0.1 + 1e-6)) + bias) * D).ToArray();
                lqr.WeightSteer = LqrSteering.StyleWeight(4, true, Math.Round(dead, 1));
                double u = Wheels(lqr.Steer(off, off2, chain, v, L, i => Math.Atan(L * curve.At(path, v * ((m - i) * 0.1 + lag))), 30 * D) / D - bias);
                if (mix > 0.001)
                {
                    mpc.WeightMove = 3e-5 * Math.Pow(2, (4 - 5) * 0.6);
                    mpc.HorizonS = MpcSteering.EntryHorizonS(4.5, dead, rate, off, off2);
                    mpc.WeightHeading = MpcSteering.EntryWeightHeading(off, off2);
                    double um = Wheels(mpc.Solve(new MpcSteering.State
                    {
                        East = px,
                        North = py,
                        HeadingRad = head,
                        SpeedMs = v,
                        WheelbaseM = L,
                        WheelDeg = Model(reading),
                        MaxDeg = 30,
                        MaxRightDeg = Model(30),
                        MaxLeftDeg = -Model(-30),
                        RateDegS = rate * share.RateShare(kmh),
                        AnswerPerS = MpcSteering.EntryAnswer(answer, off, off2),
                        BiasDeg = bias,
                        LastDeg = Model(last),
                        Pending = Enumerable.Range(0, (int)Math.Round(dead / mpc.StepS)).Select(i => Model(Asked(t - dead + i * mpc.StepS))).ToArray()
                    }, path));
                    u = HybridBlend.Blend(u, um, mix);
                }
                busy += Math.Abs(u - last);
                last = u;
                sent.Add(new[] { t, u });
                push += -push * 0.1 / 2.5 + G() * 0.0032 * p.Push;
                slip += -slip * 0.1 / 8 + G() * 0.0025 * p.Push;
                for (int i = 0; i < 10; i++)
                {
                    reading += Math.Max(-p.Rate, Math.Min(p.Rate, p.Gain * (Asked(t + i * 0.01 - p.Dead) - reading))) * 0.01;
                    double real = reading + p.ZeroOff;
                    wheel = Math.Max(real - p.Play / 2, Math.Min(real + p.Play / 2, wheel));
                    turning += (wheel * p.ShareAt(wheel) - turning) * 0.01 / p.YawLag;
                    h += (v * Math.Tan(turning * D) / L + push) * 0.01;
                    x += (v * Math.Sin(h) + slip * Math.Cos(h)) * 0.01;
                    y += (v * Math.Cos(h) - slip * Math.Sin(h)) * 0.01;
                }
                if (t > 15) { ss += off * off; mean += off; count++; }
            }
            return new BendOut { RmsCm = Math.Sqrt(ss / count) * 100, MeanCm = mean / count * 100, Busy = busy / seconds };
        }

        /// <summary>The way the wheels lag behind was reckoned with twice: on an even bend the angle went back and forth, 40 degrees a second.</summary>
        [TestCase(1.5)]
        [TestCase(1.8)]
        public void ASoftlyAnsweringSteering_IsCalmOnAnEvenBend(double gain)
        {
            var p = new Plant { Dead = 0.26, Gain = gain, Rate = 19, Share = 0.77, Play = 0.2, ZeroOff = 1 };
            BendOut o = DriveBend(p, Arc(18), 11.6, 1);
            Assert.That(o.Busy, Is.LessThan(10), "deg/s");
            Assert.That(o.RmsCm, Is.LessThan(8));
        }

        /// <summary>On soft ground it ran steadily beside a bend, to the outside.</summary>
        [TestCase(0.6, 1)]
        [TestCase(0.76, 1)]
        [TestCase(0.9, 0.65)]   // hard ground after soft: too much made up for at first
        [TestCase(0.65, 1.4)]   // soft after hard
        public void InABend_TheTurningMissingIsMeasuredAndMadeUpFor(double share, double learntTimes)
        {
            var p = new Plant { Share = share };
            double with = 0, without = 0;
            for (int q = 1; q <= 3; q++)
            {
                with += Math.Abs(DriveBend(p, Arc(25), 10, q, true, learntTimes).MeanCm) / 3;
                without += Math.Abs(DriveBend(p, Arc(25), 10, q, false, learntTimes).MeanCm) / 3;
            }
            Assert.That(with, Is.LessThan(without * 0.7), "beside the line, " + without.ToString("0.0") + " cm without");
            Assert.That(with, Is.LessThan(4));
        }

        /// <summary>The first metres with a new tractor: a slow, late steering planned with 0.2 s weaved 30-40 cm about the line.</summary>
        [TestCase(0.35, 1.4, 15, 0.9)]
        [TestCase(0.23, 1.4, 12, 0.9)]
        [TestCase(0.37, 2.8, 9, 0.99)]
        [TestCase(0.08, 5, 32, 0.9)]
        public void BeforeTheSteeringIsMeasured_ItHoldsTheLineAlready(double dead, double gain, double rate, double share)
        {
            var p = new Plant { Dead = dead, Gain = gain, Rate = rate, Share = share, YawLag = 0.2, Play = 0.6 };
            foreach (double kmh in new[] { 6.0, 11 })
            {
                Assert.That(DriveBend(p, s => 0, kmh, 4, unknownDelayS: SmartSteeringStep.DefaultDeadTimeS).RmsCm, Is.LessThan(16), kmh + " km/h, straight");
                Assert.That(DriveBend(p, Waves(60), kmh, 4, unknownDelayS: SmartSteeringStep.DefaultDeadTimeS).RmsCm, Is.LessThan(16), kmh + " km/h, winding");
            }
        }

        [Test]
        public void OnAWindingLine_NeitherWorseNorBusier()
        {
            foreach (Plant p in Plants)
            {
                BendOut with = DriveBend(p, Waves(25), 9, 2), without = DriveBend(p, Waves(25), 9, 2, false);
                Assert.That(with.RmsCm, Is.LessThan(without.RmsCm + 0.3), p.Name);
                Assert.That(with.Busy, Is.LessThan(without.Busy * 1.1), p.Name);
            }
        }

        [Test]
        public void TheBendTrim_KeepsTheSidesApart_AndLeavesTheStraightAlone()
        {
            var trim = new BendTrim();
            double heading = 0, t = 0;
            // to the right a fifth less than reckoned with, to the left all of it
            foreach (int side in new[] { 1, -1 })
                for (int i = 0; i < 200; i++, t += 0.1)
                {
                    trim.Learn(t, side * 10, heading, 2, L, true);
                    heading += 2 * Math.Tan(side * (side > 0 ? 8 : 10) * D) / L * 0.1 / D;
                }
            Assert.That(trim.ExtraDeg(10), Is.EqualTo(2.5).Within(0.2), "12.5 reckoned with make the 10 wanted (this one turns without the lag of a real one)");
            Assert.That(trim.ExtraDeg(-10), Is.EqualTo(0).Within(0.1));
            Assert.That(trim.ExtraDeg(0), Is.EqualTo(0));
            // a kink no tractor can drive: never more on top than what is lost of its whole turning, or no angle is left to steer with
            Assert.That(trim.ExtraDeg(65, 30), Is.EqualTo(6).Within(0.5));
            Assert.That(trim.ExtraDeg(10, 30), Is.EqualTo(2.5).Within(0.2));
            // straight on, nothing measured: what was known stays
            for (int i = 0; i < 100; i++, t += 0.1) trim.Learn(t, 0.5, heading, 2, L, true);
            Assert.That(trim.ExtraDeg(10), Is.EqualTo(2.5).Within(0.2));
            // the IMU stands still in the bend: nothing is learnt from it
            for (int i = 0; i < 100; i++, t += 0.1) trim.Learn(t, 10, heading, 2, L, true);
            Assert.That(trim.ExtraDeg(10), Is.EqualTo(2.5).Within(0.6));
        }
    }
}
