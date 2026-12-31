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
    public class SteerMpcTests
    {
        private const double Wheelbase = 3.0, Speed = 2.5, DeadTime = 0.3, Rate = 20;

        // a tractor with a dead time and a turning speed limit, steered by MPC every 0.1 s along a path
        private sealed class Run
        {
            public double E, N, Heading, Wheel, PlantOffset, ModelOffset, RateDegS = Rate, DeadS = DeadTime;
            public double GroundSlows = 1;   // the share of the planned speed the wheels turn with
            public bool AsComingOn;   // planned with what the steering plans with while it comes onto a line
            public readonly List<double[]> Sent = new List<double[]>();   // t, angle
            public double Last;
            public double T;

            private readonly MpcSteering mpc = new MpcSteering();

            public void Drive(double seconds, Func<double, double, List<Vec2>> pathAhead, Action<Run> each = null)
            {
                const double plantDt = 0.01, controlDt = 0.1;
                double nextControl = 0;
                double end = T + seconds;
                while (T < end)
                {
                    if (T >= nextControl - 1e-9)
                    {
                        nextControl += controlDt;
                        int steps = (int)Math.Round(DeadS / mpc.StepS);
                        var pending = new double[steps];
                        for (int k = 0; k < steps; k++) pending[k] = AskedAt(T - DeadS + k * mpc.StepS);
                        var st = new MpcSteering.State
                        {
                            East = E,
                            North = N,
                            HeadingRad = Heading,
                            SpeedMs = Speed,
                            WheelbaseM = Wheelbase,
                            WheelDeg = Wheel,
                            MaxDeg = 35,
                            RateDegS = RateDegS,
                            MeanRateShare = GroundSlows,
                            BiasDeg = ModelOffset,
                            LastDeg = Last,
                            Pending = pending
                        };
                        var path = pathAhead(E, N);
                        if (AsComingOn)
                        {
                            double head = Math.Atan2(path[1].Easting - path[0].Easting, path[1].Northing - path[0].Northing);
                            double off = Math.Sqrt((E - path[0].Easting) * (E - path[0].Easting) + (N - path[0].Northing) * (N - path[0].Northing)), headingOff = PathAhead.Wrap(Heading - head);
                            mpc.HorizonS = MpcSteering.EntryHorizonS(3, DeadS, RateDegS, off, headingOff);
                            mpc.WeightHeading = MpcSteering.EntryWeightHeading(off, headingOff);
                            mpc.KeepWayBack = MpcSteering.EntryShare(off, headingOff);
                        }
                        Last = mpc.Solve(st, path);
                        Sent.Add(new[] { T, Last });
                        each?.Invoke(this);
                    }
                    // the wheels answer what was sent the dead time ago, at their speed
                    double target = AskedAt(T - DeadS);
                    double move = target - Wheel, max = RateDegS * GroundSlows * plantDt;
                    Wheel += Math.Max(-max, Math.Min(max, move));
                    Heading += Speed * Math.Tan((Wheel + PlantOffset) * Math.PI / 180) / Wheelbase * plantDt;
                    E += Speed * Math.Sin(Heading) * plantDt;
                    N += Speed * Math.Cos(Heading) * plantDt;
                    T += plantDt;
                }
            }

            private double AskedAt(double t)
            {
                for (int i = Sent.Count - 1; i >= 0; i--)
                    if (Sent[i][0] <= t) return Sent[i][1];
                return 0;
            }
        }

        // a straight line north along easting 0, from the closest point on
        private static List<Vec2> Straight(double e, double n) => new List<Vec2> { new Vec2(0, n), new Vec2(0, n + 40) };

        // a circle to the right, radius 30, through (0, 0) heading north, from the closest point on
        private static List<Vec2> Circle(double e, double n) => Circle(30, e, n);
        private static List<Vec2> Circle(double r, double e, double n)
        {
            double theta = Math.Atan2(n, r - e);
            var path = new List<Vec2>();
            for (int k = 0; k <= 40; k++)
            {
                double a = theta + k / r;
                path.Add(new Vec2(r - r * Math.Cos(a), r * Math.Sin(a)));
            }
            return path;
        }

        [Test]
        public void ItComesOntoAStraightLineWithoutSwingingFarOver()
        {
            var run = new Run { E = 0.5 };
            double furthestOver = 0;
            run.Drive(20, Straight, r => furthestOver = Math.Min(furthestOver, r.E));
            Assert.That(Math.Abs(run.E), Is.LessThan(0.03), "still off the line");
            Assert.That(furthestOver, Is.GreaterThan(-0.15), "swung over to the other side");
        }

        /// <summary>
        /// A slow steering, and the ground holds the wheels back on top: with little more room than they need at the speed measured,
        /// it turned back too late and swung 0.5 to 2.6 m over the line, as combines did.
        /// </summary>
        [TestCase(0.65, 8)]
        [TestCase(0.65, 10)]
        [TestCase(0.65, 14)]
        [TestCase(0.75, 14)]
        public void WheelsHeldBackByTheGround_DoNotCarryItOverTheLine(double slows, double fromM)
        {
            var run = new Run { E = -fromM, RateDegS = 9, GroundSlows = slows, AsComingOn = true };
            double furthestOver = 0;
            run.Drive(30, Straight, r => furthestOver = Math.Max(furthestOver, r.E));
            Assert.That(furthestOver, Is.LessThan(0.15), "carried over the line");
            Assert.That(Math.Abs(run.E), Is.LessThan(0.1), "still off the line");
        }

        [Test]
        public void ItHoldsAnArcDespiteTheDeadTime()
        {
            var run = new Run();
            double worst = 0;
            run.Drive(10, Circle);
            run.Drive(15, Circle, r =>
            {
                double off = Math.Abs(Math.Sqrt((r.E - 30) * (r.E - 30) + r.N * r.N) - 30);
                worst = Math.Max(worst, off);
            });
            Assert.That(worst, Is.LessThan(0.05));
        }

        /// <summary>
        /// The innermost circle under a pivot, with wheels that turn slowly: the way back from it was reckoned as from a straight
        /// line, and the tractor went round 80 cm outside for as long as the lap lasted, the wheels sent to and fro all the time.
        /// </summary>
        [TestCase(14, 0.8)]
        [TestCase(14, -0.8)]
        [TestCase(11, 0.6)]
        public void ItComesOntoATightCircle_WithASlowSteering(double r, double outsideM)
        {
            var run = new Run { E = -outsideM, RateDegS = 8, DeadS = 0.5, AsComingOn = true, Wheel = Math.Atan(Wheelbase / r) * 180 / Math.PI };
            run.Drive(25, (e, n) => Circle(r, e, n));
            double worst = 0;
            run.Drive(25, (e, n) => Circle(r, e, n), x => worst = Math.Max(worst, Math.Abs(Math.Sqrt((x.E - r) * (x.E - r) + x.N * x.N) - r)));
            Assert.That(worst, Is.LessThan(0.1));
        }

        // a bend tighter than the tractor can turn: 90 degrees to the right with a radius of 6 m, straight on after it
        private static double TightBend(double knownMaxDeg, out double endOff)
        {
            const double r = 6, v = 2.1, wb = 2.8, realMax = 22, rate = 17;
            var line = new List<Vec2>();
            for (double n = 0; n < 40; n += 1) line.Add(new Vec2(0, n));
            for (double a = 0; a < Math.PI / 2; a += 0.1) line.Add(new Vec2(r - r * Math.Cos(a), 40 + r * Math.Sin(a)));
            for (double e = 0; e < 60; e += 1) line.Add(new Vec2(r + e, 40 + r));
            var mpc = new MpcSteering { HorizonS = 4.5 };
            double x = 0, y = 15, h = 0, wheel = 0, last = 0, worst = 0;
            endOff = double.NaN;
            var sent = new List<double> { 0, 0, 0 };
            for (int k = 0; k < 250; k++)
            {
                int near = 0;
                double best = 1e9, off = 0;
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    double de = line[i + 1].Easting - line[i].Easting, dn = line[i + 1].Northing - line[i].Northing, len2 = de * de + dn * dn;
                    double t = Math.Max(0, Math.Min(1, ((x - line[i].Easting) * de + (y - line[i].Northing) * dn) / len2));
                    double ex = x - line[i].Easting - t * de, ey = y - line[i].Northing - t * dn, d = Math.Sqrt(ex * ex + ey * ey);
                    if (d < best) { best = d; near = i; off = d; }
                }
                worst = Math.Max(worst, off);
                endOff = off;
                var pending = new double[4];
                for (int i = 0; i < 4; i++) pending[i] = sent[sent.Count - 2 + i / 2];
                last = mpc.Solve(new MpcSteering.State
                {
                    East = x,
                    North = y,
                    HeadingRad = h,
                    SpeedMs = v,
                    WheelbaseM = wb,
                    WheelDeg = wheel,
                    MaxDeg = 30,
                    MaxRightDeg = knownMaxDeg,
                    RateDegS = rate,
                    LastDeg = last,
                    Pending = pending
                }, line.GetRange(near, Math.Min(30, line.Count - near)));
                last = Math.Min(realMax, last);   // the steering takes no more
                sent.Add(last);
                wheel += Math.Max(-rate * 0.1, Math.Min(rate * 0.1, sent[sent.Count - 3] - wheel));
                h += v * Math.Tan(wheel * Math.PI / 180) / wb * 0.1;
                x += v * Math.Sin(h) * 0.1;
                y += v * Math.Cos(h) * 0.1;
            }
            return worst;
        }

        [Test]
        public void ATightBendIsBegunEarlier_WhenTheRealLimitIsKnown()
        {
            double before = TightBend(0, out double endBefore), known = TightBend(22, out double endKnown);
            Console.WriteLine($"off the line at most {before * 100:0} -> {known * 100:0} cm, at the end {endBefore * 100:0} / {endKnown * 100:0} cm loop");
            Assert.That(known, Is.LessThan(before));
            Assert.That(endKnown, Is.LessThan(0.05));
        }

        [Test]
        public void AKnownOffsetIsSteeredOut()
        {
            // the tractor drives straight only with the wheels at -1.5° (a slope, a sensor zero): told to MPC
            var run = new Run { PlantOffset = 1.5, ModelOffset = 1.5 };
            run.Drive(25, Straight);
            Assert.That(Math.Abs(run.E), Is.LessThan(0.03));
        }

        [Test]
        public void TheCurvePreviewIsNothingOnAnEvenArc()
        {
            List<Vec2> arc = Circle(0, 0);
            Assert.That(PathAhead.MeanCurvature(arc, 2, 20), Is.EqualTo(1 / 30.0).Within(0.002));
            Assert.That(Math.Abs(PathAhead.CurvePreviewDeg(arc, new CurveMemory(), 5, Speed, DeadTime, 0.15, Wheelbase)), Is.LessThan(0.3));
            Assert.That(PathAhead.CurvePreviewDeg(Straight(0, 0), new CurveMemory(), 5, Speed, DeadTime, 0.15, Wheelbase), Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void BeforeACurvePurePursuitIsHeldBackFromTurningInEarly()
        {
            // straight for 3 m, then a right turn of radius 20
            var path = new List<Vec2>();
            for (int i = 0; i <= 3; i++) path.Add(new Vec2(0, i));
            for (int k = 1; k <= 30; k++)
            {
                double a = k / 20.0;
                path.Add(new Vec2(20 - 20 * Math.Cos(a), 3 + 20 * Math.Sin(a)));
            }
            double deg = PathAhead.CurvePreviewDeg(path, new CurveMemory(), 6, Speed, DeadTime, 0.15, Wheelbase);
            Assert.That(deg, Is.LessThan(-0.5));
        }

        [Test]
        public void ThePlayIsMadeUpForInTheDirectionTheAngleMoves()
        {
            var p = new PlayCompensation();
            Assert.That(p.Apply(0, 1.0), Is.EqualTo(0));        // standing: nothing
            Assert.That(p.Apply(0.5, 1.0), Is.EqualTo(1.0));     // moving right: half the play ahead
            Assert.That(p.Apply(0.45, 1.0), Is.EqualTo(0.95));   // a little back: still to the right (hysteresis)
            Assert.That(p.Apply(0.2, 1.0), Is.EqualTo(-0.3));    // back for good: to the left
            Assert.That(p.Apply(0.2, 0.1), Is.EqualTo(0.2));     // too little play: nothing
        }
    }
}
